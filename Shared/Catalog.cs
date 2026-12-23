using System.Text.Json;
using System.Text.Json.Serialization;

namespace XCXBuilderSimulator.Shared;

public enum GearSlot
{
    Melee, Ranged, Head, Torso, RightArm, LeftArm, Legs,
    SkellHead, SkellTorso, SkellRightArm, SkellLeftArm, SkellLegs,
    SidearmLeft, SidearmRight, ShoulderLeft, ShoulderRight, BackLeft, BackRight,
    ArmLeft, ArmRight, SpareLeft, SpareRight,
}

public enum AugmentSlot { Unknown, GroundWeapon, GroundArmor, SkellWeapon, SkellArmor, Frame }
public enum Attribute { None, Physical, Beam, Ether, Thermal, Electric, Gravity, Special, Weapon }
public enum ArtCategory { None, Melee, Ranged, Debuff, Support = 5, Aura }
public enum CombatSide { Player, Target }
public enum AttackPosition { Front, Side, Rear }
public enum AttackElevation { Level, Above, Below }

public sealed record ClassDefinition(int Id, string Name, int SkillSlots, int Melee, int Ranged, int[] Growth);
public sealed record SkillDefinition(int Id, string Name, int[] Effects)
{
    public int ClassId { get; init; }
    public int AcquiredRank { get; init; }
}
public sealed record ArtRank(int Power, int Cooldown, int EffectId, int BuffTier);
public sealed record CooldownBonus(int Type, int Stage, int Percent);
public sealed record ArtDefinition(string Id, string Name, bool Skell, int WeaponType, ArtCategory Category, int Action,
    Attribute Attribute, int Combo, int Fuel, int BuffId, int AttackCorrection, int CancelFrame, int[] HitFrames,
    int Shots, int Tp, int TpGain, double MotionValue, ArtRank[] Ranks, string? Target = null, string[]? Description = null)
{
    public CooldownBonus[] CooldownBonuses { get; init; } = [];
    [JsonInclude] internal bool LastBuffOnly { get; init; }
    public int ArtNumber { get; init; }
    public int AttackStatDivisor { get; init; } = 1;
}
public sealed record GearDefinition(string Id, string Name, GearSlot[] Slots, int Level, int WeaponType,
    Attribute Attribute, int Damage, int Stability, int Accuracy, int Magazine, int Recast, int Tp, int AttackType,
    int StatHp, int Defense, int[]? Resistances, int Sockets, int[] Traits, int UpgradeBudget,
    int ArtId, GearSlot[] Occupies, int FrameClass, bool Ares, int ArmorClass, bool FullBody)
{
    public bool IsGround => Id[0] == 'g';
    public bool IsWeapon => Id[1] == 'w';

    public AugmentSlot AugmentSlot => (IsGround, IsWeapon) switch
    {
        (true, true) => AugmentSlot.GroundWeapon,
        (true, false) => AugmentSlot.GroundArmor,
        (false, true) => AugmentSlot.SkellWeapon,
        _ => AugmentSlot.SkellArmor,
    };

    public int MaxSockets => Math.Max(Sockets, IsWeapon || FullBody ? 3 : 1);
}
public sealed record FrameDefinition(int Id, string Name, int Level, int FrameClass, bool Ares, int Weight,
    int[] Stats, int Sockets, int Fuel, int Overdrive, int[] Armor, int[] Weapons)
{
    public int MaxGp { get; init; } = 3000;
    public int OverdriveCost { get; init; } = 3000;
    public SkellOverdriveEffect[] OverdriveEffects { get; init; } = [];

    internal bool HasOverdriveEffect(SkellOverdriveEffectKind kind) => OverdriveEffects.Any(effect => effect.Kind == kind);
    internal int OverdriveBonus(SkellOverdriveEffectKind kind) =>
        OverdriveEffects.Where(effect => effect.Kind == kind).Sum(effect => effect.Amount);
}
public enum SkellOverdriveEffectKind
{
    ZeroFuel = 3, Cooldown = 4, AccuracyAndEvasion = 5, CriticalChance = 6,
    MeleeDamage = 11, RangedDamage = 19, AppendageDamage = 23, Damage = 24,
}
public sealed record SkellOverdriveEffect(SkellOverdriveEffectKind Kind, int Amount);
public sealed record SkellOverdrivePhase(int Seconds, int Chance);
public sealed record AugmentDefinition(string Id, string Name, AugmentSlot Slot, int EffectId)
{
    [JsonInclude] internal bool CanUpgrade { get; init; }
}
public sealed record EffectDefinition(int Id, int Group, int Type, int Condition, int Target, int Chance,
    int Amount, int Extra, int Cap, string? Description = null)
{
    public bool DrawnWeaponOnly { get; init; }
}
public sealed record StatusEffect(string Code, int[] Magnitudes)
{
    public int Interval { get; init; }
}
public sealed record StatusDefinition(int Id, string Name, int Group, int Kind, int Priority,
    int[] Durations, StatusEffect[] Effects, bool Selectable);
