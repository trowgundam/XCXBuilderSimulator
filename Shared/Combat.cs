namespace XCXBuilderSimulator.Shared;

public sealed record ArtAttack(ArtDefinition Art, GearSlot Slot, int Rank);
public sealed record ActiveStatus(StatusDefinition Definition, int Tier, CombatSide Side, decimal Until)
{
    internal PeriodicDamage? PeriodicDamage { get; init; }
}
internal sealed record PeriodicDamage(Attribute Attribute, int SourceMinimum, int SourceMaximum, int Magnitude,
    decimal Interval, decimal NextTick);
public sealed record DamageModifier(string Name, string Value);
public sealed record DamageEstimate(Attribute Attribute, int Hits, int? Minimum, int? Maximum, decimal? HitChance,
    decimal? Expected, string? Detail)
{
    public IReadOnlyList<DamageModifier> Modifiers { get; init; } = [];
    public int? CriticalMinimum { get; init; }
    public int? CriticalMaximum { get; init; }
    public decimal? CriticalChance { get; init; }
    public bool PreventsAppendageDamage { get; init; }
}
public sealed record CombatEvent(decimal Time, string Label, string Detail, int Resource, int Fuel, decimal AuxEnergy,
    int OverdriveCount, DamageEstimate? Damage = null, bool Invalid = false);

public sealed class CombatCalculator(Catalog catalog)
{
    public const decimal FramesPerSecond = 30;
    private const float Percent = 0.01f;
    private const int OrdinaryDamageCap = 9_999_999;
    private static readonly decimal[] AppendageMultipliers = [0.1m, 0.25m, 0.5m, 0.75m, 0.85m, 1m, 1.15m, 1.25m, 1.5m, 2m, 2.5m];
    private readonly BuildPlanner planner = new(catalog);
    private readonly StatCalculator stats = new(catalog);
    private Catalog Catalog => catalog;

    public IEnumerable<ArtAttack> AvailableArts(BuildDocument build) => build.Scenario.Skell
        ? planner.SkellArts(build).Select(entry => new ArtAttack(entry.Art, entry.Mount, 1))
        : build.Arts.OfType<ArtChoice>().Select(choice => (Choice: choice, Art: catalog.ArtById[choice.Id]))
            .Where(entry => planner.CanUseArt(build, entry.Art))
            .Select(entry => new ArtAttack(entry.Art,
                planner.GetGear(build, GearSlot.Melee)?.WeaponType == entry.Art.WeaponType
                    ? GearSlot.Melee : GearSlot.Ranged, entry.Choice.Rank));

