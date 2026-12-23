using System.IO.Compression;
using System.Text.Json;

namespace XCXBuilderSimulator.Shared;

public sealed record EquippedGear(string Id, string?[] Augments, int[]? Traits = null)
{
    // Traits holds effective IDs for compatibility with existing builds and calculators.
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    internal int[]? RolledTraits { get; init; }
}
public sealed record SkillChoice(int Id, int Rank);
public sealed record ArtChoice(string Id, int Rank);
public sealed record StatusChoice(int Id, int Tier, CombatSide Side, decimal? Duration = null);

public enum TimelineAction { Art, ApplyStatus, ClearStatus, SwitchWeapon, Overdrive, CockpitTime }
public enum CooldownStage { Primary = 1, Secondary, Tertiary }

public sealed record TimelineStep(decimal Time, TimelineAction Action, string? Art = null, GearSlot? Mount = null,
    int Status = 0, int Tier = 1, CombatSide Side = CombatSide.Player, decimal? Duration = null,
    bool QuickCooldown = false, bool AssumeDebuffLands = false);

public sealed class BuildDocument
{
    public const int GroundArtSlotCount = 8;
    private const int MaximumCodeJsonBytes = 2 * 1024 * 1024;

    public int Format { get; set; } = 1;
    public string Name { get; set; } = "Cross";
    public int Level { get; set; } = 60;
    public int ClassId { get; set; } = 1;
    public int? FrameId { get; set; }
    public Dictionary<GearSlot, EquippedGear> Gear { get; set; } = [];
    public List<SkillChoice> Skills { get; set; } = [];
    public ArtChoice?[] Arts { get; set; } = new ArtChoice?[GroundArtSlotCount];
    public Dictionary<int, int> SoulVoices { get; set; } = [];
    public string?[] FrameAugments { get; set; } = [];
    public CombatScenario Scenario { get; set; } = new();

    public string Export() => JsonSerializer.Serialize(this, SimulatorJson.Default.BuildDocument);

    public string ExportCode()
    {
        using var code = new MemoryStream();
        using (var compressed = new ZLibStream(code, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            JsonSerializer.Serialize(compressed, this, SimulatorJson.Default.BuildDocument);
        }
        return Convert.ToBase64String(code.GetBuffer().AsSpan(0, (int)code.Length));
    }

    public static BuildDocument Import(string json) =>
        Validate(JsonSerializer.Deserialize(json, SimulatorJson.Default.BuildDocument));

    public static BuildDocument ImportCode(string code)
    {
        using var data = new MemoryStream(Convert.FromBase64String(code));
        using var compressed = new ZLibStream(data, CompressionMode.Decompress);
        using var json = new MemoryStream();
        Span<byte> buffer = stackalloc byte[4096];
        int read;
        while ((read = compressed.Read(buffer)) > 0)
        {
            if (json.Length + read > MaximumCodeJsonBytes)
            {
                throw new InvalidDataException("The build code exceeds the maximum build size.");
            }
            json.Write(buffer[..read]);
        }
        return Validate(JsonSerializer.Deserialize(json.GetBuffer().AsSpan(0, (int)json.Length), SimulatorJson.Default.BuildDocument));
    }

    private static BuildDocument Validate(BuildDocument? document)
    {
        if (document is null)
        {
            throw new InvalidDataException("The build is empty.");
        }
        if (document.Format != 1 || document.Gear is null || document.Skills is null ||
            document.Arts is null || document.FrameAugments is null ||
            document.Scenario is null || document.Scenario.Effects is null || document.Scenario.Steps is null)
        {
            throw new InvalidDataException("This build has an unsupported format or missing fields.");
        }
        return document;
    }
}

public sealed class CombatScenario
{
    public bool Skell { get; set; }
    public int? EnemyId { get; set; }
    public int EnemyLevel { get; set; } = 60;
    public string? Appendage { get; set; }
    public int? CustomEvasion { get; set; }
    public int? CustomResistance { get; set; }
    public int? CustomDefense { get; set; }
    public decimal? AppendageHardness { get; set; }
    public int StartingResource { get; set; } = 3000;
    public int PlayerHpPercent { get; set; } = 100;
    public int EstimateOverdriveCount { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool EstimateSkellOverdrive { get; set; }
    [System.Text.Json.Serialization.JsonInclude]
    internal bool OpeningAttack { get; set; } = true;
    public decimal AuxEnergy { get; set; } = 80;
    public int? StartingFuel { get; set; }
    public int? WeatherId { get; set; }
    public AttackPosition Position { get; set; }
    public AttackElevation Elevation { get; set; }
    public bool AllowSkellQuickCooldown { get; set; } = true;
    public List<StatusChoice> Effects { get; set; } = [];
    public List<TimelineStep> Steps { get; set; } = [];
}

public sealed class BuildPlanner(Catalog catalog)
{
    public static IReadOnlyList<GearSlot> GroundSlots { get; } =
        [GearSlot.Melee, GearSlot.Ranged, GearSlot.Head, GearSlot.Torso, GearSlot.RightArm, GearSlot.LeftArm, GearSlot.Legs];

