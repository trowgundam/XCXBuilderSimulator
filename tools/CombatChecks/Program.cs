using XCXBuilderSimulator.Shared;

var catalog = await Catalog.LoadAsync();
var calculator = new CombatCalculator(catalog);
var stats = new StatCalculator(catalog);

Check(125, stats.Calculate(new BuildDocument { Level = 7, ClassId = 4 }, false)[Stat.MeleeAccuracy], "Class rounding");
Check(44, stats.EnemyStat(catalog.EnemyById[374], 20, Stat.Evasion), "Tainted Caro evasion");
Check(73, stats.EnemyStat(catalog.EnemyById[735], 99, Stat.Evasion), "Telethia evasion");
Check(1, catalog.ArtById["ga:128"].AttackStatDivisor, "Multishot Art uses full attack stat per hit");
Check(1, catalog.ArtById["sa:52"].AttackStatDivisor, "Mounted Skell Art divisor");
Check(0.75m, catalog.EnemyById[3].Parts.First(part => part.Id == "hand_R").Multiplier, "Cartridge appendage hardness");

var planner = new BuildPlanner(catalog);
var artBuild = new BuildDocument();
planner.Equip(artBuild, GearSlot.Ranged, "gw:1");
artBuild.Arts[3] = new ArtChoice("ga:12", 3);
artBuild.Arts[6] = new ArtChoice("ga:13", 5);
var savedPalette = BuildDocument.Import(artBuild.Export());
planner.Repair(savedPalette);
Check(new ArtChoice("ga:12", 3), savedPalette.Arts[3], "Ground Art rank and slot survive a save");
Check(null, savedPalette.Arts[4], "Ground palette retains empty slots");
Check(2, calculator.AvailableArts(savedPalette).Count(), "Combat uses equipped Arts across empty palette slots");

var skellBuild = new BuildDocument();
foreach (var frame in catalog.Frames)
{
    planner.FitFrame(skellBuild, frame.Id);
    var factoryGear = skellBuild.Gear.ToArray();
    planner.Repair(skellBuild);
    Check(true, factoryGear.All(pair => planner.GetGear(skellBuild, pair.Key)?.Id == pair.Value.Id),
        $"Factory mounts survive loading the {frame.Name} build");
}

planner.FitFrame(skellBuild, 20);
var hexad = catalog.GearById["sw:134"];
Check(false, planner.CanEquip(skellBuild, GearSlot.BackLeft, hexad), "Hexad-Partican mounts on the right back");
planner.Equip(skellBuild, GearSlot.BackRight, hexad.Id);
Check(GearSlot.BackRight, planner.SkellArts(skellBuild).Single().Mount, "Four-slot weapon adds one Art");
foreach (var covered in new[] { GearSlot.BackLeft, GearSlot.ShoulderLeft, GearSlot.ShoulderRight })
{
    var compatible = catalog.Equipment.First(item => !item.Ares && item.Level <= 20 && item.Slots.Contains(covered));
    Check(false, planner.CanEquip(skellBuild, covered, compatible), $"Hexad-Partican reserves {covered}");
}

planner.FitFrame(skellBuild, 32);
var electricFlood = catalog.GearById["sw:2641"];
var leftShoulder = planner.GetGear(skellBuild, GearSlot.ShoulderLeft)!;
Check(false, planner.CanEquip(skellBuild, GearSlot.ShoulderRight, electricFlood), "Electric-Flood needs both shoulders clear of other weapons");
skellBuild.Gear.Remove(GearSlot.ShoulderLeft);
planner.Equip(skellBuild, GearSlot.ShoulderRight, electricFlood.Id);
Check(false, planner.CanEquip(skellBuild, GearSlot.ShoulderLeft, leftShoulder), "Electric-Flood reserves the left shoulder");

foreach (var frameId in new[] { 21, 251, 260, 261, 264 })
{
    planner.FitFrame(skellBuild, frameId);
    var installed = skellBuild.Gear[GearSlot.SidearmLeft];
    Check(false, planner.CanEquip(skellBuild, GearSlot.SidearmLeft, catalog.GearById["sw:136"]),
        $"{catalog.FrameById[frameId].Name} has fixed weapons");
    skellBuild.Gear.Remove(GearSlot.SidearmLeft);
    planner.Repair(skellBuild);
    Check(installed.Id, planner.GetGear(skellBuild, GearSlot.SidearmLeft)?.Id, "Fixed frame retains factory equipment");
}

var build = new BuildDocument { Level = 99 };
build.Gear[GearSlot.Melee] = new EquippedGear("gw:110", [], []);
build.Gear[GearSlot.Ranged] = new EquippedGear("gw:1", [], []);
build.Scenario.CustomDefense = 0;
build.Scenario.CustomResistance = 0;
build.Scenario.CustomEvasion = 300;