    public DamageEstimate Estimate(BuildDocument build, ArtAttack attack, IReadOnlyList<ActiveStatus> statuses,
        CooldownStage stage = CooldownStage.Primary, int overdriveCount = 0, bool comboInterrupted = false,
        int? hits = null, int previousCombo = 0, bool skellOverdrive = false)
    {
        var art = attack.Art;
        var rank = art.Ranks[attack.Rank - 1];
        var gear = planner.GetGear(build, attack.Slot);
        Attribute attribute = art.Attribute is Attribute.None or Attribute.Weapon
            ? gear?.Attribute ?? Attribute.None : art.Attribute;
        int count = hits ?? Math.Max(1, Math.Max(art.Shots, art.HitFrames.Length));
        bool directDamage = rank.Power > 0 && art.Action is not (6 or 7 or 8 or 9 or 10 or 11 or 15 or 16 or 17 or 18 or 19);
        bool rolledDebuff = art.Action is 17 or 18;
        if (!directDamage && !rolledDebuff)
        {
            string detail = art.Action == 19 ? "This Art uses a special success roll that is unresolved."
                : art.Action == 10 ? "This Art spends the user's HP and deals no target damage."
                : "This Art deals no direct target damage.";
            return new DamageEstimate(attribute, 0, null, null, null, null, detail);
        }
        if (gear is null || directDamage && (attribute is < Attribute.Physical or > Attribute.Gravity))
        {
            return new DamageEstimate(attribute, count, null, null, null, null, "Weapon power or attack attribute is unavailable.");
        }

        var scenario = build.Scenario;
        var enemy = scenario.EnemyId is int id ? catalog.EnemyById.GetValueOrDefault(id) : null;
        int? defense = scenario.CustomDefense ?? enemy?.Defense;
        int? resistance = scenario.CustomResistance ?? enemy?.Resistances[(int)attribute - 1];
        var defender = statuses.Where(s => s.Side == CombatSide.Target).ToArray();
        var attacker = statuses.Where(s => s.Side == CombatSide.Player).ToArray();
        var overdriveFrame = art.Skell && skellOverdrive && build.FrameId is int frameId
            ? catalog.FrameById.GetValueOrDefault(frameId) : null;
        var sheet = stats.Calculate(build, art.Skell);
        var modifiers = new List<DamageModifier>();
        var notes = new List<string>();
        var excluded = new SortedSet<string>(sheet.Unmodeled, StringComparer.OrdinalIgnoreCase);
        bool groundMelee = art.Action is 1 or 2 or 13;
        bool groundMeleeAccuracy = art.Action is 1 or 2 or 12 or 13 or 17;
        bool melee = art.Skell
            ? art.Action == 1 || art.Action is not (1 or 3) && gear.AttackType == 2
            : groundMelee;
        Stat attackStat = art.Skell ? (melee ? Stat.MeleeAttack : Stat.RangedAttack) : art.Action switch
        {
            1 or 2 => Stat.MeleeAttack,
            3 or 4 => Stat.RangedAttack,
            _ => Stat.Potential,
        };
        Stat accuracyStat = (art.Skell ? melee : groundMeleeAccuracy) ? Stat.MeleeAccuracy : Stat.RangedAccuracy;
        int? evasion = scenario.CustomEvasion ?? (enemy is null ? null : stats.EnemyStat(enemy,
            Math.Clamp(scenario.EnemyLevel, enemy.MinimumLevel, enemy.MaximumLevel), Stat.Evasion));

        float auraAssault = 1;
        int softening = 0;
        int coreCrusher = 0;
        float damagePercent = 100;
        int skellAttackBonus = 0;
        int skellAccuracyBonus = 0;
        bool ignoreResistance = false;
        bool targetsPart = scenario.Appendage is not null;
        string? activeAura = attacker.FirstOrDefault(status => status.Definition.Kind == 3)?.Definition.Name;

        if (!art.Skell)
        {
            int color = (int)art.Category;
            int colorBonus = color < catalog.OverdriveDamageByArtColor.Length ? catalog.OverdriveDamageByArtColor[color] : 0;
            int countInEffect = Math.Clamp(overdriveCount, 0, OverdriveMax);
            if (!comboInterrupted && countInEffect > 0 && colorBonus > 0)
            {
                float bonus = countInEffect * (colorBonus * 0.1f);
                damagePercent += bonus;
                modifiers.Add(new("Overdrive", $"+{bonus:0.##}% damage"));
            }

            var activeClass = catalog.ClassById[build.ClassId];
            foreach (var choice in build.Skills.Take(activeClass.SkillSlots))
            {
                var skill = catalog.SkillById[choice.Id];
                ApplyEffect(skill.Effects[choice.Rank - 1], skill.Name);
            }
            foreach (var (slot, selected) in build.Gear)
            {
                var item = catalog.GearById[selected.Id];
                if (!item.IsGround)
                {
                    continue;
                }
                foreach (var augment in stats.GearEffects(item, selected))
                {
                    if (!catalog.EffectById.TryGetValue(augment.EffectId, out var effect) ||
                        (effect.DrawnWeaponOnly && item.IsWeapon && slot != attack.Slot))
                    {
                        continue;
                    }
                    ApplyEffect(effect.Id, augment.Name);
                }
            }
        }
        else
        {
            notes.Add("Some Skell attack inputs and conditional effects remain provisional.");
            if (overdriveFrame is { } frame)
            {
                // The attack input getter applies job 11 to both attack types before Art scaling.
                skellAttackBonus = frame.OverdriveBonus(SkellOverdriveEffectKind.MeleeDamage);
                skellAccuracyBonus = frame.OverdriveBonus(SkellOverdriveEffectKind.AccuracyAndEvasion);
                int bonus = frame.OverdriveBonus(SkellOverdriveEffectKind.Damage);
                bonus += art.Action switch
                {
                    1 or 2 or 13 => skellAttackBonus,
                    3 or 4 or 14 => frame.OverdriveBonus(SkellOverdriveEffectKind.RangedDamage),
                    _ => 0,
                };
                if (bonus != 0)
                {
                    damagePercent += bonus;
                    modifiers.Add(new("Skell Overdrive", $"+{bonus}% damage"));
                }
                if (skellAttackBonus != 0)
                {
                    modifiers.Add(new("Skell Overdrive", $"+{skellAttackBonus}% attack stat"));
                }
                if (skellAccuracyBonus != 0)
                {
                    modifiers.Add(new("Skell Overdrive", $"+{skellAccuracyBonus}% accuracy stat"));
                }
                if (targetsPart && frame.HasOverdriveEffect(SkellOverdriveEffectKind.AppendageDamage))
                {
                    notes.Add("Double Crush is excluded from this estimate.");
                }
            }
        }
        ApplyEffect(rank.EffectId, art.Name, fromArt: true);
        foreach (var (status, amount) in new[] { (3, 50), (HasStatus(defender, 6) ? 6 : 254, 50), (7, 100) })
        {
            if (HasStatus(defender, status))
            {
                damagePercent += amount;
                modifiers.Add(new(catalog.StatusById[status].Name, $"+{amount}% damage"));
            }
        }
        foreach (var status in attacker)
        {
            foreach (var effect in status.Definition.Effects)
            {
                int magnitude = effect.Magnitudes[status.Tier - 1];
                float bonus = effect.Code switch
                {
                    "BUF_EFF_BULLET_CHARGE" when art.ArtNumber != 0 => magnitude,
                    "BUF_EFF_HPMIN_DMG_UP" => magnitude * (100 - Math.Clamp(scenario.PlayerHpPercent, 0, 100)) * Percent,
                    "BUF_EFF_FIGHT_DAMAGE_UP4" when art.Action is 1 or 2 or 13 => magnitude,
                    "BUF_EFF_SHOOT_DAMAGE_UP4" when art.Action is 3 or 4 or 14 => magnitude,
                    _ => 0,
                };
                if (bonus != 0)
                {
                    damagePercent += bonus;
                    modifiers.Add(new(status.Definition.Name, $"+{bonus:0.##}% damage"));
                }
            }
        }

        decimal? hitChance = null;
        if (!art.Skell && defender.Any(status => status.Definition.Id is 3 or 6 or 7 or 254))
        {
            hitChance = 1;
            modifiers.Add(new("Target reaction", "Guaranteed hit"));
        }
        else if (!art.Skell && defender.Any(status => status.Definition.Effects.Any(effect =>
                     effect.Code is "BUF_EFF_VISION" or "BUF_EFF_VISION_ENEMY")))
        {
            hitChance = 0;
            modifiers.Add(new("Decoy", "Ordinary hit blocked"));
        }
        else if (evasion is int targetEvasion)
        {
            int effectiveAccuracy = (int)BattleStat(sheet[accuracyStat], accuracyStat, attacker, skellAccuracyBonus);
            if (scenario.Position == AttackPosition.Rear)
            {
                effectiveAccuracy = (int)(effectiveAccuracy * 1.25f);
            }
            float elevation = scenario.Elevation switch { AttackElevation.Above => 1.25f, AttackElevation.Below => 1.10f, _ => 1 };
            effectiveAccuracy = (int)((int)(effectiveAccuracy * elevation) * auraAssault);
            int effectiveEvasion = (int)BattleStat(targetEvasion, Stat.Evasion, defender);
            int baseChance = Math.Clamp(effectiveAccuracy - effectiveEvasion + catalog.BaseEvasion, 10, 98);
            hitChance = Math.Clamp(baseChance + art.AttackCorrection, 0, 100) / 100m;
        }
        if (rolledDebuff)
        {
            return new DamageEstimate(attribute, count, null, null, hitChance, null,
                "This Art rolls to hit but deals no direct damage. Debuff infliction is a separate check.") { Modifiers = modifiers };
        }
        decimal? criticalChance = null;
        if (enemy is not null)
        {
            int targetLevel = Math.Clamp(scenario.EnemyLevel, enemy.MinimumLevel, enemy.MaximumLevel);
            int levelBonus = (int)(1.25f * Math.Clamp(build.Level - targetLevel, -20, 20));
            int horizontalBonus = scenario.Position == AttackPosition.Rear ? 10 : 0;
            int verticalBonus = scenario.Elevation switch { AttackElevation.Above => 20, AttackElevation.Below => 10, _ => 0 };
            int rating = StatusMagnitude(attacker, "BUF_EFF_CRITICAL_UP") + StatusMagnitude(attacker, "BUF_EFF_CRITICAL_UP2") +
                StatusMagnitude(attacker, "BUF_EFF_CRITICAL_UP4") - StatusMagnitude(attacker, "DEBUF_EFF_CRITICAL_DOWN");
            // The Skell actor resolves its pilot's level and adds the frame's critical rating buff.
            rating += overdriveFrame?.OverdriveBonus(SkellOverdriveEffectKind.CriticalChance) ?? 0;
            criticalChance = Math.Clamp(5 + rating + horizontalBonus + verticalBonus + levelBonus, 0, 100) / 100m;
        }

        if (defense is null || resistance is null && !ignoreResistance)
        {
            return new DamageEstimate(attribute, count, null, null, hitChance, null, "Choose a target or supply defense and resistance.");
        }

        var part = enemy?.Parts.FirstOrDefault(part => part.Id == scenario.Appendage);
        decimal? hardness = targetsPart ? scenario.AppendageHardness ?? part?.Multiplier : null;
        if (targetsPart && hardness is null)
        {
            return new DamageEstimate(attribute, count, null, null, hitChance, null, "The part’s hardness is unavailable. Enter a multiplier to estimate damage.");
        }
        if (targetsPart && softening > 0)
        {
            int index = Array.IndexOf(AppendageMultipliers, hardness!.Value);
            if (index < 0)
            {
                notes.Add("Appendage Crusher requires a game hardness tier. The custom multiplier was used as entered.");
            }
            else
            {
                hardness = AppendageMultipliers[Math.Min(index + softening, AppendageMultipliers.Length - 1)];
                modifiers.Add(new("Appendage Crusher", $"+{softening} softness tiers"));
            }
        }
        if (targetsPart)
        {
            modifiers.Add(new("Appendage hardness", $"×{hardness:0.##}"));
        }

        int resistancePercent = ignoreResistance ? 0 : resistance!.Value + ResistanceChange(attribute, defender);
        float attackPower = BattleStat(sheet[attackStat], attackStat, attacker, skellAttackBonus);
        if (!art.Skell && attackStat == Stat.Potential)
        {
            attackPower = art.Action == 10 ? 1 : (int)attackPower;
        }
        attackPower /= art.AttackStatDivisor;
        int stance = art.Skell || !groundMelee ? 0 : StatusMagnitude(attacker, "BUF_EFF_FIGHT_ATK_UP") -
            StatusMagnitude(attacker, "DEBUF_EFF_FIGHT_ATK_DOWN");
        if (stance != 0)
        {
            modifiers.Add(new("Stance", $"×{(100 + stance) / 100m:0.##} attack"));
        }
        var weapon = stats.Weapon(build, attack.Slot);
        float spread = (float)weapon.Power * weapon.Stability * Percent;
        float lowWeapon = weapon.Power - spread;
        float highWeapon = lowWeapon + spread * 2;
        float power = rank.Power * Percent;
        int ratio = catalog.DefenseRatios[(int)attribute - 1];
        float defenseReduction = (defense.Value * (ratio * Percent)) * power;
        float resistanceFactor = Math.Max(0, 100 - resistancePercent);
        float partMultiplier = (float)(hardness ?? 1);
        int cooldownPercent = art.CooldownBonuses.FirstOrDefault(bonus => bonus.Stage == (int)stage && bonus.Type == 0)?.Percent ?? 100;
        if (cooldownPercent != 100)
        {
            modifiers.Add(new("Cooldown damage bonus", $"×{cooldownPercent / 100m:0.##} after cap"));
        }
        if (coreCrusher != 0)
        {
            modifiers.Add(new("Core Crusher", $"×{1 + coreCrusher / 100m:0.##} body damage after cap. Appendage damage is 0."));
        }

        float low = RollBase(lowWeapon, damagePercent);
        float high = RollBase(highWeapon, damagePercent);
        int minimum = FinishDamage((int)low);
        int maximum = FinishDamage((int)high + RollLimit(high) - 1);
        float criticalLow = RollBase(lowWeapon, damagePercent + 25);
        float criticalHigh = RollBase(highWeapon, damagePercent + 25);
        if (excluded.Count != 0)
        {
            notes.Add($"Excluded effects: {string.Join(", ", excluded)}.");
        }
        var excludedStatuses = statuses.Where(status => status.Definition.Effects.Any(effect => !ModelsStatus(status.Definition, effect.Code)))
            .Select(status => status.Definition.Name).Distinct().ToArray();
        if (excludedStatuses.Length > 0)
        {
            notes.Add($"Some effects of {string.Join(", ", excludedStatuses)} are unresolved.");
        }

        int criticalMinimum = FinishDamage((int)criticalLow);
        int criticalMaximum = FinishDamage((int)criticalHigh + RollLimit(criticalHigh) - 1);
        decimal? expected = null;
        if (hitChance == 0)
        {
            expected = 0;
        }
        else if (hitChance is decimal probability && criticalChance is decimal criticalProbability &&
                 excluded.Count == 0 && excludedStatuses.Length == 0)
        {
            expected = (MeanLandedDamage(damagePercent) * (1 - criticalProbability) +
                MeanLandedDamage(damagePercent + 25) * criticalProbability) * count * probability;
        }
        return new DamageEstimate(attribute, count, minimum, maximum, hitChance, expected,
            notes.Count == 0 ? null : string.Join(" ", notes))
        {
            Modifiers = modifiers,
            CriticalMinimum = criticalMinimum,
            CriticalMaximum = criticalMaximum,
            CriticalChance = criticalChance,
            PreventsAppendageDamage = coreCrusher != 0,
        };

        float RollBase(float weaponPower, float damageModifier)
        {
            float attack = (attackPower * power + weaponPower) * ((100 + stance) * Percent) * auraAssault;
            int intermediate = (int)(Math.Max(0, attack - defenseReduction) * resistanceFactor * Percent * partMultiplier);
            return intermediate * damageModifier * Percent;
        }

        int FinishDamage(int value)
        {
            int capped = Math.Clamp(value, 1, OrdinaryDamageCap);
            if (cooldownPercent != 100)
            {
                capped = (int)((float)cooldownPercent * capped * Percent);
            }
            return coreCrusher == 0 ? capped : (int)(capped * MathF.FusedMultiplyAdd(coreCrusher, Percent, 1));
        }

        decimal MeanLandedDamage(float damageModifier)
        {
            int weaponSamples = spread == 0 ? 1 : 64;
            decimal total = 0;
            for (int sample = 0; sample < weaponSamples; sample++)
            {
                float rolledWeapon = lowWeapon + (spread * 2) * ((sample + 0.5f) / weaponSamples);
                float basis = RollBase(rolledWeapon, damageModifier);
                int first = (int)basis;
                int rolls = RollLimit(basis);
                int last = first + rolls - 1;
                if (first >= 1 && last <= OrdinaryDamageCap && cooldownPercent == 100 && coreCrusher == 0)
                {
                    total += (first + last) / 2m;
                    continue;
                }

                int randomSamples = Math.Min(rolls, 64);
                long sum = 0;
                for (int index = 0; index < randomSamples; index++)
                {
                    sum += FinishDamage(first + (int)((index + 0.5) * rolls / randomSamples));
                }
                total += sum / (decimal)randomSamples;
            }
            return total / weaponSamples;
        }

        void ApplyEffect(int id, string name, bool fromArt = false)
        {
            if (id == 0 || !catalog.EffectById.TryGetValue(id, out var effect))
            {
                return;
            }
            if (!SupportsEffect(effect))
            {
                if (fromArt)
                {
                    excluded.Add(name);
                }
                return;
            }
            if (art.Skell && effect.Type != 19 && effect.Type != 78)
            {
                if (fromArt)
                {
                    excluded.Add(name);
                }
                return;
            }
            bool matches = effect.Condition switch
            {
                1 => true,
                10 => previousCombo == 81,
                11 => previousCombo == 82,
                12 => scenario.Position == AttackPosition.Front,
                13 => scenario.Position == AttackPosition.Side,
                14 => scenario.Position == AttackPosition.Rear,
                15 => scenario.Elevation == AttackElevation.Above,
                17 => HasStatus(defender, 3),
                20 => HasStatus(defender, 10),
                22 => HasStatus(defender, 28),
                23 => HasStatus(defender, 29),
                24 => HasStatus(defender, 12),
                57 => attribute == Attribute.Physical,
                58 => attribute == Attribute.Beam,
                59 => attribute == Attribute.Ether,
                60 => attribute == Attribute.Thermal,
                61 => attribute == Attribute.Electric,
                62 => attribute == Attribute.Gravity,
                87 => activeAura is not null,
                _ => false,
            };
            if (!matches)
            {
                return;
            }
            switch (effect.Type)
            {
                case 19:
                case 31 when attribute == Attribute.Electric:
                    damagePercent += effect.Amount;
                    modifiers.Add(new(name, $"+{effect.Amount}% damage"));
                    break;
                case 20:
                    float bonus = (100 - Math.Clamp(scenario.PlayerHpPercent, 0, 100)) * effect.Amount * Percent;
                    if (bonus != 0)
                    {
                        damagePercent += bonus;
                        modifiers.Add(new(name, $"+{bonus:0.##}% damage from missing HP"));
                    }
                    break;
                case 30 when targetsPart:
                    coreCrusher = effect.Amount;
                    break;
                case 53 when groundMelee:
                    auraAssault = MathF.FusedMultiplyAdd(effect.Amount, Percent, 1);
                    modifiers.Add(new(name, $"×{auraAssault:0.##} melee attack and accuracy"));
                    break;
                case 69 when targetsPart:
                    softening++;
                    break;
                case 78:
                    ignoreResistance = true;
                    modifiers.Add(new(name, "Attribute resistance set to 0"));
                    break;
            }
        }
    }