    public static IReadOnlyList<GearSlot> SkellArmorSlots { get; } =
        [GearSlot.SkellHead, GearSlot.SkellTorso, GearSlot.SkellRightArm, GearSlot.SkellLeftArm, GearSlot.SkellLegs];

    public static IReadOnlyList<GearSlot> Mounts { get; } =
        [GearSlot.SidearmLeft, GearSlot.SidearmRight, GearSlot.ShoulderLeft, GearSlot.ShoulderRight,
         GearSlot.BackLeft, GearSlot.BackRight, GearSlot.ArmLeft, GearSlot.ArmRight, GearSlot.SpareLeft, GearSlot.SpareRight];

    public static IReadOnlyList<GearSlot> SkellPaletteMounts { get; } =
        [GearSlot.SpareLeft, GearSlot.ArmLeft, GearSlot.ShoulderLeft, GearSlot.BackLeft,
         GearSlot.BackRight, GearSlot.ShoulderRight, GearSlot.ArmRight, GearSlot.SpareRight];

    public bool CanEquip(BuildDocument build, GearSlot slot, GearDefinition gear)
    {
        if (gear.IsGround)
        {
            return gear.Slots.Contains(slot);
        }

        if (build.FrameId is not int id || !catalog.FrameById.TryGetValue(id, out var frame) ||
            !gear.Slots.Contains(slot) || gear.Ares || frame.Ares || gear.Level > frame.Level ||
            gear.ArmorClass > frame.Weight)
        {
            return false;
        }

        return build.Gear.All(pair => pair.Key == slot ||
            !catalog.GearById.TryGetValue(pair.Value.Id, out var equipped) ||
            (!equipped.Occupies.Contains(slot) && !gear.Occupies.Contains(pair.Key) &&
             !gear.Occupies.Intersect(equipped.Occupies).Any()));
    }

    public bool CanUseArt(BuildDocument build, ArtDefinition art) =>
        !art.Skell && GroundSlots.Take(2).Any(slot =>
            GetGear(build, slot)?.WeaponType == art.WeaponType);

    public GearDefinition? GetGear(BuildDocument build, GearSlot slot) =>
        build.Gear.TryGetValue(slot, out var equipment)
            ? catalog.GearById.GetValueOrDefault(equipment.Id)
            : null;

    public void Equip(BuildDocument build, GearSlot slot, string id)
    {
        if (!catalog.GearById.TryGetValue(id, out var gear) || !CanEquip(build, slot, gear))
        {
            throw new ArgumentException("This item does not fit the selected slot.", nameof(id));
        }
        if (build.Gear.GetValueOrDefault(slot)?.Id != id)
        {
            build.Gear[slot] = NewGear(gear);
        }
    }

    public void FitFrame(BuildDocument build, int? frameId)
    {
        if (frameId == build.FrameId)
        {
            return;
        }
        var frame = frameId is null ? null : catalog.FrameById[frameId.Value];
        build.FrameId = frameId;
        build.FrameAugments = new string?[frame?.Sockets ?? 0];
        foreach (GearSlot slot in SkellArmorSlots.Concat(Mounts))
        {
            build.Gear.Remove(slot);
        }
        if (frame is null)
        {
            return;
        }

        FitDefaults(build, SkellArmorSlots, "sa", frame.Armor);
        FitDefaults(build, Mounts, "sw", frame.Weapons);
    }

    public IEnumerable<(GearSlot Mount, ArtDefinition Art)> SkellArts(BuildDocument build)
    {
        foreach (GearSlot slot in SkellPaletteMounts)
        {
            var weapon = GetGear(build, slot);
            if (weapon is not null && catalog.ArtById.TryGetValue($"sa:{weapon.ArtId}", out var art))
            {
                yield return (slot, art);
            }
        }
    }