var hercules = catalog.ArtById["ga:159"];
var normalizedArt = hercules with { Ranks = [new ArtRank(100, 60, 0, 0)] };
var ordinary = new ArtAttack(normalizedArt, GearSlot.Melee, 1);
var basic = calculator.Estimate(build, ordinary, []);
Check(159, basic.Minimum, "Minimum uses the native weapon spread");
Check(185, basic.Maximum, "Damage variance bound is exclusive");
Check(198, basic.CriticalMinimum, "Critical additive bonus");
Check(232, basic.CriticalMaximum, "Critical variance bound");
Check(0.70m, basic.HitChance, "Ordinary hit roll");
build.Scenario.EnemyId = 3;
Check(true, calculator.Estimate(build, ordinary, []).Expected is > 0, "Known target and roll distribution produce an estimated value");
build.Scenario.EnemyId = null;

build.Gear[GearSlot.Melee] = new EquippedGear("gw:110", ["g:665"], []);
Check(0, stats.Weapon(build, GearSlot.Melee).Stability, "Stabilizer narrows the spread in points");
build.Scenario.CustomEvasion = 550;
var lob = ordinary with { Art = normalizedArt with { AttackCorrection = -5 } };
build.Scenario.Position = AttackPosition.Rear;
build.Scenario.Elevation = AttackElevation.Above;
Check(0.22m, calculator.Estimate(build, lob, []).HitChance, "Both position factors truncate before hit adjustment");
build.Scenario.Position = AttackPosition.Front;
build.Scenario.Elevation = AttackElevation.Level;

var stance = new ActiveStatus(catalog.StatusById[58], 5, CombatSide.Player, decimal.MaxValue);
build.Skills.Add(new SkillChoice(60, 5));
Check(546, calculator.Estimate(build, ordinary, [stance]).Minimum, "Offensive Stance and Aura Assault multiply the complete attack component");
build.Skills.Clear();
build.Skills.Add(new SkillChoice(57, 5));
Check(1092, calculator.Estimate(build, ordinary, [], overdriveCount: 100).Minimum, "Ether Boost and Overdrive are additive");
build.Skills.Clear();

build.Skills.Add(new SkillChoice(56, 5));
build.Gear[GearSlot.Melee] = new EquippedGear("gw:110", ["g:3432", "g:3432", "g:3432"], []);
build.Gear[GearSlot.Ranged] = new EquippedGear("gw:1", ["g:3432", "g:3432"], []);
build.Scenario.Appendage = "fixture";
build.Scenario.AppendageHardness = 1;
var softPart = calculator.Estimate(build, ordinary, []);
Check(995, softPart.Minimum, "Five Appendage Crushers multiply before Core Crusher");
Check(true, softPart.PreventsAppendageDamage, "Core Crusher clears appendage damage");
var capped = ordinary with { Art = normalizedArt with { Ranks = [new ArtRank(10_000_000, 60, 0, 0)] } };
Check(99_999_984, calculator.Estimate(build, capped, [], CooldownStage.Tertiary).Minimum,
    "Cooldown then Core Crusher apply after the cap with native rounding");
build.Scenario.Appendage = null;
Check(false, calculator.Estimate(build, ordinary, []).PreventsAppendageDamage, "Core Crusher requires a targeted appendage");
build.Skills.Clear();

var blossom = new ArtAttack(catalog.ArtById["ga:140"], GearSlot.Melee, 1);
build.Scenario.CustomResistance = -50;
int? blossomDamage = calculator.Estimate(build, blossom, []).Minimum;
build.Scenario.CustomResistance = 50;
Check(blossomDamage, calculator.Estimate(build, blossom, []).Minimum, "Blossom Dance ignores positive and negative resistance");
build.Scenario.CustomResistance = 0;
build.Scenario.PlayerHpPercent = 10;
var lowHealth = calculator.Estimate(build, new ArtAttack(hercules, GearSlot.Melee, 5), []);
Check(true, lowHealth.Modifiers.Any(modifier => modifier.Value == "+45% damage from missing HP"), "Hercules Blow HP scaling");

var tpBonus = new ArtAttack(catalog.ArtById["ga:3"], GearSlot.Ranged, 5);
Check(calculator.Estimate(build, tpBonus, []).Minimum,
    calculator.Estimate(build, tpBonus, [], CooldownStage.Tertiary).Minimum, "TP cooldown bonus leaves damage unchanged");