    internal static bool SupportsEffect(EffectDefinition effect) => effect.Chance == 100 && (
        effect.Group == 17 && effect.Type == 53 && effect.Condition == 87 ||
        effect.Group == 5 && (effect.Type == 19 && effect.Condition is 1 or 10 or 11 or 12 or 13 or 14 or 15 or
            17 or 20 or 22 or 23 or 24 or 57 or 58 or 59 or 60 or 61 or 62 or 87 ||
            effect.Type is 20 or 69 or 78 && effect.Condition == 1 ||
            effect.Type == 30 && effect.Condition == 59 || effect.Type == 31 && effect.Condition == 23));

    private static int RollLimit(float value) => (int)MathF.FusedMultiplyAdd(value, 0.05f, 2f);

    private static bool HasStatus(IEnumerable<ActiveStatus> statuses, int id) =>
        statuses.Any(status => status.Definition.Id == id);

    public IReadOnlyList<ActiveStatus> StartingStatuses(CombatScenario scenario)
    {
        var active = new List<ActiveStatus>();
        var weather = catalog.Weather.FirstOrDefault(row => row.Id == scenario.WeatherId);
        if (weather is not null)
        {
            foreach (var effect in weather.Effects)
            {
                int playerTier = scenario.Skell ? effect.SkellTier : effect.GroundTier;
                if (playerTier > 0)
                {
                    ApplyStatus(active, new StatusChoice(effect.Status, playerTier, CombatSide.Player), 0, persistent: true);
                }
                if (effect.EnemyTier > 0)
                {
                    ApplyStatus(active, new StatusChoice(effect.Status, effect.EnemyTier, CombatSide.Target), 0, persistent: true);
                }
            }
        }
        foreach (var effect in scenario.Effects)
        {
            ApplyStatus(active, effect, 0, persistent: effect.Duration is null);
        }
        return active;
    }

