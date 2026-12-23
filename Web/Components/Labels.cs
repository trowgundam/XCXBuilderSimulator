using XCXBuilderSimulator.Shared;

namespace XCXBuilderSimulator.Web.Components;

internal static class Labels
{
    public static string Slot(GearSlot slot) => slot switch
    {
        GearSlot.SkellHead => "Head",
        GearSlot.SkellTorso => "Torso",
        GearSlot.SkellRightArm or GearSlot.RightArm => "Right arm",
        GearSlot.SkellLeftArm or GearSlot.LeftArm => "Left arm",
        GearSlot.SkellLegs => "Legs",
        GearSlot.SidearmLeft => "Left sidearm",
        GearSlot.SidearmRight => "Right sidearm",
        GearSlot.ShoulderLeft => "Left shoulder",
        GearSlot.ShoulderRight => "Right shoulder",
        GearSlot.BackLeft => "Left back",
        GearSlot.BackRight => "Right back",
        GearSlot.ArmLeft => "Left arm mount",
        GearSlot.ArmRight => "Right arm mount",
        GearSlot.SpareLeft => "Left spare",
        GearSlot.SpareRight => "Right spare",
        _ => slot.ToString(),
    };

    public static string StatName(Stat stat, bool skell) => stat switch
    {
        Stat.Hp => "Max HP",
        Stat.Resource => skell ? "Max GP" : "Max TP",
        Stat.Fuel => "Fuel",
        Stat.MeleeAttack => "Melee attack",
        Stat.RangedAttack => "Ranged attack",
        Stat.MeleeAccuracy => "Melee accuracy",
        Stat.RangedAccuracy => "Ranged accuracy",
        _ => stat.ToString(),
    };

    public static string Category(ArtCategory category) => category == ArtCategory.None ? "Art" : category.ToString();

    public static string Effect(EffectDefinition? effect) =>
        effect?.Description ?? "Effect details unavailable";

    public static string CoverageLabel(EffectDefinition? effect) => effect is null
        ? "Effect data unavailable."
        : StatCalculator.Coverage(effect) switch
        {
            EffectCoverage.StatSheet => "Included in the relevant stat totals.",
            EffectCoverage.EquippedWeapon when effect.Group == 11 || effect.Type == 111 => "Applied to Skell Overdrive in the timeline.",
            EffectCoverage.EquippedWeapon when effect.Group == 17 => "Applied once per Art in the timeline.",
            EffectCoverage.EquippedWeapon => "Applied to the equipped weapon.",
            EffectCoverage.GroundCombat => "Applied in combat when its conditions are met.",
            _ => "Listed for planning. Excluded from the simulator's calculations.",
        };

    public static string AttributeName(XCXBuilderSimulator.Shared.Attribute attribute) => attribute switch
    {
        XCXBuilderSimulator.Shared.Attribute.Weapon => "Equipped weapon",
        XCXBuilderSimulator.Shared.Attribute.None => "None",
        _ => attribute.ToString(),
    };

    public static Picker.Inspection ArtInspection(Catalog catalog, ArtDefinition art, int rankNumber,
        GearDefinition? weapon = null)
    {
        var rank = art.Ranks[rankNumber - 1];
        var facts = new List<Picker.Fact>();
        if (!art.Skell)
        {
            facts.Add(new("Weapon type", catalog.WeaponTypes.GetValueOrDefault(art.WeaponType, "Unknown")));
            facts.Add(new("Rank", rankNumber.ToString()));
        }
        if (!string.IsNullOrWhiteSpace(art.Target))
        {
            facts.Add(new("Target", art.Target));
        }
        if (art.Attribute != XCXBuilderSimulator.Shared.Attribute.None)
        {
            facts.Add(new("Attribute", AttributeName(art.Attribute)));
        }
        if (art.Action == 10)
        {
            facts.Add(new("HP cost", $"{rank.Power}% of current HP"));
        }
        else if (art.Action == 16)
        {
            facts.Add(new("Exchange", "Current HP and TP"));
        }
        else if (art.Action == 6)
        {
            facts.Add(new("Healing power", $"{rank.Power}%"));
        }
        else if (rank.Power > 0)
        {
            facts.Add(new("Power", $"{rank.Power}%"));
            int hits = art.Skell && art.Shots > 0 && art.HitFrames.Length <= 1 && weapon is not null
                ? Math.Max(1, weapon.Magazine) : Math.Max(1, Math.Max(art.Shots, art.HitFrames.Length));
            facts.Add(new(art.Skell ? "Base hits" : "Hits", hits.ToString()));
        }
        int recast = art.Skell && weapon is not null ? weapon.Recast : rank.Cooldown;
        facts.Add(new(art.Skell ? "Base cooldown" : "Cooldown", $"{recast / CombatCalculator.FramesPerSecond:0.##} s"));
        if (art.Tp > 0)
        {
            facts.Add(new(art.Skell ? "GP cost" : "TP cost", art.Tp.ToString("N0")));
        }
        if (art.Fuel > 0)
        {
            facts.Add(new("Base fuel cost", art.Fuel.ToString("N0")));
        }
        int gain = art.Skell ? weapon?.Tp ?? 0 : art.TpGain;
        if (gain > 0)
        {
            facts.Add(new(art.Skell ? "GP per hit" : "TP gained", gain.ToString("N0")));
        }

        var effects = new List<string>(art.Description ?? []);
        if (catalog.EffectById.GetValueOrDefault(rank.EffectId)?.Description is string specific)
        {
            effects.Add(specific);
        }
        if (rank.BuffTier > 0 && catalog.StatusById.TryGetValue(art.BuffId, out var status))
        {
            int duration = status.Durations.ElementAtOrDefault(rank.BuffTier - 1);
            var durationLabel = duration > 0 ? $" for {duration / CombatCalculator.FramesPerSecond:0.##} s" : "";
            effects.Add($"{status.Name} · tier {rank.BuffTier}{durationLabel}");
        }
        return new Picker.Inspection(facts, effects.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
    }
}
