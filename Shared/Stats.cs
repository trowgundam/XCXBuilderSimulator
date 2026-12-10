namespace XCXBuilderSimulator.Shared;

public enum Stat
{
    Hp, MeleeAttack, RangedAttack, MeleeAccuracy, RangedAccuracy, Evasion, Potential,
    Defense, Resource, Fuel, Physical, Beam, Ether, Thermal, Electric, Gravity,
}

public sealed record StatValue(Stat Stat, int Base, int Equipment, int Flat, int Percent, int Total);
public sealed record StatSheet(IReadOnlyDictionary<Stat, StatValue> Values, IReadOnlyList<string> Unmodeled)
{
    public int this[Stat stat] => Values[stat].Total;
}

public sealed record WeaponStats(int Power, int Stability, int Accuracy)
{
    public int Magazine { get; init; }
}

public enum EffectCoverage { Unmodeled, StatSheet, EquippedWeapon, GroundCombat }

public sealed class StatCalculator(Catalog catalog)
{
    private static readonly Stat[] EffectStats =
    [
        Stat.Hp, Stat.Resource, Stat.MeleeAccuracy, Stat.RangedAccuracy, Stat.Evasion, Stat.MeleeAttack,
        Stat.RangedAttack, Stat.Potential, Stat.Defense, Stat.Physical, Stat.Beam, Stat.Ether, Stat.Thermal,
        Stat.Electric, Stat.Gravity,
    ];

    private readonly BuildPlanner planner = new(catalog);

    public static EffectCoverage Coverage(EffectDefinition effect)
    {
        if (CombatCalculator.SupportsEffect(effect))
        {
            return EffectCoverage.GroundCombat;
        }
        if (effect.Group != 4 || effect.Condition != 1)
        {
            return EffectCoverage.Unmodeled;
        }
        if (effect.Type is >= 6 and <= 10)
        {
            return EffectCoverage.EquippedWeapon;
        }
        if (effect.Target != 1 || effect.Chance != 100 || effect.DrawnWeaponOnly)
        {
            return EffectCoverage.Unmodeled;
        }
        return (effect.Type is 1 or 2 or 3 or 4 && effect.Amount >= 0 && effect.Amount < EffectStats.Length) ||
               (effect.Type == 4 && effect.Amount == 43)
            ? EffectCoverage.StatSheet : EffectCoverage.Unmodeled;
    }