    public IReadOnlyList<CombatEvent> Run(BuildDocument build) => new Timeline(this, build).Run();

    private void ApplyStatus(List<ActiveStatus> active, StatusChoice choice, decimal time, bool persistent = false,
        DamageEstimate? triggeringHit = null)
    {
        if (!catalog.StatusById.TryGetValue(choice.Id, out var status))
        {
            return;
        }
        int tier = Math.Clamp(choice.Tier, 1, status.Durations.Length);
        decimal duration = choice.Duration ?? status.Durations[tier - 1] / FramesPerSecond;
        decimal expiration = persistent ? decimal.MaxValue : time + Math.Clamp(duration, 0.01m, 3600m);
        int index = active.FindIndex(s => s.Side == choice.Side && (s.Definition.Id == status.Id ||
            status.Group != 0 && s.Definition.Group == status.Group));
        PeriodicDamage? priorDamage = null;
        if (index >= 0)
        {
            var previous = active[index];
            if (status.Kind != 3 && previous.Definition.Id == status.Id && previous.Tier > tier)
            {
                return;
            }
            if (previous.Definition.Id == status.Id && previous.Until > time)
            {
                priorDamage = previous.PeriodicDamage;
                if (status.Kind == 2 || priorDamage is not null)
                {
                    expiration = Math.Max(expiration, previous.Until);
                }
            }
            active.RemoveAt(index);
        }
        PeriodicDamage? periodicDamage = null;
        int? minimum = priorDamage?.SourceMinimum ?? triggeringHit?.Minimum;
        int? maximum = priorDamage?.SourceMaximum ?? triggeringHit?.Maximum;
        if (choice.Side == CombatSide.Target && minimum is int sourceMinimum && maximum is int sourceMaximum)
        {
            var effect = status.Effects.FirstOrDefault(effect => effect.Interval > 0 &&
                effect.Code is "DEBUF_EFF_HEAT_CHARGE" or "DEBUF_EFF_ELECTRO_CHARGE");
            if (effect is not null)
            {
                decimal interval = effect.Interval / FramesPerSecond;
                Attribute attribute = effect.Code == "DEBUF_EFF_HEAT_CHARGE" ? Attribute.Thermal : Attribute.Electric;
                int magnitude = effect.Magnitudes[tier - 1];
                periodicDamage = new PeriodicDamage(attribute, sourceMinimum, sourceMaximum, magnitude, interval, time + interval);
            }
        }
        active.Add(new ActiveStatus(status, tier, choice.Side, expiration) { PeriodicDamage = periodicDamage });
    }