public sealed record EnemyPart(string Id, string Name, int? HpPercent, decimal? Multiplier, bool SkellTarget);
public sealed record SoulVoiceOption(int Id, ArtCategory Category, int Cooldown, int Chance,
    int Action, int Amount, int Extra, int ChanceExtra);
public sealed record SoulVoiceDefinition(int Id, string Name, SoulVoiceOption[] Options);
public sealed record WeatherEffect(int Status, int GroundTier, int SkellTier, int EnemyTier);
public sealed record WeatherDefinition(int Id, string Name, WeatherEffect[] Effects);
public sealed record EnemyDefinition(int Id, string Name, int MinimumLevel, int MaximumLevel, bool Tyrant, int Genus,
    int Defense, int[] Resistances, int[] Growth, int Revision, EnemyPart[] Parts)
{
    [JsonInclude] internal int Family { get; init; }
}

public sealed class Catalog
{
    public required string Version { get; init; }
    public required int[] LevelOne { get; init; }
    public required int[] LevelNinetyNine { get; init; }
    public required Dictionary<int, string> WeaponTypes { get; init; }
    public required ClassDefinition[] Classes { get; init; }
    public required SkillDefinition[] Skills { get; init; }
    public required ArtDefinition[] Arts { get; init; }
    public required GearDefinition[] Equipment { get; init; }
    public required FrameDefinition[] Frames { get; init; }
    [JsonInclude] internal Dictionary<int, int[]> TraitPools { get; init; } = [];
    [JsonInclude] internal Dictionary<string, int[][]> TraitDrops { get; init; } = [];
    public required AugmentDefinition[] Augments { get; init; }
    public required EffectDefinition[] Effects { get; init; }
    public required StatusDefinition[] Statuses { get; init; }
    public required EnemyDefinition[] Enemies { get; init; }
    public required int[][] EnemyLevels { get; init; }
    public required Dictionary<int, int[]> EnemyRevisions { get; init; }
    public required int[] Overdrive { get; init; }
    public int[] OverdriveDamageByArtColor { get; init; } = [];
    public SkellOverdrivePhase[] SkellOverdrivePhases { get; init; } = [];
    public int[] DefenseRatios { get; init; } = [];
    public int BaseEvasion { get; init; }
    public required SoulVoiceDefinition[] SoulVoices { get; init; }
    public required WeatherDefinition[] Weather { get; init; }

    [JsonIgnore] public IReadOnlyDictionary<int, ClassDefinition> ClassById { get; private set; } = null!;
    [JsonIgnore] public IReadOnlyDictionary<int, SkillDefinition> SkillById { get; private set; } = null!;
    [JsonIgnore] public IReadOnlyDictionary<string, ArtDefinition> ArtById { get; private set; } = null!;
    [JsonIgnore] public IReadOnlyDictionary<string, GearDefinition> GearById { get; private set; } = null!;
    [JsonIgnore] public IReadOnlyDictionary<int, FrameDefinition> FrameById { get; private set; } = null!;
    [JsonIgnore] public IReadOnlyDictionary<string, AugmentDefinition> AugmentById { get; private set; } = null!;
    [JsonIgnore] public IReadOnlyDictionary<int, EffectDefinition> EffectById { get; private set; } = null!;
    [JsonIgnore] public IReadOnlyDictionary<int, StatusDefinition> StatusById { get; private set; } = null!;
    [JsonIgnore] public IReadOnlyDictionary<int, EnemyDefinition> EnemyById { get; private set; } = null!;

    public static async Task<Catalog> LoadAsync()
    {
        await using var stream = typeof(Catalog).Assembly.GetManifestResourceStream("XCXBuilderSimulator.Shared.catalog.json")
            ?? throw new InvalidOperationException("The game catalog is missing.");
        return await LoadAsync(stream);
    }

    public static async Task<Catalog> LoadAsync(Stream stream)
    {
        var catalog = await JsonSerializer.DeserializeAsync(stream, SimulatorJson.Default.Catalog)
            ?? throw new InvalidDataException("The game catalog is empty.");
        catalog.ClassById = catalog.Classes.ToDictionary(item => item.Id);
        catalog.SkillById = catalog.Skills.ToDictionary(item => item.Id);
        catalog.ArtById = catalog.Arts.ToDictionary(item => item.Id);
        catalog.GearById = catalog.Equipment.ToDictionary(item => item.Id);
        catalog.FrameById = catalog.Frames.ToDictionary(item => item.Id);
        catalog.AugmentById = catalog.Augments.ToDictionary(item => item.Id);
        catalog.EffectById = catalog.Effects.ToDictionary(item => item.Id);
        catalog.StatusById = catalog.Statuses.ToDictionary(item => item.Id);
        catalog.EnemyById = catalog.Enemies.ToDictionary(item => item.Id);
        return catalog;
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(Catalog))]
[JsonSerializable(typeof(BuildDocument))]
internal partial class SimulatorJson : JsonSerializerContext;
