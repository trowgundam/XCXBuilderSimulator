namespace XCXBuilderSimulator.Shared;

public sealed record ArtAttack(ArtDefinition Art, GearSlot Slot, int Rank);
public sealed record ActiveStatus(StatusDefinition Definition, int Tier, CombatSide Side, decimal Until)
{
    internal PeriodicDamage? PeriodicDamage { get; init; }
    internal Regeneration? Regeneration { get; init; }
}
internal sealed record Regeneration(int Percent, decimal Interval, decimal NextTick);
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
    internal bool HitRollOnly { get; init; }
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
        int? hits = null, int previousCombo = 0, bool skellOverdrive = false) =>
        EstimateAtHp(build, attack, statuses, stage, overdriveCount, comboInterrupted, hits, previousCombo,
            skellOverdrive, build.Scenario.PlayerHpPercent, overdriveCount > 0);

    // BTL_Enhance 7315–7334 are Draw.OPENING-DMG I–XX. Ground gear uses
    // the same predicate but is outside the Skell opening scenario.
    private static bool IsSkellOpening(EffectDefinition effect) =>
        effect is { Id: >= 7315 and <= 7334, Group: 5, Type: 19, Condition: 76, Chance: 100 };

    internal bool HasOpeningDamage(BuildDocument build) => build.Scenario.Skell &&
        build.Gear.Values.Any(selected => catalog.GearById[selected.Id] is { IsGround: false } gear &&
            stats.GearEffects(gear, selected).Any(augment =>
                catalog.EffectById.TryGetValue(augment.EffectId, out var effect) && IsSkellOpening(effect)));

    internal DamageEstimate EstimateOpening(BuildDocument build, ArtAttack attack,
        IReadOnlyList<ActiveStatus> statuses, CooldownStage stage = CooldownStage.Primary, bool skellOverdrive = false) =>
        EstimateAtHp(build, attack, statuses, stage, 0, false, null, 0, skellOverdrive,
            build.Scenario.PlayerHpPercent, false, opening: true);

    private static bool DealsDirectDamage(ArtDefinition art, ArtRank rank) =>
        rank.Power > 0 && art.Action is not (6 or 7 or 8 or 9 or 10 or 11 or 15 or 16 or 17 or 18 or 19);

    // The Skell loader replaces ShotNum and the projectile count with the mounted
    // magazine (0x24e220). Arts with no shots use their animation hit frames.
    private int HitCount(BuildDocument build, ArtAttack attack)
    {
        var art = attack.Art;
        if (art.Skell && art.Shots > 0 && art.HitFrames.Length <= 1)
        {
            return Math.Max(1, stats.Weapon(build, attack.Slot).Magazine);
        }
        return Math.Max(1, Math.Max(art.Shots, art.HitFrames.Length));
    }

    private DamageEstimate EstimateAtHp(BuildDocument build, ArtAttack attack, IReadOnlyList<ActiveStatus> statuses,
        CooldownStage stage, int overdriveCount, bool comboInterrupted, int? hits, int previousCombo,
        bool skellOverdrive, int playerHpPercent, bool groundOverdrive, bool opening = false)
    {
        int missingHpPercent = 100 - Math.Clamp(playerHpPercent, 0, 100);
        var art = attack.Art;
        var rank = art.Ranks[attack.Rank - 1];
        var gear = planner.GetGear(build, attack.Slot);
        Attribute attribute = art.Attribute is Attribute.None or Attribute.Weapon
            ? gear?.Attribute ?? Attribute.None : art.Attribute;
        int count = hits ?? HitCount(build, attack);
        bool directDamage = DealsDirectDamage(art, rank);
        bool rolledDebuff = art.Action is 17 or 18;
        if (!directDamage && !rolledDebuff)
        {
            if (art.Action == 6 && gear is not null)
            {
                // 0x24eb78 scales Potential before adding weapon power. The heal
                // is a negative roll (0x82ec0), with no ordinary damage variance.
                var source = statuses.Where(s => s.Side == CombatSide.Player).ToArray();
                int potential = (int)BattleStat(stats.Calculate(build, art.Skell)[Stat.Potential], Stat.Potential, source);
                var healingWeapon = stats.Weapon(build, attack.Slot);
                float variance = (float)healingWeapon.Power * healingWeapon.Stability * Percent;
                float lower = healingWeapon.Power - variance;
                float scaled = potential * (rank.Power * Percent);
                int Heal(float roll, int rate) => Math.Clamp((int)((scaled + roll) * rate * Percent), 1, OrdinaryDamageCap);
                string Range(int rate) => $"{Heal(lower, rate):N0}–{Heal(lower + 2 * variance, rate):N0}";
                return new DamageEstimate(attribute, 0, null, null, null, null,
                    $"Base healing · {Range(100)} HP normal, {Range(125)} HP critical. Recipient modifiers and overhealing excluded.");
            }
            string detail = art.Action == 19 ? "This Art uses a special success roll that is unresolved."
                : art.Action == 16 ? "Exchanges current HP and TP, limited by their respective maxima."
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
        var defender = statuses.Where(s => s.Side == CombatSide.Target).ToArray();
        var attacker = statuses.Where(s => s.Side == CombatSide.Player).ToArray();
        var overdriveFrame = art.Skell && skellOverdrive && build.FrameId is int frameId
            ? catalog.FrameById.GetValueOrDefault(frameId) : null;
        var sheet = stats.Calculate(build, art.Skell);
        var modifiers = new List<DamageModifier>();
        var notes = new List<string>();
        var excluded = new SortedSet<string>(sheet.Unmodeled, StringComparer.OrdinalIgnoreCase);
        bool unresolvedDamage = sheet.HasUnresolvedDamageEffects;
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
        int redZone = 0;
        int criticalBonus = 0;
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
        foreach (var (slot, selected) in build.Gear)
        {
            var item = catalog.GearById[selected.Id];
            if (item.IsGround == art.Skell)
            {
                continue;
            }
            foreach (var augment in stats.GearEffects(item, selected))
            {
                if (!catalog.EffectById.TryGetValue(augment.EffectId, out var effect) ||
                    art.Skell && !SupportsSkellGear(effect) ||
                    (effect.DrawnWeaponOnly && item.IsWeapon && slot != attack.Slot))
                {
                    continue;
                }
                ApplyEffect(effect.Id, augment.Name);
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
                    // The attack setup adds positional and elemental boosts to the same field (0x24ed6c).
                    "BUF_EFF_BACK_ATTACK" when scenario.Position == AttackPosition.Rear => magnitude,
                    "BUF_EFF_BEAM_DAMAGE_UP" when attribute == Attribute.Beam => magnitude,
                    "BUF_EFF_THUNDER_DAMAGE_UP" when attribute == Attribute.Electric => magnitude,
                    "BUF_EFF_DARK_DAMAGE_UP" when attribute == Attribute.Ether => magnitude,
                    "BUF_EFF_BULLET_CHARGE" when art.ArtNumber != 0 => magnitude,
                    "BUF_EFF_HPMIN_DMG_UP" => magnitude * missingHpPercent * Percent,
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
            int baseChance = Math.Clamp(effectiveAccuracy + redZone - effectiveEvasion + catalog.BaseEvasion, 10, 98);
            hitChance = Math.Clamp(baseChance + art.AttackCorrection, 0, 100) / 100m;
        }
        if (rolledDebuff)
        {
            return new DamageEstimate(attribute, count, null, null, hitChance, null,
                "This Art rolls to hit but deals no direct damage. Debuff infliction is a separate check.") { HitRollOnly = true, Modifiers = modifiers };
        }
        decimal? criticalChance = null;
        if (enemy is not null)
        {
            int targetLevel = Math.Clamp(scenario.EnemyLevel, enemy.MinimumLevel, enemy.MaximumLevel);
            int levelBonus = (int)(1.25f * Math.Clamp(build.Level - targetLevel, -20, 20));
            int horizontalBonus = scenario.Position == AttackPosition.Rear ? 10 : 0;
            int verticalBonus = scenario.Elevation switch { AttackElevation.Above => 20, AttackElevation.Below => 10, _ => 0 };
            int rating = criticalBonus + redZone + StatusMagnitude(attacker, "BUF_EFF_CRITICAL_UP") + StatusMagnitude(attacker, "BUF_EFF_CRITICAL_UP2") +
                StatusMagnitude(attacker, "BUF_EFF_CRITICAL_UP4") - StatusMagnitude(attacker, "DEBUF_EFF_CRITICAL_DOWN");
            // The Skell actor resolves its pilot's level and adds the frame's critical rating buff.
            rating += overdriveFrame?.OverdriveBonus(SkellOverdriveEffectKind.CriticalChance) ?? 0;
            criticalChance = Math.Clamp(5 + rating + horizontalBonus + verticalBonus + levelBonus, 0, 100) / 100m;
        }

        int? defense = scenario.CustomDefense ?? enemy?.Defense;
        int? resistance = scenario.CustomResistance ?? enemy?.Resistances[(int)attribute - 1];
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
            attackPower = (int)attackPower;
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

        // Defender status percentages apply to the integer roll before the cap (0x7b174).
        int received = 100 + StatusMagnitude(defender, "DEBUF_EFF_DAMAGE_UP") -
            StatusMagnitude(defender, "BUF_EFF_DAMAGE_DOWN") - StatusMagnitude(defender, "BUF_EFF_DAMAGE_DOWN4") -
            StatusMagnitude(defender, "BUF_EFF_ENEMY_DEFENSE") - StatusMagnitude(defender, "BUF_EFF_ENEMY_BERSERK_DF");
        if (received != 100)
        {
            modifiers.Add(new("Target damage taken", $"{received}% before cap"));
        }
        float low = RollBase(lowWeapon, damagePercent);
        float high = RollBase(highWeapon, damagePercent);
        int minimum = FinishDamage((int)low);
        int maximum = FinishDamage((int)high + RollLimit(high) - 1);
        // 0x7b020 passes the tier increase to the critical damage status lookup.
        int tierBoost = StatusMagnitude(attacker, "BUF_EFF_CRITICAL_STAGE_PLUS");
        int criticalPower = StatusMagnitude(attacker, "BUF_EFF_CRITICAL_STAGE", tierBoost);
        if (criticalPower != 0)
        {
            modifiers.Add(new("Critical Power", $"+{criticalPower}% damage on critical hits"));
        }
        float criticalPercent = damagePercent + 25 + criticalPower;
        float criticalLow = RollBase(lowWeapon, criticalPercent);
        float criticalHigh = RollBase(highWeapon, criticalPercent);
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
                 !unresolvedDamage && excludedStatuses.Length == 0)
        {
            expected = (MeanLandedDamage(damagePercent) * (1 - criticalProbability) +
                MeanLandedDamage(criticalPercent) * criticalProbability) * count * probability;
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
            int capped = Math.Clamp((int)((float)value * received * Percent), 1, OrdinaryDamageCap);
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
                if (received == 100 && first >= 1 && last <= OrdinaryDamageCap && cooldownPercent == 100 && coreCrusher == 0)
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
            void Exclude()
            {
                excluded.Add(name);
                unresolvedDamage |= MayAffectDamage(effect);
            }

            if (!SupportsEffect(effect))
            {
                if (fromArt && effect is not { Group: 5, Type: 47 })
                {
                    Exclude();
                }
                return;
            }
            if (art.Skell && effect.Type is not (19 or 62 or 78))
            {
                if (fromArt)
                {
                    Exclude();
                }
                return;
            }
            // The resource loader stores TypeFamily at +0x32e (0xfea98).
            // The predicate at 0x76498 compares it with the condition minus two.
            if (effect.Condition is >= 3 and <= 9 && (enemy?.Family is null or 0))
            {
                Exclude();
                return;
            }
            bool matches = effect.Condition switch
            {
                1 => true,
                >= 3 and <= 9 => enemy?.Family == effect.Condition - 2,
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
                // 0x7699c checks the opening flag at +0x21. Type 19 adds
                // percentage points before the damage roll (0x7e13c).
                76 => art.Skell && opening,
                87 => activeAura is not null,
                88 => groundMelee && scenario.Position == AttackPosition.Rear && art.ArtNumber != 0,
                // The condition reads the zero-ShotNum flag, even on ranged Arts (0x255c14, 0x76adc).
                93 => art.Shots == 0,
                99 => playerHpPercent <= 50,
                107 => groundOverdrive,
                _ => false,
            };
            if (!matches)
            {
                return;
            }
            switch (effect.Type)
            {
                case 19:
                case 24 when groundMelee && art.ArtNumber != 0:
                case 26 when groundMelee:
                case 31 when attribute == Attribute.Electric:
                    damagePercent += effect.Amount;
                    modifiers.Add(new(name, $"+{effect.Amount}% damage"));
                    break;
                case 20:
                case 21:
                    int hp = effect.Type == 20 ? missingHpPercent : 100 - missingHpPercent;
                    float bonus = hp * effect.Amount * Percent;
                    if (bonus != 0)
                    {
                        damagePercent = MathF.FusedMultiplyAdd(hp * effect.Amount, Percent, damagePercent);
                        string basis = effect.Type == 20 ? "missing" : "remaining";
                        modifiers.Add(new(name, $"+{bonus:0.##}% damage from {basis} HP"));
                    }
                    break;
                case 22:
                    // 0x54db0 skips these status IDs even though they have debuff kind.
                    int debuffs = defender.Count(s => s.Definition.Kind == 1 &&
                        s.Definition.Id is not (5 or 7 or 8 or 11 or 31 or 270 or 278));
                    if (debuffs > 0)
                    {
                        damagePercent += debuffs * effect.Amount;
                        modifiers.Add(new(name, $"+{debuffs * effect.Amount}% damage from target debuffs"));
                    }
                    break;
                // 0x7ea4c modifies only the separate appendage result.
                case 28 when targetsPart:
                    modifiers.Add(new(name, $"+{effect.Amount}% appendage damage only"));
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
                // Crisis Catalyst falls through to the ordinary critical bonus at 25% HP (0x7dfbc).
                case 62 or 75:
                    int points = effect.Amount * (effect.Type == 75 && playerHpPercent <= 25 ? 2 : 1);
                    criticalBonus += points;
                    modifiers.Add(new(name, $"+{points} critical rating"));
                    break;
                // Red Zone adds to both accuracy and critical rating (0x7e058).
                case 103:
                    redZone += effect.Amount;
                    modifiers.Add(new(name, $"+{effect.Amount} accuracy and critical rating"));
                    break;
                case 78:
                    ignoreResistance = true;
                    modifiers.Add(new(name, "Attribute resistance set to 0"));
                    break;
            }
        }
    }

    // Keep exclusions visible even when they cannot change the outgoing
    // damage roll. Unknown group/type pairs remain blocking by default.
    internal static bool MayAffectDamage(EffectDefinition effect) => (effect.Group, effect.Type) switch
    {
        (4, 43 or 55 or 64 or 65 or 66 or 67 or 70 or 71 or 72 or 76) => false, // Part HP, detection, rewards, fuel
        (5, 36 or 47 or 55 or 77) => false, // Appendage repair and resources
        (7, 2 or 41 or 42 or 47 or 61 or 68 or 83 or 89 or 92 or 93 or 107 or 141) => false, // Incoming attacks
        (8, 102) => false, // Barrier absorption
        (10 or 11 or 16 or 17 or 19 or 20, 47) => false, // TP/GP, including Crush.GP
        (10, 96) or (11 or 17, 36 or 55) or (12, 108) => false, // Party TP, appendage repair, fuel, GP protection
        _ => true,
    };

    internal static bool SupportsSkellGear(EffectDefinition effect) => IsSkellOpening(effect) ||
        effect is { Group: 5, Chance: 100 } && effect is
            { Type: 19, Condition: >= 3 and <= 9 or >= 12 and <= 15 or >= 57 and <= 62 } or
            { Type: 62, Condition: 1 or >= 3 and <= 9 } or { Type: 79, Condition: 1 };

    internal static bool SupportsEffect(EffectDefinition effect) => IsSkellOpening(effect) || effect.Chance == 100 && (
        effect.Group == 17 && effect.Type == 53 && effect.Condition == 87 ||
        effect.Group == 5 && (effect.Type == 19 && effect.Condition is 1 or >= 3 and <= 9 or 10 or 11 or 12 or 13 or 14 or 15 or
            17 or 20 or 22 or 23 or 24 or 57 or 58 or 59 or 60 or 61 or 62 or 87 or 88 ||
            effect.Type == 62 && effect.Condition is 1 or >= 3 and <= 10 or 22 or 93 ||
            effect.Type == 75 && effect.Condition == 99 ||
            effect.Type == 103 && effect.Condition == 107 ||
            effect.Type == 24 && effect.Condition == 17 || effect.Type == 26 && effect.Condition == 24 ||
            effect.Type is 20 or 21 or 22 or 28 or 69 or 78 && effect.Condition == 1 ||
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

    private string ApplyStatus(List<ActiveStatus> active, StatusChoice choice, decimal time, bool persistent = false,
        DamageEstimate? triggeringHit = null, int sourcePercent = 100)
    {
        if (!catalog.StatusById.TryGetValue(choice.Id, out var status))
        {
            return "Unknown effect.";
        }
        int tier = Math.Clamp(choice.Tier, 1, status.Durations.Length);
        // Bind and Catch use tier VI as a sentinel for an untimed tier I (0x56128).
        if (status.Id is 7 or 49 && tier == 6)
        {
            tier = 1;
            persistent = true;
        }
        decimal duration = choice.Duration ?? status.Durations[tier - 1] / FramesPerSecond;
        decimal expiration = persistent ? decimal.MaxValue : time + Math.Clamp(duration, 0.01m, 3600m);
        bool upgradeRoll = false;
        int index = active.FindIndex(s => s.Side == choice.Side && (s.Definition.Id == status.Id ||
            status.Group != 0 && s.Definition.Group == status.Group));
        PeriodicDamage? priorDamage = null;
        if (index >= 0)
        {
            var previous = active[index];
            // Native replacement checks priority for different members of a group
            // and tier for repeated applications of the same status (0x55610).
            if (previous.Definition.Id != status.Id)
            {
                if (status.Priority != -1 && previous.Definition.Priority >= status.Priority)
                {
                    return $"{previous.Definition.Name} has equal or higher priority · {choice.Side}";
                }
            }
            else
            {
                if (previous.Tier > tier)
                {
                    return $"Higher tier remains active · {choice.Side}";
                }
                upgradeRoll = previous.Tier == tier && tier < 6;
                priorDamage = previous.PeriodicDamage;
                expiration = Math.Max(expiration, previous.Until);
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
                int Scale(int value) => (int)((float)value * sourcePercent * Percent);
                periodicDamage = new PeriodicDamage(attribute, priorDamage?.SourceMinimum ?? Scale(sourceMinimum),
                    priorDamage?.SourceMaximum ?? Scale(sourceMaximum), magnitude, interval, time + interval);
            }
        }
        // 0x57cc4 restores a percentage of maximum HP. REGEN2 has a separate sprint check.
        Regeneration? regeneration = null;
        if (choice.Side == CombatSide.Player &&
            status.Effects.FirstOrDefault(e => e is { Code: "BUF_EFF_REGEN", Interval: > 0 }) is { } regen)
        {
            decimal interval = regen.Interval / FramesPerSecond;
            regeneration = new(regen.Magnitudes[tier - 1], interval, time + interval);
        }
        active.Add(new ActiveStatus(status, tier, choice.Side, expiration)
        {
            PeriodicDamage = periodicDamage,
            Regeneration = regeneration,
        });
        string chance = upgradeRoll ? " · 15% tier increase roll excluded" : "";
        return $"Tier {tier} · {choice.Side}{chance}";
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

    private static int StatusMagnitude(IEnumerable<ActiveStatus> statuses, string code, int tierBoost = 0) => statuses
        .Sum(status => status.Definition.Effects.Where(effect => effect.Code == code).Sum(effect => effect.Magnitudes[Math.Min(6, status.Tier + tierBoost) - 1]));

    internal static bool ModelsStatus(StatusDefinition status, string code) => Modifier(code).Sign != 0 ||
        status.Id is 3 or 6 or 7 or 254 || code is "BUF_EFF_FIGHT_ATK_UP" or "DEBUF_EFF_FIGHT_ATK_DOWN" or
        "BUF_EFF_ALL_STATUS_UP" or "BUF_EFF_DEX_EVA_UP" or "DEBUF_EFF_BLACK_SIGHT" or "BUF_EFF_CRITICAL_UP" or
        "DEBUF_EFF_DAMAGE_UP" or "BUF_EFF_DAMAGE_DOWN" or "BUF_EFF_DAMAGE_DOWN4" or
        "BUF_EFF_ENEMY_DEFENSE" or "BUF_EFF_ENEMY_BERSERK_DF" or
        "BUF_EFF_CRITICAL_STAGE" or "BUF_EFF_CRITICAL_STAGE_PLUS" or
        "BUF_EFF_CRITICAL_UP2" or "BUF_EFF_CRITICAL_UP4" or "DEBUF_EFF_CRITICAL_DOWN" or "BUF_EFF_POWER_UP" or
        "DEBUF_EFF_POWER_DOWN" or "DEBUF_EFF_VOID_SPEAR_POWER_DOWN" or "DEBUF_EFF_SLOW" or "BUF_EFF_DB_RECAST_UP" or "BUF_EFF_VISION" or
        "BUF_EFF_VISION_ENEMY" or "BUF_EFF_ALL_RESIST_UP" or "BUF_EFF_ALL_RESIST_UP3" or "DEBUF_EFF_ALL_RESIST_DOWN" or
        "DEBUF_EFF_VOID_CORE_RATE" or "BUF_EFF_BULLET_CHARGE" or "BUF_EFF_HPMIN_DMG_UP" or
        "BUF_EFF_REGEN" or "BUF_EFF_BACK_ATTACK" or "BUF_EFF_BEAM_DAMAGE_UP" or "BUF_EFF_THUNDER_DAMAGE_UP" or "BUF_EFF_DARK_DAMAGE_UP" or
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
        private bool openingAvailable = build.Scenario.OpeningAttack && owner.HasOpeningDamage(build);
        private int count;
        private decimal aux = Math.Clamp(build.Scenario.AuxEnergy, 0, 240);
        private readonly StatSheet sheet = owner.stats.Calculate(build, build.Scenario.Skell);
        private int resource;
        private int currentHp;
        private int hpPercent = build.Scenario.PlayerHpPercent;
        private readonly EffectDefinition[] timelineEffects = owner.TimelineEffects(build).ToArray();
        private int fuel;
        private GearSlot weapon = GearSlot.Ranged;
        private ArtCategory previousCategory;
        private int previousCombo;
        private decimal previousComboUntil;
        private bool InOverdrive => time < overdriveUntil;

        public IReadOnlyList<CombatEvent> Run()
        {
            resource = Math.Clamp(scenario.StartingResource, 0, Math.Max(0, sheet[Stat.Resource]));
            currentHp = (int)Math.Ceiling(sheet[Stat.Hp] * Math.Clamp(hpPercent, 0, 100) / 100m);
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
                        ApplyAndReport(new StatusChoice(entry.Status, entry.Tier, entry.Side, entry.Duration));
                        break;
                    case TimelineAction.ClearStatus:
                        int removed = active.RemoveAll(status => status.Side == entry.Side && status.Definition.Id == entry.Status);
                        Add(owner.StatusLabel(entry.Status), removed == 0 ? "Already inactive." :
                            $"Removed from {entry.Side.ToString().ToLowerInvariant()}.");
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
            // Untimed starting effects tick during the rotation but cannot define its end.
            while (NextPeriodicTick(finiteOnly: true) is decimal nextTick)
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
            if (remaining > 0)
            {
                if (!quick)
                {
                    Add(art.Name, $"Primary cooldown has {remaining:0.##} s remaining.", invalid: true);
                    return;
                }
                // 0x2500e4 rounds up after dividing by the Battle.bin rate.
                cost = decimal.Ceiling(remaining / (scenario.Skell ? 0.5m : 1m));
            }
            else if (!scenario.Skell && recharge is not null)
            {
                if (recharge.Secondary > 0 && quick)
                {
                    cost = decimal.Ceiling(recharge.Secondary);
                    stage = CooldownStage.Secondary;
                }
                else if (recharge.Secondary == 0)
                {
                    stage = CooldownStage.Secondary;
                    if (InOverdrive && (recharge.Tertiary == 0 || quick))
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
            var (fuelCost, primaryFrames, secondaryFrames) = ArtCosts(attack, gear, rank);
            if (resource < art.Tp || fuel < fuelCost)
            {
                Add(art.Name, scenario.Skell ? "Insufficient GP or fuel." : "Insufficient TP.", invalid: true);
                return;
            }
            resource -= art.Tp;
            int priorHp = currentHp;
            ApplyCastBonuses(art);
            fuel -= fuelCost;
            aux -= cost;
            cooldowns[key] = new Recharge(time, primaryFrames, secondaryFrames);
            weapon = attack.Slot;
            var prior = previousCategory;
            bool interrupted = prior is ArtCategory.Melee or ArtCategory.Ranged &&
                art.Category is ArtCategory.Melee or ArtCategory.Ranged && prior != art.Category;

            // A rejected color transition does not overwrite the previous color (0x8a3a8).
            if (!interrupted) previousCategory = art.Category;

            // Model the first successful damaging cast as the opener. Carry
            // the flag with each impact, even when other Arts land sooner.
            bool opening = openingAvailable && DealsDirectDamage(art, rank);
            if (opening) openingAvailable = false;
            int[] frames = art.HitFrames.Length == 0 ? [0] : art.HitFrames;
            int hits = frames.Length == 1 ? owner.HitCount(build, attack) : 1;
            for (int i = 0; i < frames.Length; i++)
            {
                impacts.Enqueue(new Impact(attack, stage, hits, interrupted, prior,
                    i == frames.Length - 1, entry.AssumeDebuffLands, previousCombo, previousComboUntil, opening),
                    (time + frames[i] / FramesPerSecond, impactOrder++));
            }
            previousCombo = art.Combo;
            previousComboUntil = time + Math.Max(frames.Max(), art.CancelFrame) / FramesPerSecond + 5;
            string recovery = currentHp == priorHp ? "" : $" · HP remaining {hpPercent}%";
            Add(art.Name, $"{stage} cooldown{(cost > 0 ? " · Quick Cooldown" : "")}{recovery}.");
        }

        // Group 17 runs once after the cost, before the first impact (0x24f018).
        private void ApplyCastBonuses(ArtDefinition art)
        {
            bool auraArt = owner.GetStatus(art.BuffId)?.Kind == 3;
            bool lowHp = hpPercent <= 50;
            foreach (var effect in timelineEffects.Where(e => e.Group == 17))
            {
                bool applies = effect.Condition switch
                {
                    68 => art.Action is 1 or 2 or 13,
                    69 => art.Action is 3 or 4 or 14,
                    71 => true,
                    89 => auraArt && lowHp,
                    108 => InOverdrive,
                    115 => auraArt,
                    _ => false,
                };
                if (!applies) continue;
                switch (effect.Type)
                {
                    case 34: RecoverHp(effect.Amount); break;
                    case 35: RecoverHp(0, effect.Amount); break;
                    case 47 or 48:
                        bool doubled = effect.Type == 48 && active.Any(s => s.Side == CombatSide.Player && s.Definition.Kind == 3);
                        resource = Math.Min(sheet[Stat.Resource], resource + effect.Amount * (doubled ? 2 : 1));
                        break;
                }
            }
        }

        private (int Fuel, int Primary, int Secondary) ArtCosts(ArtAttack attack, GearDefinition gear, ArtRank rank)
        {
            var art = attack.Art;
            bool zeroFuel = InOverdrive && skellFrame?.HasOverdriveEffect(SkellOverdriveEffectKind.ZeroFuel) == true;
            int fuelCost = scenario.Skell && !zeroFuel ? art.Fuel : 0;
            int primaryFrames = art.Skell ? gear.Recast : rank.Cooldown;
            int secondaryFrames = primaryFrames * 3 / 4;
            if (art.Skell)
            {
                // The mounted weapon modifies its own recast and fuel in integer units.
                foreach (var effect in owner.stats.MountedBonuses(gear, build.Gear[attack.Slot]))
                {
                    if (effect.Type == 18)
                    {
                        primaryFrames = (int)(primaryFrames * (100 - effect.Amount) * Percent);
                    }
                    else if (effect.Type == 76)
                    {
                        fuelCost -= (int)(fuelCost * effect.Amount * Percent);
                    }
                }
            }
            foreach (var effect in timelineEffects)
            {
                if (effect is { Group: 4, Type: 45, Condition: 1 })
                {
                    secondaryFrames = (int)(secondaryFrames * (100 - effect.Amount) * Percent);
                }
            }
            return (fuelCost, primaryFrames, secondaryFrames);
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
                decimal healing = active.Where(s => s.Regeneration?.NextTick <= s.Until)
                    .Min(s => s.Regeneration?.NextTick) ?? decimal.MaxValue;
                decimal next = Math.Min(expiration, Math.Min(tick, healing));
                if (skellFrame is not null && InOverdrive) next = Math.Min(next, overdriveUntil);
                if (next > when)
                {
                    break;
                }
                AdvanceRecharge(next);
                for (int index = 0; index < active.Count; index++)
                {
                    var status = active[index];
                    if (status.Regeneration is { } regen && regen.NextTick == next)
                    {
                        int before = currentHp;
                        RecoverHp(regen.Percent);
                        if (currentHp > before)
                            Add(status.Definition.Name, $"Recovered {currentHp - before:N0} HP · HP remaining {hpPercent}%");
                        active[index] = status with { Regeneration = regen with { NextTick = next + regen.Interval } };
                    }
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

        private decimal? NextPeriodicTick(bool finiteOnly = false) => active.Where(status =>
            (!finiteOnly || status.Until != decimal.MaxValue) && status.PeriodicDamage?.NextTick <= status.Until)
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
                float snapshot = (float)triggeringDamage * periodic.Magnitude * Percent;
                int boosted = (int)MathF.FusedMultiplyAdd(snapshot * conduction, Percent, snapshot);
                return (int)((float)boosted * Math.Max(0, 100 - targetResistance - ResistanceChange(periodic.Attribute, defender)) * Percent);
            }
        }

        private void AdvanceRecharge(decimal when)
        {
            bool endingSkellOverdrive = skellFrame is not null && InOverdrive && when >= overdriveUntil;
            decimal boosted = InOverdrive ? Math.Max(0, Math.Min(when, overdriveUntil) - time) : 0;
            int slow = StatusMagnitude(active.Where(status => status.Side == CombatSide.Player), "DEBUF_EFF_SLOW");
            decimal baseRate = 1 - slow / 100m;
            // The secondary speed status adds to the actor rate at stages 1 and 2 (0x253ddc).
            decimal extra = StatusMagnitude(active.Where(status => status.Side == CombatSide.Player),
                "BUF_EFF_DB_RECAST_UP") / 100m;
            decimal bonus = scenario.Skell
                ? (skellFrame?.OverdriveBonus(SkellOverdriveEffectKind.Cooldown) ?? 0) / 100m
                : owner.OverdriveRechargeBonus(count);
            foreach (var (key, recharge) in cooldowns)
            {
                if (boosted > 0)
                    recharge.AdvanceTo(time + boosted, baseRate + bonus, extra, secondary: !scenario.Skell, tertiary: !scenario.Skell);
                if (when > time + boosted)
                    recharge.AdvanceTo(when, baseRate, extra, secondary: !scenario.Skell && key.Slot == weapon, tertiary: false);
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
            var estimate = owner.EstimateAtHp(build, impact.Attack, active, impact.Stage, count,
                impact.Interrupted, impact.Hits, combo, scenario.Skell && InOverdrive, hpPercent, !scenario.Skell && InOverdrive, impact.Opening);
            string detail = art.Action == 6 ? estimate.Detail! : impact.Opening ? "Opening impact" : "Impact";
            // GearCombo_AddHeal uses the recipient's maximum HP (0x82cec).
            // Only a self-targeted support Art unambiguously heals this character.
            bool afterAura = !scenario.Skell && InOverdrive && impact.PriorColor == ArtCategory.Aura;
            bool comboHeal = afterAura && art.Category == ArtCategory.Support && art.Target == "Self" && impact.Last;
            if (comboHeal)
            {
                RecoverHp(0, (int)(sheet[Stat.Hp] * (10 * Percent)));
                detail = $"Overdrive recovery · HP remaining {hpPercent}%";
            }
            if (art.Action == 10 && impact.Last && sheet[Stat.Hp] > 0)
            {
                // Action 10 truncates the cost in HP units before subtraction (0x82fe8).
                currentHp -= (int)(currentHp * (rank.Power * Percent));
                hpPercent = currentHp * 100 / sheet[Stat.Hp];
                detail = $"HP remaining · {hpPercent}%";
            }
            var (gain, excluded) = ResolveResources(impact, rank, combo, estimate);
            if (excluded is not null)
            {
                detail += $" · {excluded}";
            }
            resource = Math.Min(sheet[Stat.Resource], resource + gain);
            if (art.Action == 16 && impact.Last && sheet[Stat.Hp] > 0)
            {
                // Essence Exchange uses the two current values, without rank scaling (0x7c064).
                (currentHp, resource) = (Math.Min(resource, sheet[Stat.Hp]), Math.Min(currentHp, sheet[Stat.Resource]));
                hpPercent = currentHp * 100 / sheet[Stat.Hp];
                detail = $"HP remaining · {hpPercent}%";
            }
            // Action 6 and 10 also set the resolution flag checked at 0x7bbec.
            if (art.ArtNumber != 0 && (art.Action is 6 or 10 || estimate.Hits > 0 && art.Action is not (17 or 18)) &&
                estimate.HitChance != 0 &&
                active.RemoveAll(s => s.Side == CombatSide.Player && s.Definition.Id == 45) > 0)
            {
                detail += " · Supercharge consumed";
            }
            if (estimate.Hits > 0)
            {
                Add(art.Name, $"{detail} · {impact.Stage.ToString().ToLowerInvariant()}", estimate);
            }
            else if (gain != 0 || comboHeal || art.Action is 6 or 10 or 16)
            {
                Add(art.Name, detail);
            }
            if (impact.Last && InOverdrive && !scenario.Skell && art.Category is ArtCategory.Support or ArtCategory.Aura)
            {
                int condition = art.Category == ArtCategory.Aura ? 114 : 113;
                int extra = timelineEffects.Where(e => e.Group == 5 && e.Type == 49 && e.Condition == condition).Sum(e => e.Amount);
                count = Math.Min(owner.OverdriveMax, count + extra);
                overdriveUntil += count * (art.Category == ArtCategory.Aura ? 0.1m : 0.05m);
            }
            // Only LastBuff suppresses earlier status applications (0x79cbc).
            if (!impact.Last && art.LastBuffOnly) return;
            if (art.BuffId != 0 && owner.GetStatus(art.BuffId) is { } status && rank.BuffTier > 0)
            {
                CombatSide side = status.Kind == 1 ? CombatSide.Target : CombatSide.Player;
                if (side == CombatSide.Player || impact.AssumeDebuff && estimate.HitChance != 0)
                {
                    var bonus = art.CooldownBonuses.FirstOrDefault(b => b.Stage == (int)impact.Stage && b.Type == status.Kind);
                    int stageUpgrade = bonus is null ? 0 : (int)impact.Stage - 1;
                    int tier = Math.Clamp(rank.BuffTier + stageUpgrade, 1, 6);
                    // Life is converted to seconds at 0x5830c. Status bonuses add seconds
                    // directly at 0x561d8, even when the tier is already capped.
                    decimal duration = status.Durations[tier - 1] / FramesPerSecond;
                    // GearCombo_DebuffExtend scales the tier's base life before flat seconds (0x7cb8c).
                    if (afterAura && art.Category == ArtCategory.Debuff && status.Kind == 1)
                        duration *= 1.25m;
                    if (duration > 0 && bonus is not null)
                    {
                        duration += bonus.Percent;
                    }
                    // The status ID is parameter 1. Parameter 2 adds seconds (0x7f344, 0x7edf8).
                    int sourcePercent = 100;
                    foreach (var effect in timelineEffects.Where(e => e.Group == 5))
                    {
                        if (effect.Type == 79 && effect.Amount == status.Id && (effect.Condition != 55 || estimate.HitChance != 0) ||
                            effect.Type == 81 && status.Kind == 2)
                        {
                            duration += effect.Extra;
                        }
                        // Flame Trigger modifies the source before the tier multiplier (0x7f498).
                        if (effect.Type == 110 && status.Id == 28) sourcePercent += effect.Amount;
                    }
                    ApplyAndReport(new StatusChoice(status.Id, tier, side, duration), estimate, sourcePercent);
                }
                else if (impact.Last)
                {
                    Add(status.Name, "Infliction unknown. Enable assumed infliction on the Art to include it.");
                }
            }
        }

        private (int Gain, string? Excluded) ResolveResources(Impact impact, ArtRank rank, int combo, DamageEstimate estimate)
        {
            if (estimate.HitChance == 0)
            {
                return (0, null);
            }
            var art = impact.Attack.Art;
            int gain = 0;
            string? excluded = null;
            if (estimate.Hits > 0 && InOverdrive && !scenario.Skell && !impact.Interrupted)
            {
                for (int hit = 0; hit < impact.Hits; hit++)
                {
                    // Purple TP reads the count during resolution (0x8bcfc), before the
                    // hit event advances it at 0x75f88.
                    if (art.Category == ArtCategory.Debuff)
                    {
                        gain += 10 * count;
                    }
                    count = Math.Min(owner.OverdriveMax, count + (impact.PriorColor == ArtCategory.Support ? 2 : 1));
                }
            }
            // Mounted weapons overwrite IncDmp with DMRatio (0x24e248). Type 4
            // passes its parameter directly to the same resource handler (0x7afa8).
            int perHit = art.Skell ? owner.Catalog.GearById[build.Gear[impact.Attack.Slot].Id].Tp : art.TpGain;
            perHit += art.CooldownBonuses.FirstOrDefault(b => b.Stage == (int)impact.Stage && b.Type == 4)?.Percent ?? 0;
            if (owner.Catalog.EffectById.GetValueOrDefault(rank.EffectId) is
                { Group: 5, Type: 47, Target: 1, Chance: 100 } effect)
            {
                bool? triggered = effect.Condition switch
                {
                    1 => true,
                    10 => combo == 81,
                    11 => combo == 82,
                    12 => scenario.Position == AttackPosition.Front,
                    13 => scenario.Position == AttackPosition.Side,
                    18 => active.Any(s => s.Side == CombatSide.Target && s.Definition.Id == 7),
                    56 when estimate.CriticalChance is 0 or 1 => estimate.CriticalChance == 1,
                    87 => active.Any(s => s.Side == CombatSide.Player && s.Definition.Kind == 3),
                    _ => null,
                };
                if (triggered == true)
                {
                    perHit += effect.Amount;
                }
                else if (triggered is null)
                {
                    excluded = $"Conditional gain of {effect.Amount} {(scenario.Skell ? "GP" : "TP")} per hit excluded";
                }
            }
            gain += perHit * impact.Hits;
            return (gain, excluded);
        }

        private void ApplyAndReport(StatusChoice choice, DamageEstimate? hit = null, int sourcePercent = 100)
        {
            string detail = owner.ApplyStatus(active, choice, time, triggeringHit: hit, sourcePercent: sourcePercent);
            Add(owner.StatusLabel(choice.Id), detail);
        }

        private void Add(string label, string detail, DamageEstimate? damage = null, bool invalid = false) =>
            events.Add(new CombatEvent(time, label, detail, resource, fuel, aux, count, damage, invalid));

        private sealed class Recharge(decimal start, int primaryFrames, int secondaryFrames)
        {
            private decimal elapsedFrames;
            private decimal primaryLeft = primaryFrames;
            private decimal secondaryLeft = secondaryFrames;
            private decimal tertiaryLeft = secondaryFrames;

            public decimal Primary => primaryLeft / FramesPerSecond;
            public decimal Secondary => secondaryLeft / FramesPerSecond;
            public decimal Tertiary => tertiaryLeft / FramesPerSecond;

            public void AdvanceTo(decimal when, decimal rate, decimal extra, bool secondary, bool tertiary)
            {
                // Count from the cast so unrelated timeline events cannot lose fractions of a frame.
                decimal end = decimal.Floor((when - start) * FramesPerSecond + 0.000000001m);
                decimal frames = end - elapsedFrames;
                elapsedFrames = end;
                if (frames <= 0) return;
                if (!tertiary) tertiaryLeft = secondaryFrames; // Overdrive ended (0x253f1c, 0x253f28).
                Spend(ref primaryLeft, rate);
                if (secondary) Spend(ref secondaryLeft, rate + extra);
                if (tertiary) Spend(ref tertiaryLeft, rate + extra);

                // 0x254014 clears the counter at zero and increments the stage once per update.
                void Spend(ref decimal remaining, decimal speed)
                {
                    if (remaining <= 0 || frames <= 0) return;
                    if (speed <= 0)
                    {
                        frames = 0;
                        return;
                    }
                    decimal used = Math.Min(frames, decimal.Ceiling(remaining / speed));
                    remaining = Math.Max(0, remaining - used * speed);
                    frames -= used;
                }
            }
        }

        private sealed record Impact(ArtAttack Attack, CooldownStage Stage, int Hits, bool Interrupted,
            ArtCategory PriorColor, bool Last, bool AssumeDebuff, int PreviousCombo, decimal PreviousComboUntil, bool Opening);

        private void RecoverHp(int percent, int flat = 0)
        {
            int maximum = sheet[Stat.Hp];
            if (maximum <= 0) return;
            currentHp = Math.Min(maximum, currentHp + flat + (int)((float)maximum * percent * Percent));
            hpPercent = currentHp * 100 / maximum;
        }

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
                // The group 10 handler runs on activation and reactivation (0x897a4).
                foreach (var effect in timelineEffects.Where(e => e.Group == 10))
                {
                    switch (effect.Type)
                    {
                        case 34: RecoverHp(effect.Amount); break;
                        case 47 or 96: resource = Math.Min(sheet[Stat.Resource], resource + effect.Amount); break;
                        case 49: count = Math.Min(owner.OverdriveMax, count + effect.Amount); break;
                        case 50: overdriveUntil += effect.Amount; break;
                    }
                }
                Add("Overdrive", $"Active until {overdriveUntil:0.##} s. Activation shockwave is excluded.");
                return;
            }
            if (skellFrame is null || InOverdrive || fuel <= 0 || resource < skellFrame.OverdriveCost)
            {
                Add("Overdrive", InOverdrive ? "Skell Overdrive is already active." :
                    $"Requires a fueled Skell and {skellFrame?.OverdriveCost ?? 0:N0} GP.", invalid: true);
                return;
            }

            foreach (var effect in timelineEffects.Where(e => e.Group == 11))
            {
                if (effect.Type == 34) RecoverHp(effect.Amount);
                if (effect.Type == 55) fuel = Math.Min(sheet[Stat.Fuel], fuel + effect.Amount);
            }

            // 0x8fee8 adds equipment and battle bonuses to each phase's roll out of 100.
            // Only guaranteed phases drive the deterministic timeline.
            int sustain = timelineEffects.Where(e => e.Type == 111).Sum(e => e.Amount);
            overdriveUntil = time;
            var extensions = new List<string>();
            foreach (var phase in owner.Catalog.SkellOverdrivePhases)
            {
                int chance = Math.Min(100, phase.Chance + sustain);
                if (phase.Seconds <= 0 || chance <= 0) break;
                if (chance == 100 && extensions.Count == 0) overdriveUntil += phase.Seconds;
                else extensions.Add($"{chance}% for +{phase.Seconds} s");
            }
            string extra = extensions.Count == 0 ? "" :
                $" Conditional rolls excluded, in order until one fails · {string.Join(", ", extensions)}.";
            Add("Overdrive", $"Active until {overdriveUntil:0.##} s.{extra}");
        }
    }

    private IEnumerable<EffectDefinition> TimelineEffects(BuildDocument build)
    {
        var gearBonuses = new List<EffectDefinition>();
        foreach (var selected in build.Gear.Values)
        {
            var gear = catalog.GearById[selected.Id];
            if (gear.IsGround == build.Scenario.Skell) continue;
            foreach (var augment in stats.GearEffects(gear, selected))
            {
                if (catalog.EffectById.GetValueOrDefault(augment.EffectId) is { } effect && AppliesInTimeline(effect))
                {
                    // Duration bonuses stack by status ID and sum the second parameter.
                    if (effect.Type == 79) yield return effect;
                    else gearBonuses.Add(effect);
                }
            }
        }
        if (build.Scenario.Skell)
        {
            foreach (var id in build.FrameAugments)
            {
                if (id is not null && catalog.AugmentById.TryGetValue(id, out var augment) &&
                    catalog.EffectById.GetValueOrDefault(augment.EffectId) is { } effect && AppliesInTimeline(effect))
                {
                    // Sustain bonuses are separate entries in the native effect list.
                    if (effect.Type == 111) yield return effect;
                    else gearBonuses.Add(effect);
                }
            }
        }
        foreach (var effect in StatCalculator.MergeGearBonuses(gearBonuses))
        {
            yield return effect;
        }
        if (build.Scenario.Skell) yield break;
        foreach (var skill in build.Skills.Take(catalog.ClassById[build.ClassId].SkillSlots))
        {
            int id = catalog.SkillById[skill.Id].Effects[skill.Rank - 1];
            if (catalog.EffectById.GetValueOrDefault(id) is { } effect && AppliesInTimeline(effect))
            {
                yield return effect;
            }
        }

        static bool AppliesInTimeline(EffectDefinition effect) =>
            effect is { Group: 4, Type: 45 or 111 } or { Group: 10 or 11 } or
                { Group: 5, Type: 49 or 79 or 81 or 110 } or { Group: 17, Type: 34 or 35 or 47 or 48 } &&
            StatCalculator.Coverage(effect) != EffectCoverage.Unmodeled;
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