    private static float BattleStat(int value, Stat stat, IEnumerable<ActiveStatus> statuses, int extraPercent = 0)
    {
        int percent = statuses.SelectMany(s => s.Definition.Effects.Select(e => Modifier(e.Code) is var modifier &&
            modifier.Stat == stat ? modifier.Sign * e.Magnitudes[s.Tier - 1] : 0)).Sum();
        if (stat is Stat.MeleeAccuracy or Stat.RangedAccuracy or Stat.Evasion)
        {
            percent += StatusMagnitude(statuses, "BUF_EFF_ALL_STATUS_UP") + StatusMagnitude(statuses, "BUF_EFF_DEX_EVA_UP") -
                StatusMagnitude(statuses, "DEBUF_EFF_BLACK_SIGHT");
        }
        else if (stat is Stat.MeleeAttack or Stat.RangedAttack or Stat.Potential)
        {
            percent += StatusMagnitude(statuses, "BUF_EFF_ALL_STATUS_UP") + StatusMagnitude(statuses, "BUF_EFF_POWER_UP");
            if (stat != Stat.Potential)
            {
                string penalty = stat == Stat.MeleeAttack ? "DEBUF_EFF_POWER_DOWN" : "DEBUF_EFF_BLACK_SIGHT";
                percent -= StatusMagnitude(statuses, penalty) + StatusMagnitude(statuses, "DEBUF_EFF_VOID_SPEAR_POWER_DOWN");
            }
        }
        return (float)value * (100 + percent + extraPercent) * Percent;
    }

    private static int ResistanceChange(Attribute attribute, IEnumerable<ActiveStatus> statuses)
    {
        Stat stat = (Stat)((int)Stat.Physical + (int)attribute - 1);
        return statuses.SelectMany(s => s.Definition.Effects.Select(e => Modifier(e.Code) is var modifier &&
                   modifier.Stat == stat ? modifier.Sign * e.Magnitudes[s.Tier - 1] : 0)).Sum() +
            StatusMagnitude(statuses, "BUF_EFF_ALL_RESIST_UP") + StatusMagnitude(statuses, "BUF_EFF_ALL_RESIST_UP3") -
            StatusMagnitude(statuses, "DEBUF_EFF_ALL_RESIST_DOWN") - StatusMagnitude(statuses, "DEBUF_EFF_VOID_CORE_RATE");
    }

    private static int StatusMagnitude(IEnumerable<ActiveStatus> statuses, string code) => statuses
        .Sum(status => status.Definition.Effects.Where(effect => effect.Code == code).Sum(effect => effect.Magnitudes[status.Tier - 1]));

    private static bool ModelsStatus(StatusDefinition status, string code) => Modifier(code).Sign != 0 ||
        status.Id is 3 or 6 or 7 or 254 || code is "BUF_EFF_FIGHT_ATK_UP" or "DEBUF_EFF_FIGHT_ATK_DOWN" or
        "BUF_EFF_ALL_STATUS_UP" or "BUF_EFF_DEX_EVA_UP" or "DEBUF_EFF_BLACK_SIGHT" or "BUF_EFF_CRITICAL_UP" or
        "BUF_EFF_CRITICAL_UP2" or "BUF_EFF_CRITICAL_UP4" or "DEBUF_EFF_CRITICAL_DOWN" or "BUF_EFF_POWER_UP" or
        "DEBUF_EFF_POWER_DOWN" or "DEBUF_EFF_VOID_SPEAR_POWER_DOWN" or "DEBUF_EFF_SLOW" or "BUF_EFF_VISION" or
        "BUF_EFF_VISION_ENEMY" or "BUF_EFF_ALL_RESIST_UP" or "BUF_EFF_ALL_RESIST_UP3" or "DEBUF_EFF_ALL_RESIST_DOWN" or
        "DEBUF_EFF_VOID_CORE_RATE" or "BUF_EFF_BULLET_CHARGE" or "BUF_EFF_HPMIN_DMG_UP" or
        "BUF_EFF_FIGHT_DAMAGE_UP4" or "BUF_EFF_SHOOT_DAMAGE_UP4" or "DEBUF_EFF_DOT_DAMAGE_UP" or
        "DEBUF_EFF_HEAT_CHARGE" or "DEBUF_EFF_ELECTRO_CHARGE";