    public void Repair(BuildDocument build)
    {
        build.Name = string.IsNullOrWhiteSpace(build.Name) ? "Cross" : build.Name.Trim()[..Math.Min(build.Name.Trim().Length, 60)];
        build.Level = Math.Clamp(build.Level, 1, 99);
        if (!catalog.ClassById.ContainsKey(build.ClassId))
        {
            build.ClassId = 1;
        }
        var frame = build.FrameId is int frameId ? catalog.FrameById.GetValueOrDefault(frameId) : null;
        build.FrameId = frame?.Id;
        build.FrameAugments = RepairAugments(build.FrameAugments, AugmentSlot.Frame, frame?.Sockets ?? 0);
        foreach ((GearSlot slot, EquippedGear equipment) in build.Gear.ToArray())
        {
            var item = equipment?.Id is string gearId ? catalog.GearById.GetValueOrDefault(gearId) : null;
            if (item is null || !FitsExisting(slot, item, frame))
            {
                build.Gear.Remove(slot);
                continue;
            }

            var repaired = new BattleTraits(catalog, item).Repair(equipment!);
            build.Gear[slot] = repaired with
            {
                Augments = RepairAugments(repaired.Augments, item.AugmentSlot,
                    Math.Clamp(repaired.Augments?.Length ?? item.Sockets, item.Sockets, item.MaxSockets)),
            };
        }
        if (frame is { Ares: true })
        {
            FitDefaults(build, SkellArmorSlots, "sa", frame.Armor);
            FitDefaults(build, Mounts, "sw", frame.Weapons);
        }
        else if (frame is not null)
        {
            var occupied = new HashSet<GearSlot>();
            foreach (var mount in Mounts.Where(build.Gear.ContainsKey)
                         .OrderByDescending(mount => GetGear(build, mount)!.Occupies.Length))
            {
                var required = GetGear(build, mount)!.Occupies.Append(mount);
                if (required.Any(occupied.Contains))
                {
                    build.Gear.Remove(mount);
                }
                else
                {
                    occupied.UnionWith(required);
                }
            }
        }

        build.Skills = build.Skills.Where(s => s is not null && catalog.SkillById.ContainsKey(s.Id))
            .DistinctBy(s => s.Id).Take(5)
            .Select(s => s with { Rank = Math.Clamp(s.Rank, 1, 5) }).ToList();
        var artSlots = new ArtChoice?[BuildDocument.GroundArtSlotCount];
        var equippedArts = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < Math.Min(build.Arts.Length, artSlots.Length); i++)
        {
            if (build.Arts[i] is { Id: { } id } choice && catalog.ArtById.TryGetValue(id, out var art) &&
                !art.Skell && equippedArts.Add(id))
            {
                artSlots[i] = choice with { Rank = Math.Clamp(choice.Rank, 1, 5) };
            }
        }
        build.Arts = artSlots;
        build.SoulVoices = (build.SoulVoices ?? []).Where(voice =>
            catalog.SoulVoices.Any(trigger => trigger.Id == voice.Key && trigger.Options.Any(option => option.Id == voice.Value)))
            .OrderBy(voice => voice.Key).Take(16).ToDictionary();
        if (build.Scenario.EnemyId is int enemyId && catalog.EnemyById.TryGetValue(enemyId, out var enemy))
        {
            build.Scenario.EnemyLevel = Math.Clamp(build.Scenario.EnemyLevel, enemy.MinimumLevel, enemy.MaximumLevel);
        }
        if (build.Scenario.Skell && frame is null)
        {
            build.Scenario.Skell = false;
        }
        build.Scenario.PlayerHpPercent = Math.Clamp(build.Scenario.PlayerHpPercent, 1, 100);
        build.Scenario.EstimateOverdriveCount = Math.Clamp(build.Scenario.EstimateOverdriveCount, 0, catalog.Overdrive[2]);
        build.Scenario.Effects = build.Scenario.Effects.Where(s => s is not null && catalog.StatusById.ContainsKey(s.Id))
            .Select(s => s with { Tier = Math.Clamp(s.Tier, 1, 6) }).Take(100).ToList();
        build.Scenario.Steps = build.Scenario.Steps.Where(s => s is not null && s.Time is >= 0 and <= 3600)
            .Take(500).ToList();
    }

    public static string TraitKey(GearDefinition gear, int id) => $"{(gear.IsGround ? 'g' : 's')}:{id}";

    private string?[] RepairAugments(string?[]? augments, AugmentSlot slot, int count)
    {
        var result = new string?[count];
        for (int i = 0; i < Math.Min(count, augments?.Length ?? 0); i++)
        {
            if (augments![i] is string id && catalog.AugmentById.GetValueOrDefault(id) is { } augment &&
                (augment.Slot == slot || augment.Slot == AugmentSlot.Unknown &&
                 id[0] == (slot is AugmentSlot.GroundWeapon or AugmentSlot.GroundArmor ? 'g' : 's')))
            {
                result[i] = id;
            }
        }
        return result;
    }

    private static bool FitsExisting(GearSlot slot, GearDefinition item, FrameDefinition? frame)
    {
        if (item.IsGround || frame is null)
        {
            return item.IsGround && item.Slots.Contains(slot);
        }
        if (!frame.Ares)
        {
            return item.Slots.Contains(slot) && !item.Ares && item.Level <= frame.Level && item.ArmorClass <= frame.Weight;
        }

        var slots = item.IsWeapon ? Mounts : SkellArmorSlots;
        var defaults = item.IsWeapon ? frame.Weapons : frame.Armor;
        return slots.Select((s, index) => (s, index)).Any(pair => pair.s == slot &&
            item.Id == $"{(item.IsWeapon ? "sw" : "sa")}:{defaults[pair.index]}");
    }

    private static EquippedGear NewGear(GearDefinition gear) => new(gear.Id, new string?[gear.Sockets]);

    private void FitDefaults(BuildDocument build, IReadOnlyList<GearSlot> slots, string prefix, int[] ids)
    {
        for (int i = 0; i < slots.Count; i++)
        {
            if (catalog.GearById.TryGetValue($"{prefix}:{ids[i]}", out var gear))
            {
                build.Gear.TryAdd(slots[i], NewGear(gear));
            }
        }
    }
}