build.Arts[2] = new ArtChoice(hercules.Id, 5);
build.Scenario.Steps = [
    new TimelineStep(0, TimelineAction.Overdrive),
    new TimelineStep(0, TimelineAction.Art, hercules.Id, GearSlot.Melee),
    new TimelineStep(11, TimelineAction.Art, hercules.Id, GearSlot.Melee),
];
var timeline = calculator.Run(build);
Check(2, timeline.Count(item => item.Label == hercules.Name && item.Damage is not null), "Overdrive charges a 36-second primary recast by 11 seconds");
Check(lowHealth.Minimum, timeline.First(item => item.Damage is not null).Damage!.Minimum, "Timeline shares the verified estimate");

var topple = new ActiveStatus(catalog.StatusById[3], 1, CombatSide.Target, decimal.MaxValue);
Check(1m, calculator.Estimate(build, ordinary, [topple]).HitChance, "Topple forces the hit before the accuracy roll");

var flame = catalog.ArtById["ga:12"];
build.Gear[GearSlot.Ranged] = new EquippedGear("gw:1", [], []);
build.Arts[2] = new ArtChoice(flame.Id, 1);
build.Scenario.Steps = [
    new TimelineStep(0, TimelineAction.Art, flame.Id, GearSlot.Ranged, AssumeDebuffLands: true),
    new TimelineStep(3, TimelineAction.ApplyStatus, Status: 284, Tier: 6, Side: CombatSide.Target, Duration: 4),
];
var ticks = calculator.Run(build).Where(item => item.Label == "Blaze" && item.Damage is not null).ToArray();
Check(5, ticks.Length, "Blaze ticks on its expiration frame");
Check(3m, ticks[1].Time - ticks[0].Time, "Blaze interval");
Check(101, ticks[0].Damage!.Minimum, "Conduction Rise applies to the stored Blaze damage at tick time");
Check(29, ticks[1].Damage!.Minimum, "Conduction Rise expiration leaves the snapshot unchanged");

var skellOverdrive = new BuildDocument();
planner.FitFrame(skellOverdrive, 86);
skellOverdrive.Scenario.Skell = true;
skellOverdrive.Scenario.CustomDefense = 0;
skellOverdrive.Scenario.CustomResistance = 0;
skellOverdrive.Scenario.CustomEvasion = 0;
var skellAttacks = calculator.AvailableArts(skellOverdrive).ToArray();
var skellMelee = skellAttacks.First(attack => attack.Art.Action == 1);
var skellRanged = skellAttacks.First(attack => attack.Art.Action == 3);
var meleeBoost = calculator.Estimate(skellOverdrive, skellMelee, [], skellOverdrive: true);
var rangedBoost = calculator.Estimate(skellOverdrive, skellRanged, [], skellOverdrive: true);
Check(true, meleeBoost.Modifiers.Any(modifier => modifier.Value == "+100% damage"), "Verus melee Arts receive the late damage bonus");
Check(true, rangedBoost.Minimum > calculator.Estimate(skellOverdrive, skellRanged, []).Minimum,
    "Verus Overdrive buffs ranged Art power through the early attack input");

planner.FitFrame(skellOverdrive, 251);
var vajra = calculator.AvailableArts(skellOverdrive).Single(attack => attack.Art.Id == "sa:152");
skellOverdrive.Scenario.StartingFuel = 1;
skellOverdrive.Scenario.Steps =
[
    new TimelineStep(0, TimelineAction.Overdrive),
    new TimelineStep(0, TimelineAction.Art, vajra.Art.Id, vajra.Slot),
    new TimelineStep(6, TimelineAction.Art, vajra.Art.Id, vajra.Slot),
    new TimelineStep(28, TimelineAction.Art, vajra.Art.Id, vajra.Slot),
];
var skellTimeline = calculator.Run(skellOverdrive);
Check(3000, skellTimeline[0].Resource, "Skell Overdrive retains the GP until the last phase ends");
Check(2, skellTimeline.Count(row => row.Label == vajra.Art.Name && !row.Invalid && row.Damage is null),
    "Ares Overdrive accelerates the 16-second recast and bypasses the Art fuel charge");
Check(true, skellTimeline.Where(row => row.Damage is not null)
    .All(row => row.Fuel == 1 && row.Damage!.Modifiers.Any(modifier => modifier.Value == "+200% damage")),
    "Ares impacts use the frame bonus and leave fuel intact");
Check(28m, skellTimeline.Single(row => row.Label == "Overdrive end").Time, "Two guaranteed native phases total 28 seconds");
Check(0, skellTimeline.Single(row => row.Label == "Overdrive end").Resource, "Skell Overdrive ends by spending the listed GP");
Check(true, skellTimeline[^1].Invalid, "An Art after the end requires fuel again");

Console.WriteLine("Combat and catalog checks passed.");

static void Check<T>(T expected, T actual, string name)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException($"{name}. Expected {expected}, received {actual}.");
    }
}