    private static (Stat Stat, int Sign) Modifier(string code) => code switch
    {
        "BUF_EFF_FIGHT_UP" or "BUF_EFF_FIGHT_UP3" or "BUF_EFF_FIGHT_UP4" => (Stat.MeleeAttack, 1),
        "BUF_EFF_SHOOT_UP" or "BUF_EFF_SHOOT_UP3" or "BUF_EFF_SHOOT_UP4" => (Stat.RangedAttack, 1),
        "BUF_EFF_FIGHT_DEX_UP" => (Stat.MeleeAccuracy, 1),
        "BUF_EFF_SHOOT_DEX_UP" => (Stat.RangedAccuracy, 1),
        "BUF_EFF_EVA_UP" => (Stat.Evasion, 1),
        "BUF_EFF_MIND_UP" or "BUF_EFF_MIND_UP2" or "BUF_EFF_MIND_UP3" => (Stat.Potential, 1),
        "DEBUF_EFF_FIGHT_DOWN" or "DEBUF_EFF_FIGHT_DOWN2" => (Stat.MeleeAttack, -1),
        "DEBUF_EFF_SHOOT_DOWN" or "DEBUF_EFF_SHOOT_DOWN2" => (Stat.RangedAttack, -1),
        "DEBUF_EFF_MIND_DOWN" or "DEBUF_EFF_MIND_DOWN2" => (Stat.Potential, -1),
        "DEBUF_EFF_FIGHT_DEX_DOWN" or "DEBUF_EFF_FIGHT_DEX_DOWN2" => (Stat.MeleeAccuracy, -1),
        "DEBUF_EFF_SHOOT_DEX_DOWN" or "DEBUF_EFF_SHOOT_DEX_DOWN2" => (Stat.RangedAccuracy, -1),
        "DEBUF_EFF_PHYSICS_DOWN" => (Stat.Physical, -1),
        "DEBUF_EFF_BEAM_DOWN" => (Stat.Beam, -1),
        "DEBUF_EFF_DARK_DOWN" => (Stat.Ether, -1),
        "DEBUF_EFF_FERVOR_DOWN" => (Stat.Thermal, -1),
        "DEBUF_EFF_THUNDER_DOWN" => (Stat.Electric, -1),
        "DEBUF_EFF_GRAVITY_DOWN" => (Stat.Gravity, -1),
        "BUF_EFF_PHYSICS_UP" => (Stat.Physical, 1),
        "BUF_EFF_BEAM_UP" => (Stat.Beam, 1),
        "BUF_EFF_DARK_UP" => (Stat.Ether, 1),
        "BUF_EFF_FERVOR_UP" => (Stat.Thermal, 1),
        "BUF_EFF_THUNDER_UP" => (Stat.Electric, 1),
        "BUF_EFF_GRAVITY_UP" => (Stat.Gravity, 1),
        _ => default,
    };

    private sealed class Timeline(CombatCalculator owner, BuildDocument build)
    {
        private readonly List<ActiveStatus> active = [..owner.StartingStatuses(build.Scenario)];
        private readonly List<CombatEvent> events = [];
        private readonly Dictionary<(string Id, GearSlot Slot), Recharge> cooldowns = [];
        private readonly PriorityQueue<Impact, (decimal Time, int Order)> impacts = new();
        private readonly CombatScenario scenario = build.Scenario;
        private readonly FrameDefinition? skellFrame = build.Scenario.Skell && build.FrameId is int frameId
            ? owner.Catalog.FrameById.GetValueOrDefault(frameId) : null;
        private decimal time;
        private decimal overdriveUntil;
        private int impactOrder;
        private int count;
        private decimal aux = Math.Clamp(build.Scenario.AuxEnergy, 0, 240);
        private readonly StatSheet sheet = owner.stats.Calculate(build, build.Scenario.Skell);
        private int resource;
        private int fuel;
        private GearSlot weapon = GearSlot.Ranged;
        private ArtCategory previousCategory;
        private int previousCombo;
        private decimal previousComboUntil;
        private bool InOverdrive => time < overdriveUntil;

        public IReadOnlyList<CombatEvent> Run()
        {
            resource = Math.Clamp(scenario.StartingResource, 0, Math.Max(0, sheet[Stat.Resource]));
            fuel = Math.Clamp(scenario.StartingFuel ?? sheet[Stat.Fuel], 0, Math.Max(0, sheet[Stat.Fuel]));
            var attacks = owner.AvailableArts(build).ToArray();
            foreach (var entry in build.Scenario.Steps.OrderBy(step => step.Time))
            {
                AdvanceTo(entry.Time);
                switch (entry.Action)
                {
                    case TimelineAction.Art:
                        var attack = attacks.FirstOrDefault(a => a.Art.Id == entry.Art && a.Slot == entry.Mount);
                        Cast(entry, attack);
                        break;
                    case TimelineAction.ApplyStatus:
                        owner.ApplyStatus(active, new StatusChoice(entry.Status, entry.Tier, entry.Side, entry.Duration), time);
                        Add(owner.StatusLabel(entry.Status), $"Applied to {entry.Side.ToString().ToLowerInvariant()}.");
                        break;
                    case TimelineAction.ClearStatus:
                        active.RemoveAll(status => status.Side == entry.Side && status.Definition.Id == entry.Status);
                        Add(owner.StatusLabel(entry.Status), $"Removed from {entry.Side.ToString().ToLowerInvariant()}.");
                        break;
                    case TimelineAction.SwitchWeapon:
                        if (!scenario.Skell && entry.Mount is GearSlot.Melee or GearSlot.Ranged)
                        {
                            weapon = entry.Mount.Value;
                            Add("Switch weapon", weapon.ToString());
                        }
                        break;
                    case TimelineAction.Overdrive:
                        ActivateOverdrive();
                        break;
                    case TimelineAction.CockpitTime:
                        if (scenario.Skell)
                        {
                            cooldowns.Clear();
                            Add("Cockpit Time", "All Skell Arts reset.");
                        }
                        break;
                }
            }

            while (impacts.TryPeek(out _, out var next))
            {
                AdvanceTo(next.Time);
            }
            while (NextPeriodicTick() is decimal nextTick)
            {
                AdvanceClock(nextTick);
            }
            if (skellFrame is not null && InOverdrive)
            {
                AdvanceClock(overdriveUntil);
            }
            return events;
        }