    public StatSheet Calculate(BuildDocument build, bool skell)
    {
        var basis = new int[Enum.GetValues<Stat>().Length];
        var equipment = new int[basis.Length];
        var flat = new int[basis.Length];
        var percent = new int[basis.Length];
        var bonuses = new Dictionary<(bool Skill, int Type, int Stat), (int Amount, int Cap)>();
        var unmodeled = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        basis[(int)Stat.Resource] = 3000;

        if (skell)
        {
            if (build.FrameId is int frameId && catalog.FrameById.TryGetValue(frameId, out var frame))
            {
                frame.Stats.CopyTo(basis, 0);
                basis[(int)Stat.Fuel] = frame.Fuel;
                basis[(int)Stat.Resource] = frame.MaxGp;
            }
        }
        else
        {
            var activeClass = catalog.ClassById[build.ClassId];
            for (int i = 0; i < activeClass.Growth.Length; i++)
            {
                int atLevel = catalog.LevelOne[i] +
                    ((catalog.LevelNinetyNine[i] - catalog.LevelOne[i]) * (build.Level - 1) / 98);
                basis[i] = (int)(atLevel * (1f + (activeClass.Growth[i] - 100) / 100f));
            }
        }

        foreach ((GearSlot slot, EquippedGear selected) in build.Gear)
        {
            var gear = catalog.GearById[selected.Id];
            if (gear.IsGround != skell)
            {
                if (!skell)
                {
                    equipment[(int)Stat.Hp] += gear.StatHp;
                }
                equipment[(int)Stat.Defense] += gear.Defense;
                if (gear.Resistances is not null)
                {
                    for (int i = 0; i < gear.Resistances.Length; i++)
                    {
                        equipment[(int)Stat.Physical + i] += gear.Resistances[i];
                    }
                }
            }

            foreach (var augment in GearEffects(gear, selected))
            {
                Apply(augment.EffectId, augment.Name, gear.IsGround);
            }
        }

        foreach (var skill in build.Skills.Take(catalog.ClassById[build.ClassId].SkillSlots))
        {
            var definition = catalog.SkillById[skill.Id];
            Apply(definition.Effects[skill.Rank - 1], definition.Name, ground: true, skill: true);
        }

        if (skell)
        {
            foreach (string? id in build.FrameAugments)
            {
                if (id is not null && catalog.AugmentById.TryGetValue(id, out var augment))
                {
                    Apply(augment.EffectId, augment.Name, ground: false);
                }
            }
        }

        foreach (var (key, value) in bonuses)
        {
            if (key.Type is 1 or 3)
            {
                flat[(int)EffectStats[key.Stat]] += value.Amount;
            }
            else if (key.Stat == 43)
            {
                for (int i = (int)Stat.MeleeAttack; i <= (int)Stat.Potential; i++)
                {
                    percent[i] += value.Amount;
                }
            }
            else
            {
                percent[(int)EffectStats[key.Stat]] += value.Amount;
            }
        }

        var values = Enum.GetValues<Stat>().ToDictionary(stat => stat, stat =>
        {
            int i = (int)stat;
            int total = basis[i] + equipment[i] + flat[i];
            if (percent[i] > 0)
            {
                total += (int)((float)total * percent[i] * 0.01f);
            }
            return new StatValue(stat, basis[i], equipment[i], flat[i], percent[i], total);
        });
        return new StatSheet(values, unmodeled.ToArray());

        void Apply(int id, string name, bool ground, bool skill = false)
        {
            if (!catalog.EffectById.TryGetValue(id, out var effect))
            {
                return;
            }
            bool pilotBonus = ground && effect.Group == 4 && effect.Type is 3 or 4;
            if ((ground == skell && !pilotBonus) || (!skell && pilotBonus))
            {
                return;
            }
            var coverage = Coverage(effect);
            if (coverage == EffectCoverage.EquippedWeapon || !skell && coverage == EffectCoverage.GroundCombat)
            {
                return;
            }
            if (coverage != EffectCoverage.StatSheet)
            {
                unmodeled.Add(name);
                return;
            }
            var key = (skill, effect.Type, effect.Amount);
            if (!bonuses.TryGetValue(key, out var existing))
            {
                bonuses[key] = (effect.Extra, effect.Cap);
            }
            else if (existing.Cap > 0)
            {
                bonuses[key] = (Math.Min(existing.Amount + effect.Extra, existing.Cap), existing.Cap);
            }
        }
    }

    public IReadOnlyList<AugmentDefinition> GearEffects(GearDefinition gear, EquippedGear selected)
    {
        var result = new List<AugmentDefinition>();
        foreach (int id in selected.Traits ?? gear.Traits)
        {
            if (id != 0 && catalog.AugmentById.TryGetValue(BuildPlanner.TraitKey(gear, id), out var trait))
            {
                result.Add(trait);
            }
        }
        foreach (string? id in selected.Augments)
        {
            if (id is not null && catalog.AugmentById.TryGetValue(id, out var augment))
            {
                result.Add(augment);
            }
        }
        return result;
    }

    public WeaponStats Weapon(BuildDocument build, GearSlot slot)
    {
        var gear = planner.GetGear(build, slot);
        if (gear is null || !gear.IsWeapon)
        {
            return new WeaponStats(0, 0, 0);
        }

        int power = gear.Damage;
        int stability = gear.Stability;
        int magazine = gear.Magazine;
        foreach (var augment in GearEffects(gear, build.Gear[slot]))
        {
            var effect = catalog.EffectById[augment.EffectId];
            if (Coverage(effect) != EffectCoverage.EquippedWeapon)
            {
                continue;
            }
            switch (effect.Type)
            {
                case 6: power += (int)(power * (effect.Amount * 0.01f)); break;
                case 7: stability -= effect.Amount; break;
                case 8: stability += effect.Amount; break;
                case 9 or 10: magazine += effect.Amount; break;
            }
        }
        return new WeaponStats(power, Math.Max(0, stability), gear.Accuracy) { Magazine = magazine };
    }

    public int EnemyStat(EnemyDefinition enemy, int level, Stat stat)
    {
        int index = (int)stat;
        var revision = catalog.EnemyRevisions.GetValueOrDefault(enemy.Revision);
        int initial = (int)((enemy.Growth[index] * 0.001f) * catalog.EnemyLevels[Math.Clamp(level, 1, 99) - 1][index]);
        return revision is null ? initial : (int)((revision[index] * 0.001f) * initial);
    }
}