        private void Cast(TimelineStep entry, ArtAttack? attack)
        {
            if (attack is null)
            {
                Add("Unavailable Art", "Equip the matching weapon and Art in this build.", invalid: true);
                return;
            }
            var art = attack.Art;
            var rank = art.Ranks[attack.Rank - 1];
            var gear = owner.planner.GetGear(build, attack.Slot)!;
            var key = (art.Id, attack.Slot);
            var recharge = cooldowns.GetValueOrDefault(key);
            decimal remaining = recharge?.Primary ?? 0;
            var stage = CooldownStage.Primary;
            decimal cost = 0;
            bool quick = entry.QuickCooldown && (!scenario.Skell || scenario.AllowSkellQuickCooldown);
            if (remaining > 0.001m)
            {
                if (!quick)
                {
                    Add(art.Name, $"Primary cooldown has {remaining:0.##} s remaining.", invalid: true);
                    return;
                }
                cost = decimal.Ceiling(remaining) * (scenario.Skell ? 2 : 1);
            }
            else if (!scenario.Skell && recharge is not null)
            {
                if (recharge.Secondary > 0.001m && quick)
                {
                    cost = decimal.Ceiling(recharge.Secondary);
                    stage = CooldownStage.Secondary;
                }
                else if (recharge.Secondary <= 0.001m)
                {
                    stage = CooldownStage.Secondary;
                    if (InOverdrive && (recharge.Tertiary <= 0.001m || quick))
                    {
                        cost = decimal.Ceiling(recharge.Tertiary);
                        stage = CooldownStage.Tertiary;
                    }
                }
            }
            if (aux < cost)
            {
                Add(art.Name, $"Quick Cooldown requires {cost:0} aux energy.", invalid: true);
                return;
            }
            bool zeroFuel = InOverdrive && skellFrame?.HasOverdriveEffect(SkellOverdriveEffectKind.ZeroFuel) == true;
            int fuelCost = scenario.Skell && !zeroFuel ? art.Fuel : 0;
            if (resource < art.Tp || fuel < fuelCost)
            {
                Add(art.Name, "Insufficient TP or fuel.", invalid: true);
                return;
            }
            resource -= art.Tp;
            fuel -= fuelCost;
            aux -= cost;
            decimal cooldown = (art.Skell ? gear.Recast : rank.Cooldown) / FramesPerSecond;
            cooldowns[key] = new Recharge(cooldown, cooldown * 0.75m, cooldown * 0.75m);
            weapon = attack.Slot;
            var prior = previousCategory;
            previousCategory = art.Category;
            bool interrupted = prior is ArtCategory.Melee or ArtCategory.Ranged &&
                art.Category is ArtCategory.Melee or ArtCategory.Ranged && prior != art.Category;

            int[] frames = art.HitFrames.Length == 0 ? [0] : art.HitFrames;
            for (int i = 0; i < frames.Length; i++)
            {
                int hits = frames.Length == 1 ? Math.Max(1, art.Shots) : 1;
                impacts.Enqueue(new Impact(attack, stage, hits, interrupted, prior == ArtCategory.Support,
                    i == frames.Length - 1, entry.AssumeDebuffLands, previousCombo, previousComboUntil),
                    (time + frames[i] / FramesPerSecond, impactOrder++));
            }
            previousCombo = art.Combo;
            previousComboUntil = time + Math.Max(frames.Max(), art.CancelFrame) / FramesPerSecond + 5;
            Add(art.Name, $"{stage} cooldown{(cost > 0 ? " · Quick Cooldown estimate" : "")}.");
        }

        private void AdvanceTo(decimal when)
        {
            while (impacts.TryPeek(out _, out var next) && next.Time <= when)
            {
                AdvanceClock(next.Time);
                Resolve(impacts.Dequeue());
            }
            AdvanceClock(when);
        }

        private void AdvanceClock(decimal when)
        {
            while (true)
            {
                decimal expiration = active.Where(status => status.Until <= when).Select(status => status.Until)
                    .DefaultIfEmpty(decimal.MaxValue).Min();
                decimal tick = NextPeriodicTick() ?? decimal.MaxValue;
                decimal next = Math.Min(expiration, tick);
                if (skellFrame is not null && InOverdrive) next = Math.Min(next, overdriveUntil);
                if (next > when)
                {
                    break;
                }
                AdvanceRecharge(next);
                for (int index = 0; index < active.Count; index++)
                {
                    var status = active[index];
                    if (status.PeriodicDamage is { } periodic && periodic.NextTick == next)
                    {
                        ResolveTick(status, periodic);
                        active[index] = status with { PeriodicDamage = periodic with { NextTick = next + periodic.Interval } };
                    }
                }
                foreach (var status in active.Where(status => status.Until <= next).ToArray())
                {
                    active.Remove(status);
                    Add(status.Definition.Name, "Expired.");
                }
            }
            AdvanceRecharge(when);
        }

        private decimal? NextPeriodicTick() => active.Where(status => status.PeriodicDamage?.NextTick <= status.Until)
            .Min(status => status.PeriodicDamage?.NextTick);

        private void ResolveTick(ActiveStatus status, PeriodicDamage periodic)
        {
            var defender = active.Where(effect => effect.Side == CombatSide.Target).ToArray();
            int? resistance = scenario.CustomResistance ?? owner.EnemyResistance(scenario.EnemyId, periodic.Attribute);
            int conduction = StatusMagnitude(defender, "DEBUF_EFF_DOT_DAMAGE_UP");
            int? minimum = resistance is null ? null : TickDamage(periodic.SourceMinimum, resistance.Value);
            int? maximum = resistance is null ? null : TickDamage(periodic.SourceMaximum, resistance.Value);
            var estimate = new DamageEstimate(periodic.Attribute, 1, minimum, maximum, 1, null,
                resistance is null ? "Target resistance is unavailable." : null)
            {
                Modifiers = conduction == 0 ? [] : [new("Conduction Rise", $"+{conduction}% tick damage")],
            };
            Add(status.Definition.Name, "Damage over time · normal-hit snapshot", estimate);

            int TickDamage(int triggeringDamage, int targetResistance)
            {
                int source = (int)(triggeringDamage * 100f * Percent);
                float snapshot = (float)source * periodic.Magnitude * Percent;
                int boosted = (int)MathF.FusedMultiplyAdd(snapshot * conduction, Percent, snapshot);
                return (int)((float)boosted * Math.Max(0, 100 - targetResistance - ResistanceChange(periodic.Attribute, defender)) * Percent);
            }
        }

        private void AdvanceRecharge(decimal when)
        {
            bool endingSkellOverdrive = skellFrame is not null && InOverdrive && when >= overdriveUntil;
            decimal boosted = InOverdrive ? Math.Max(0, Math.Min(when, overdriveUntil) - time) : 0;
            decimal normal = when - time - boosted;
            int slow = StatusMagnitude(active.Where(status => status.Side == CombatSide.Player), "DEBUF_EFF_SLOW");
            decimal baseRate = 1 - slow / 100m;
            decimal bonus = scenario.Skell
                ? (skellFrame?.OverdriveBonus(SkellOverdriveEffectKind.Cooldown) ?? 0) / 100m
                : owner.OverdriveRechargeBonus(count);
            foreach (var (key, recharge) in cooldowns)
            {
                recharge.Advance(boosted * (baseRate + bonus), secondary: !scenario.Skell, tertiary: !scenario.Skell);
                recharge.Advance(normal * baseRate, secondary: !scenario.Skell && key.Slot == weapon, tertiary: false);
            }
            time = when;
            if (!InOverdrive)
            {
                count = 0;
            }
            if (endingSkellOverdrive)
            {
                resource = Math.Max(0, resource - skellFrame!.OverdriveCost);
                Add("Overdrive end", $"{skellFrame.OverdriveCost:N0} GP spent.");
            }
        }

        private void Resolve(Impact impact)
        {
            var art = impact.Attack.Art;
            var rank = art.Ranks[impact.Attack.Rank - 1];
            int combo = time <= impact.PreviousComboUntil ? impact.PreviousCombo : 0;
            var estimate = owner.Estimate(build, impact.Attack, active, impact.Stage, count,
                impact.Interrupted, impact.Hits, combo, skellOverdrive: scenario.Skell && InOverdrive);
            if (estimate.Hits > 0)
            {
                Add(art.Name, $"Impact · {impact.Stage.ToString().ToLowerInvariant()}", estimate);
                if (InOverdrive && !scenario.Skell && !impact.Interrupted && estimate.HitChance != 0)
                {
                    count = Math.Min(owner.OverdriveMax, count + (impact.Hits * (impact.DoubleCount ? 2 : 1)));
                    if (art.Category == ArtCategory.Debuff)
                    {
                        resource += 10 * count * impact.Hits;
                    }
                }
            }
            if (!impact.Last)
            {
                return;
            }
            resource = Math.Min(sheet[Stat.Resource], resource + art.TpGain);
            if (InOverdrive && !scenario.Skell && art.Category is ArtCategory.Support or ArtCategory.Aura)
            {
                overdriveUntil += count * (art.Category == ArtCategory.Aura ? 0.1m : 0.05m);
            }
            if (art.BuffId != 0 && owner.GetStatus(art.BuffId) is { } status && rank.BuffTier > 0)
            {
                CombatSide side = status.Kind == 1 ? CombatSide.Target : CombatSide.Player;
                if (side == CombatSide.Player || impact.AssumeDebuff && estimate.HitChance != 0)
                {
                    int stageUpgrade = art.CooldownBonuses.Any(bonus => bonus.Stage == (int)impact.Stage && bonus.Type == status.Kind)
                        ? (int)impact.Stage - 1 : 0;
                    int tier = Math.Clamp(rank.BuffTier + stageUpgrade, 1, 6);
                    owner.ApplyStatus(active, new StatusChoice(status.Id, tier, side), time, triggeringHit: estimate);
                    Add(status.Name, $"Tier {tier} · {side}");
                }
                else
                {
                    Add(status.Name, "Infliction unknown. Enable assumed infliction on the Art to include it.");
                }
            }
        }

        private void Add(string label, string detail, DamageEstimate? damage = null, bool invalid = false) =>
            events.Add(new CombatEvent(time, label, detail, resource, fuel, aux, count, damage, invalid));

        private sealed class Recharge(decimal primary, decimal secondary, decimal tertiary)
        {
            public decimal Primary { get; private set; } = primary;
            public decimal Secondary { get; private set; } = secondary;
            public decimal Tertiary { get; private set; } = tertiary;

            public void Advance(decimal elapsed, bool secondary, bool tertiary)
            {
                decimal remainder = Math.Max(0, elapsed - Primary);
                Primary = Math.Max(0, Primary - elapsed);
                if (secondary)
                {
                    decimal excess = Math.Max(0, remainder - Secondary);
                    Secondary = Math.Max(0, Secondary - remainder);
                    if (tertiary)
                    {
                        Tertiary = Math.Max(0, Tertiary - excess);
                    }
                }
            }
        }

        private sealed record Impact(ArtAttack Attack, CooldownStage Stage, int Hits, bool Interrupted,
            bool DoubleCount, bool Last, bool AssumeDebuff, int PreviousCombo, decimal PreviousComboUntil);

        private void ActivateOverdrive()
        {
            if (!scenario.Skell)
            {
                int cost = owner.Catalog.Overdrive[0];
                if (resource < cost)
                {
                    Add("Overdrive", $"Requires {cost:N0} TP.", invalid: true);
                    return;
                }
                resource -= cost;
                overdriveUntil = Math.Max(time, overdriveUntil) + owner.OverdriveSeconds;
                Add("Overdrive", $"Active until {overdriveUntil:0.##} s. Activation shockwave is excluded.");
                return;
            }
            if (skellFrame is null || InOverdrive || fuel <= 0 || resource < skellFrame.OverdriveCost)
            {
                Add("Overdrive", InOverdrive ? "Skell Overdrive is already active." :
                    $"Requires a fueled Skell and {skellFrame?.OverdriveCost ?? 0:N0} GP.", invalid: true);
                return;
            }

            int duration = owner.Catalog.SkellOverdrivePhases.TakeWhile(phase => phase.Chance >= 100)
                .Sum(phase => phase.Seconds);
            overdriveUntil = time + duration;
            Add("Overdrive", $"Active until {overdriveUntil:0.##} s. Random extensions are excluded.");
        }
    }
    private int OverdriveMax => catalog.Overdrive[2];
    private decimal OverdriveSeconds => catalog.Overdrive[1] / 1000m;
    private decimal OverdriveRechargeBonus(int count) => (decimal)MathF.FusedMultiplyAdd(
        count, catalog.Overdrive[4] * 0.001f, catalog.Overdrive[3] * Percent);
    private int? EnemyResistance(int? id, Attribute attribute) => id is int enemyId && catalog.EnemyById.TryGetValue(enemyId, out var enemy)
        ? enemy.Resistances[(int)attribute - 1] : null;
    private StatusDefinition? GetStatus(int id) => catalog.StatusById.GetValueOrDefault(id);
    private string StatusLabel(int id) => GetStatus(id)?.Name ?? "Status";
}
