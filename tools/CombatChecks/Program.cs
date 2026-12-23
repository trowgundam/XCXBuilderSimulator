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
var totals = TimelineSummary.From(timeline);
Check(timeline[^1].Time, totals.Seconds, "Duration includes the last impact");
Check(null, totals.Damage, "An unknown expectation is distinct from zero damage");
var impact = timeline.First(row => row.Damage is not null);
var known = impact with { Time = 2, Damage = impact.Damage! with { Hits = 3, Expected = 120m } };
var measured = TimelineSummary.From([known, known with { Time = 6 }]);
Check(240m, measured.Damage, "Expected damage already includes each impact’s hit count");
Check(40m, measured.Dps, "DPS uses the time from zero");
Check(null, TimelineSummary.From([timeline[0] with { Time = 0 }]).Dps, "Zero-duration timeline has no DPS");
Check(1, TimelineSummary.From([timeline[0] with { Invalid = true }]).Invalid, "Invalid events are reported");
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
Check(null, TimelineSummary.From(calculator.Run(build)).Damage, "Snapshot ranges prevent a misleading damage total");
Check(5, ticks.Length, "Blaze ticks on its expiration frame");
Check(3m, ticks[1].Time - ticks[0].Time, "Blaze interval");
Check(101, ticks[0].Damage!.Minimum, "Conduction Rise applies to the stored Blaze damage at tick time");
Check(29, ticks[1].Damage!.Minimum, "Conduction Rise expiration leaves the snapshot unchanged");

build.Scenario.Effects = [new(28, 1, CombatSide.Target)];
build.Scenario.Steps.Add(new(12, TimelineAction.SwitchWeapon, Mount: GearSlot.Melee));
var persistentBlaze = calculator.Run(build);
Check(true, persistentBlaze.Any(e => e.Label == "Blaze" && e.Damage is not null), "Refreshed untimed Blaze ticks inside the rotation");
Check(12m, persistentBlaze[^1].Time, "Untimed Blaze does not extend the rotation indefinitely");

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
var openingBuild = BuildDocument.Import(skellOverdrive.Export());
Check(true, calculator.HasOpeningDamage(openingBuild), "Ares 90 has innate Draw.OPENING-DMG IX");
var ordinaryVajra = calculator.Estimate(openingBuild, vajra, []);
var openingVajra = calculator.EstimateOpening(openingBuild, vajra, []);
Check(true, openingVajra.Modifiers.Any(m => m.Name == "Draw.OPENING-DMG IX" && m.Value == "+45% damage"),
    "Innate opening trait is an additive damage bonus");
Check(false, ordinaryVajra.Modifiers.Any(m => m.Name.StartsWith("Draw.OPENING-DMG")), "Regular estimate excludes opener");
Check(true, openingVajra.Minimum > ordinaryVajra.Minimum && openingVajra.CriticalMinimum > ordinaryVajra.CriticalMinimum,
    "Opening normal and critical ranges increase");
openingBuild.Scenario.Steps =
[
    new(0, TimelineAction.Art, "missing", vajra.Slot),
    new(0, TimelineAction.CockpitTime),
    new(1, TimelineAction.Art, vajra.Art.Id, vajra.Slot),
    new(30, TimelineAction.Art, vajra.Art.Id, vajra.Slot),
];
var openingHits = calculator.Run(openingBuild).Where(row => row.Damage is not null).ToArray();
Check(10, openingHits.Length, "Both Vajra casts land five hits");
Check(true, openingHits.Take(5).All(row => row.Damage!.Minimum == openingVajra.Minimum),
    "Setup and failed casts leave the opener available for every hit of the first damaging Art");
Check(true, openingHits.Skip(5).All(row => row.Damage!.Minimum == ordinaryVajra.Minimum), "Second cast is ordinary");
openingBuild.Scenario.OpeningAttack = false;
Check(false, BuildDocument.Import(openingBuild.Export()).Scenario.OpeningAttack, "Opening toggle survives save");
Check(true, calculator.Run(openingBuild).Where(row => row.Damage is not null)
    .All(row => row.Damage!.Minimum == ordinaryVajra.Minimum), "Disabling opener leaves all hits ordinary");
openingBuild.Gear[vajra.Slot] = openingBuild.Gear[vajra.Slot] with { Augments = ["s:2701", "s:2701"] };
var stackedOpening = calculator.EstimateOpening(openingBuild, vajra, []);
Check(2, stackedOpening.Modifiers.Count(m => m.Name == "Draw.OPENING-DMG XX"), "Both opening augments stack");
Check(true, stackedOpening.Minimum > openingVajra.Minimum, "Opening augments stack with the innate trait");
Check(ordinaryVajra.Minimum, calculator.Estimate(openingBuild, vajra, []).Minimum, "Opening augments leave regular damage unchanged");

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

// The stock Ares 90 carries Crush.GP IX on Vajra. A body hit cannot
// destroy an appendage, and its GP reward does not modify cannon damage.
var cannonBuild = new BuildDocument();
planner.FitFrame(cannonBuild, 251);
cannonBuild.Scenario = new CombatScenario
{
    Skell = true, EnemyId = 3282, EnemyLevel = 99, Position = AttackPosition.Rear, Elevation = AttackElevation.Above,
    AllowSkellQuickCooldown = true, AuxEnergy = 240,
    Steps = [new(0, TimelineAction.Art, "sa:154", GearSlot.ShoulderLeft),
             new(3, TimelineAction.Art, "sa:154", GearSlot.ShoulderLeft, QuickCooldown: true)],
};
var cannon = calculator.AvailableArts(cannonBuild).Single(a => a.Art.Id == "sa:154");
var cannonEstimate = calculator.Estimate(cannonBuild, cannon, []);
Check(true, cannonEstimate.Detail!.Contains("Crush.GP IX"), "Unmodeled GP reward stays in calculation notes");
Check(true, cannonEstimate.Expected > 0, "Appendage GP reward does not suppress standalone damage");
var cannonOpening = calculator.EstimateOpening(cannonBuild, cannon, []);
var cannonEvents = calculator.Run(cannonBuild);
var cannonTotals = TimelineSummary.From(cannonEvents);
Check(6, cannonEvents.Count(e => e.Damage is not null), "Two cannon casts include six impacts");
Check(cannonOpening.Expected + cannonEstimate.Expected, cannonTotals.Damage, "Opening plus regular expected damage");
Check(true, cannonTotals.Dps > 0, "GP reward does not suppress timeline DPS");
cannonBuild.FrameAugments[0] = "s:3022";
Check(cannonEstimate.Expected, calculator.Estimate(cannonBuild, cannon, []).Expected, "Vehicle defense leaves outgoing damage intact");
cannonBuild.FrameAugments[0] = "s:2036";
Check(null, calculator.Estimate(cannonBuild, cannon, []).Expected, "Unresolved appendage attack bonus blocks expected damage");
Check(null, TimelineSummary.From(calculator.Run(cannonBuild)).Dps, "Unresolved attack bonus blocks timeline DPS");

var debuffs = new BuildDocument();
planner.FitFrame(debuffs, 20);
debuffs.Scenario.Skell = true;
debuffs.Scenario.EnemyId = 374;
planner.Equip(debuffs, GearSlot.ShoulderRight, "sw:1124");
planner.FitFrame(debuffs, 20);
Check("sw:1124", debuffs.Gear[GearSlot.ShoulderRight].Id, "Reselecting the frame preserves custom weapons");
debuffs.Scenario.Steps = [new(0, TimelineAction.Art, "sa:61", GearSlot.ShoulderRight)];
var pulse = calculator.Run(debuffs).Single(row => row.Damage is not null).Damage!;
Check(0m, TimelineSummary.From(calculator.Run(debuffs)).Damage, "Hit-only debuff contributes zero damage");
Check(true, pulse.HitChance.HasValue && pulse.Minimum is null, "Negative Pulse rolls accuracy without an element");
debuffs.Scenario.StartingResource = 0;
debuffs.Scenario.StartingFuel = 48;
debuffs.Gear[GearSlot.ShoulderRight] = new("sw:1124", ["s:695", "s:735"]);
debuffs.Scenario.Steps.Add(new(14.9m, TimelineAction.Art, "sa:61", GearSlot.ShoulderRight));
debuffs.Scenario.Steps.Add(new(15, TimelineAction.Art, "sa:61", GearSlot.ShoulderRight));
var modified = calculator.Run(debuffs);
Check(1, modified.Count(row => row.Invalid && row.Time == 14.9m), "Modified 600-frame recast still needs 0.1 s");
Check(0, modified[^1].Fuel, "Two casts consume 24 fuel each with WP-FUEL XX");
Check(100, modified[^1].Resource, "The mounted Antipulser supplies 50 GP per impact");
debuffs.Gear[GearSlot.ShoulderRight] = new("sw:1124", ["s:695", "s:695"]);
debuffs.Scenario.StartingFuel = 60;
debuffs.Scenario.Steps[1] = debuffs.Scenario.Steps[1] with { Time = 9.9m };
debuffs.Scenario.Steps[2] = debuffs.Scenario.Steps[2] with { Time = 10 };
var stackedSpeed = calculator.Run(debuffs);
Check(9.9m, stackedSpeed.Single(e => e.Invalid).Time, "Two speed augments halve the recast to 300 frames");
Check(0, stackedSpeed[^1].Fuel, "Both Antipulser casts succeeded");
debuffs.Gear[GearSlot.ShoulderRight] = new("sw:1124", ["s:735", "s:735"]);
debuffs.Scenario.Steps = [debuffs.Scenario.Steps[0]];
Check(42, calculator.Run(debuffs)[^1].Fuel, "Two fuel augments reduce 30 fuel by 40%");
debuffs.Scenario.Steps = [new(0, TimelineAction.Art, "sa:106", GearSlot.ArmLeft)];
planner.Equip(debuffs, GearSlot.ArmLeft, "sw:2204");
Check(0, calculator.Run(debuffs)[^1].Resource, "Mounted GP replaces the default Art gain even at zero");
debuffs.Gear[GearSlot.ArmLeft].Augments[0] = "s:2321";
Check(200, calculator.Run(debuffs)[^1].Resource, "Arts.GP XX triggers once for the five-shot Minigun");

// Exercise every mounted weapon variant, including attribute-free debuffs, against a real resistance array.
foreach (var weapon in catalog.Equipment.Where(g => g.ArtId > 0 && g.Slots.Any(BuildPlanner.SkellPaletteMounts.Contains)))
{
    var slot = weapon.Slots[0];
    debuffs.Gear.Clear();
    debuffs.Gear[slot] = new EquippedGear(weapon.Id, []);
    var attack = new ArtAttack(catalog.ArtById[$"sa:{weapon.ArtId}"], slot, 1);
    var estimate = calculator.Estimate(debuffs, attack, []);
    if (attack.Art.Action is 17 or 18)
    {
        Check(true, estimate.HitChance.HasValue, $"Debuff accuracy for {weapon.Id}");
    }
}

var ares = new BuildDocument();
planner.FitFrame(ares, 251);
var helm = ares.Gear[GearSlot.SkellHead];
var helmRules = new BattleTraits(catalog, catalog.GearById[helm.Id]);
Check("sa:931", helm.Id, "Ares 90 head armor");
Check(false, helmRules.HasDrops, "Ares 90 has no random helm traits");
Check(false, helmRules.CanChange(helm, 0, -1), "Cannot reduce the factory rank");
var basePotential = stats.Calculate(ares, true).Values[Stat.Potential];
for (int slot = 0; slot < 3; slot++)
{
    for (int rank = 0; rank < 4; rank++)
        helm = helmRules.Change(helm, slot, 1);
    Check(false, helmRules.CanChange(helm, slot, 1), "Rank XX stops before the next trait family");
}
Check(0, helmRules.Remaining(helm), "All three traits share twelve upgrades");
Check(true, helm.Traits!.SequenceEqual([160, 100, 1615]), "Potential, evasion and ether damage reach XX");
ares.Gear[GearSlot.SkellHead] = helm;
var upgradedPotential = stats.Calculate(ares, true).Values[Stat.Potential];
Check(basePotential.Flat + 20, upgradedPotential.Flat, "Upgraded Potential adds 20 before percentage bonuses");
Check(basePotential.Total + 25, upgradedPotential.Total, "Ares percentage bonuses amplify Potential");
var reloaded = BuildDocument.Import(ares.Export());
planner.Repair(reloaded);
Check(true, reloaded.Gear[GearSlot.SkellHead].Traits!.SequenceEqual(helm.Traits!), "Fixed frame upgrades survive reload");
Check(1, helmRules.Remaining(helmRules.Change(helm, 0, -1)), "Undo one rank");
Check(true, helmRules.Repair(helm with { Traits = [1, 0, 1612] }).Traits!.SequenceEqual([156, 96, 1612]),
    "Repair replaces swapped and cleared innate traits but keeps valid upgrades");

var oneUpgrade = new BattleTraits(catalog, catalog.GearById["ga:330"]);
var headgear = oneUpgrade.Change(new EquippedGear("ga:330", []), 0, 1);
Check(false, oneUpgrade.CanChange(headgear, 1, 1), "Shared equipment budget blocks another trait");
Check(true, oneUpgrade.CanChange(oneUpgrade.Change(headgear, 0, -1), 1, 1), "Reallocate a planned upgrade");

var dropRules = new BattleTraits(catalog, catalog.GearById["gw:194"]);
Check(true, dropRules.IsRoll([641, 721]), "Advanced Iron Sword can roll weapon power and TP gain");
Check(false, dropRules.IsRoll([641, 641]), "Previously drawn IDs leave the pool");
Check(false, dropRules.IsRoll([156]), "Unrelated augment cannot become a drop trait");
var rolledSword = dropRules.SetRoll(new EquippedGear("gw:194", []), [641, 721]);
Check(false, dropRules.CanChange(rolledSword, 1, 1), "Unranked TP gain has no upgrade recipe");
var randomBuild = new BuildDocument();
randomBuild.Gear[GearSlot.Melee] = dropRules.Change(rolledSword, 0, 1);
var loadedDrop = BuildDocument.Import(randomBuild.Export());
planner.Repair(loadedDrop);
var restoredSword = loadedDrop.Gear[GearSlot.Melee];
Check(true, restoredSword.RolledTraits!.SequenceEqual([641, 721]), "Original roll survives serialization");
Check(4, dropRules.Remaining(restoredSword), "Reload retains spent upgrades");
Check(true, dropRules.Repair(restoredSword with { RolledTraits = null }).RolledTraits!.SequenceEqual([641, 721]),
    "Infer the original drop from legacy upgraded IDs");
var goldOnly = new BattleTraits(catalog, catalog.GearById["sw:157"]);
Check(true, goldOnly.IsRoll([228, 47, 87]), "Gold three-trait roll");
Check(false, goldOnly.IsRoll([47, 228, 87]), "Gold first trait uses the good pool");
Check(false, goldOnly.IsRoll([228, 47]), "Required third trait cannot be omitted");
foreach (var (id, paths) in catalog.TraitDrops)
{
    var gear = catalog.GearById[id];
    foreach (int pool in paths.SelectMany(path => path).Distinct())
        Check(true, catalog.TraitPools[pool].All(trait => catalog.AugmentById.ContainsKey(BuildPlanner.TraitKey(gear, trait))),
            $"Every drop trait resolves for {id}");
}

var customized = BuildDocument.Import("""{"gear":{"Melee":{"id":"gw:21","traits":[],"augments":["g:641","g:644"]},"Head":{}}}""");
planner.Repair(customized);
Check(false, customized.Gear.ContainsKey(GearSlot.Head), "Drop gear without an ID");
planner.Equip(customized, GearSlot.Melee, "gw:21");
var sword = customized.Gear[GearSlot.Melee];
Check(3, sword.Traits!.Length, "Short imported trait lists are normalized to three slots");
Check(180, stats.Weapon(customized, GearSlot.Melee).Power, "Reselecting preserves +5% then +20% power");
(sword.Augments[0], sword.Augments[1]) = (sword.Augments[1], sword.Augments[0]);
Check(180, stats.Weapon(customized, GearSlot.Melee).Power, "Combined power is independent of socket order");

customized.Gear[GearSlot.Melee] = new("gw:21", ["g:660", "g:660", "g:660"]);
Check(576, stats.Weapon(customized, GearSlot.Melee).Power, "Three +100% augments add 300% of base power");

var rotation = new BuildDocument { Level = 99 };
planner.Equip(rotation, GearSlot.Ranged, "gw:3");
planner.Equip(rotation, GearSlot.Melee, "gw:9");
rotation.Arts[0] = new("ga:28", 5);
rotation.Arts[1] = new("ga:25", 5);
rotation.Arts[2] = new("ga:78", 1);
rotation.Arts[3] = new("ga:81", 1);
rotation.Arts[4] = new("ga:128", 5);
var scenario = rotation.Scenario;
scenario.CustomDefense = scenario.CustomResistance = 0;
var surge = new ArtAttack(catalog.ArtById["ga:81"], GearSlot.Melee, 1);
var criticalPower = new ActiveStatus(catalog.StatusById[47], 5, CombatSide.Player, decimal.MaxValue);
var earlyBird = new ActiveStatus(catalog.StatusById[56], 2, CombatSide.Player, decimal.MaxValue);
var boosted = calculator.Estimate(rotation, surge, [criticalPower]);
Check(195, boosted.Minimum, "Critical Power leaves normal hits unchanged");
Check(487, boosted.CriticalMinimum, "Critical Power V adds 125 percentage points");
Check(515, boosted.CriticalMaximum, "Critical Power V roll limit");
Check(585, calculator.Estimate(rotation, surge, [criticalPower, earlyBird]).CriticalMinimum, "Early Bird caps Critical Power at VI");
Check(243, calculator.Estimate(rotation, surge, [earlyBird]).CriticalMinimum, "Early Bird alone supplies no Critical Power");
scenario.StartingResource = 2800;
scenario.Steps = [new(0, TimelineAction.Art, "ga:28", GearSlot.Ranged), new(3, TimelineAction.Overdrive)];
var primer = calculator.Run(rotation);
Check(3000, primer[^2].Resource, "Primer grants 200 TP on impact");
Check(false, primer[^1].Invalid, "Primer funds Overdrive");
scenario.StartingResource = 0;
scenario.Steps = [new(0, TimelineAction.Art, "ga:78", GearSlot.Melee), new(2, TimelineAction.Art, "ga:81", GearSlot.Melee)];
var sacrifice = calculator.Run(rotation);
Check(1000, sacrifice[1].Resource, "Blood Sacrifice reports TP at resolution");
Check(292, sacrifice[^1].Damage!.Minimum, "Electric Surge uses the remaining 50% HP");
Check(100, scenario.PlayerHpPercent, "A run leaves the starting HP intact");
scenario.Steps[1] = new(2, TimelineAction.Art, "ga:128", GearSlot.Ranged);
Check(1600, calculator.Run(rotation)[^1].Resource, "Zero Zero awards melee combo TP for each of ten shots");
scenario.Steps = [new(0, TimelineAction.Art, "ga:25", GearSlot.Ranged)];
Check(0, calculator.Run(rotation)[^1].Resource, "Sliding Slinger requires a side attack");
scenario.Position = AttackPosition.Side;
Check(180, calculator.Run(rotation)[^1].Resource, "Six side hits grant 30 TP each");
scenario.Steps.Add(new(22, TimelineAction.Art, "ga:25", GearSlot.Ranged));
Check(510, calculator.Run(rotation)[^1].Resource, "Secondary cooldown gives an additional 25 TP per hit");
scenario.Steps[1] = scenario.Steps[1] with { Time = 16.5m };
Check(360, calculator.Run(rotation)[^1].Resource, "Secondary cooldown has not finished without the skill");
rotation.Skills.Add(new(90, 5));
Check(510, calculator.Run(rotation)[^1].Resource, "Secondary Accelerator V halves the 270-frame secondary cooldown");
rotation.Skills.Clear();
scenario.Steps[1] = scenario.Steps[1] with { Time = 17.5m };
rotation.Gear[GearSlot.Melee] = new("gw:9", ["g:2551"]);
rotation.Gear[GearSlot.Ranged] = new("gw:3", ["g:2551"]);
Check(510, calculator.Run(rotation)[^1].Resource, "Secondary CD Reducers on both weapons combine before rounding");
rotation.Gear[GearSlot.Ranged] = new("gw:3", []);
rotation.Gear[GearSlot.Melee] = new("gw:9", []);
scenario.Steps = [new(0, TimelineAction.Overdrive), new(1, TimelineAction.Art, "ga:25", GearSlot.Ranged)];
scenario.StartingResource = 3000;
Check(6, calculator.Run(rotation)[^1].OverdriveCount, "Last impact reports the updated count");
scenario.Effects = [new(46, 1, CombatSide.Target)];
Check(0, calculator.Run(rotation)[^1].Resource, "Blocked hits award no side TP");
scenario.Effects = [new(28, 6, CombatSide.Target)];
scenario.Steps = [new(0, TimelineAction.ApplyStatus, Status: 28, Side: CombatSide.Target)];
Check(true, calculator.Run(rotation).Single().Detail.Contains("Higher tier"), "Rejected status reports the existing tier");
scenario.Effects.Clear();
rotation.Gear[GearSlot.Melee] = new("gw:9", ["g:2511"]);
rotation.Skills.Add(new(82, 5));
scenario.StartingResource = 0;
scenario.Steps = [new(0, TimelineAction.Art, "ga:25", GearSlot.Ranged)];
Check(380, calculator.Run(rotation)[^1].Resource, "Arts: Gain TP XX applies once even from the other weapon");
scenario.StartingResource = 3000;
scenario.Steps.Insert(0, new(0, TimelineAction.Overdrive));
Check(530, calculator.Run(rotation)[^1].Resource, "TP Overdrive V adds 150 TP per Art during Overdrive");
rotation.Arts[5] = new("ga:29", 1);
scenario.StartingResource = 900;
scenario.Steps = [new(0, TimelineAction.Art, "ga:29", GearSlot.Ranged)];
Check(true, calculator.Run(rotation).Single().Invalid, "An Art cannot fund itself");

var special = new BuildDocument { Level = 99 };
special.Scenario.CustomDefense = special.Scenario.CustomResistance = 0;
special.Scenario.StartingResource = 500;
planner.Equip(special, GearSlot.Melee, "gw:12");
planner.Equip(special, GearSlot.Ranged, "gw:1");
string[] sequence = ["ga:156", "ga:9", "ga:5", "ga:12"];
for (int i = 0; i < sequence.Length; i++)
{
    special.Arts[i] = new(sequence[i], 5);
    special.Scenario.Steps.Add(new(i * 3, TimelineAction.Art, sequence[i], i == 0 ? GearSlot.Melee : GearSlot.Ranged));
}
var exchange = calculator.Run(special);
Check(3000, exchange[1].Resource, "Essence Exchange caps the old HP at maximum TP");
Check(true, exchange[1].Detail.Contains("5%"), "Essence Exchange converts 500 TP to 500 HP");
var grenades = exchange.Where(e => e.Damage is not null).ToArray();
Check(102, grenades[0].Damage!.Minimum, "Power Dive boosts the first grenade");
Check(562, grenades[1].Damage!.Minimum, "Supercharge expires after the first damaging impact");
special.Scenario.Steps =
[
    new(0, TimelineAction.Art, "ga:9", GearSlot.Ranged),
    new(65, TimelineAction.Art, "ga:9", GearSlot.Ranged),
    new(120, TimelineAction.SwitchWeapon, Mount: GearSlot.Melee),
];
var charges = calculator.Run(special).Where(e => e.Label == "Supercharge").ToArray();
Check(30m, charges[1].Time - charges[0].Time, "Power Dive primary duration");
Check(charges[2].Time + 50m, charges[3].Time, "Power Dive secondary adds 20 seconds at tier VI");
special.Scenario.Steps = [new(0, TimelineAction.Art, "ga:156", GearSlot.Melee)];
special.Scenario.PlayerHpPercent = 10;
Check(1000, calculator.Run(special)[1].Resource, "Essence Exchange uses current HP");
var debuffAttack = new ArtAttack(catalog.ArtById["ga:165"], GearSlot.Melee, 1);
var effects = new[] { 16, 28, 11 }.Select(id => new ActiveStatus(catalog.StatusById[id], 1, CombatSide.Target, decimal.MaxValue)).ToArray();
Check(1268, calculator.Estimate(special, debuffAttack, effects).Minimum, "Sky Sunder counts Fatigue and Blaze but excludes Crash");
planner.Equip(special, GearSlot.Melee, "gw:8");
special.Scenario.PlayerHpPercent = 50;
var overwhelm = new ArtAttack(catalog.ArtById["ga:67"], GearSlot.Melee, 1);
Check(162, calculator.Estimate(special, overwhelm, []).Minimum, "Overwhelm scales with current HP");
special.Scenario.PlayerHpPercent = 100;
Check(195, calculator.Estimate(special, overwhelm, []).Minimum, "Overwhelm full HP bonus");

var verification = new BuildDocument { Level = 99 };
var test = verification.Scenario;
test.CustomDefense = test.CustomResistance = 0;
planner.Equip(verification, GearSlot.Melee, "gw:9");
planner.Equip(verification, GearSlot.Ranged, "gw:3");
verification.Skills.Add(new(27, 5));
test.EnemyId = 374;
Check(292, calculator.Estimate(verification, surge, []).Minimum, "Theroid Slayer applies to Tainted Caro");
test.EnemyId = 375;
Check(195, calculator.Estimate(verification, surge, []).Minimum, "Tainted Scintimure shares genus 99 but has a different family");
verification.Skills.Clear();
test.EnemyId = 374;
test.CustomEvasion = 350;
verification.Skills.Add(new(73, 5));
var redZone = calculator.Estimate(verification, surge, [], overdriveCount: 1);
Check(0.40m, redZone.HitChance - calculator.Estimate(verification, surge, []).HitChance, "Red Zone accuracy");
Check(0.70m, redZone.CriticalChance, "Red Zone critical rating");
verification.Skills.Clear();
var defending = new ActiveStatus(catalog.StatusById[50], 1, CombatSide.Target, decimal.MaxValue);
var reduced = calculator.Estimate(verification, surge, [defending]);
Check(97, reduced.Minimum, "Defending halves the integer damage roll");
Check(103, reduced.Maximum, "Defending upper roll");
var shadow = new ActiveStatus(catalog.StatusById[55], 1, CombatSide.Player, decimal.MaxValue);
Check(195, calculator.Estimate(verification, surge, [shadow]).Minimum, "Shadowrunner excludes frontal damage");
test.Position = AttackPosition.Rear;
Check(292, calculator.Estimate(verification, surge, [shadow]).Minimum, "Shadowrunner adds rear damage");
test.Position = AttackPosition.Front;
test.Effects = [new(3, 1, CombatSide.Target)];
test.Steps = [new(0, TimelineAction.ApplyStatus, Status: 1, Side: CombatSide.Target),
    new(1, TimelineAction.ApplyStatus, Status: 7, Side: CombatSide.Target),
    new(2, TimelineAction.ApplyStatus, Status: 7, Side: CombatSide.Target)];
var priorities = calculator.Run(verification);
Check(true, priorities[0].Detail.Contains("priority"), "Topple prevents Stagger");
Check(true, priorities[2].Detail.Contains("15%"), "Bind replaces Topple and can promote on reapplication");
test.Effects.Clear();
verification.Arts[0] = new("ga:25", 5);
verification.Arts[1] = new("ga:26", 5);
verification.Arts[2] = new("ga:28", 5);
verification.Skills.Add(new(12, 5));
test.StartingResource = 0;
test.Steps = [new(0, TimelineAction.Art, "ga:25", GearSlot.Ranged)];
Check(60, calculator.Run(verification)[^1].Resource, "Third Eye grants TP once for a ranged Art");
test.Effects = [new(56, 1, CombatSide.Player)];
Check(120, calculator.Run(verification)[^1].Resource, "An active aura doubles Third Eye");
test.Effects.Clear();
verification.Skills.Clear();
verification.Skills.AddRange([new(24, 5), new(40, 5)]);
verification.Gear[GearSlot.Melee] = new("gw:9", ["g:2531"]);
test.StartingResource = 3000;
test.PlayerHpPercent = 10;
test.Steps = [new(0, TimelineAction.Art, "ga:26", GearSlot.Ranged)];
Check(true, calculator.Run(verification)[0].Detail.Contains("62%"), "Healing Aura, Lifeline and Arts HP recovery stack");
verification.Skills.Clear();
verification.Skills.AddRange([new(42, 5), new(66, 5), new(76, 5)]);
verification.Gear[GearSlot.Melee] = new("gw:9", ["g:2431"]);
test.Steps = [new(0, TimelineAction.Overdrive), new(1, TimelineAction.Art, "ga:28", GearSlot.Ranged)];
var activation = calculator.Run(verification);
Check(500, activation[0].Resource, "Grand Procession after activation cost");
Check(12, activation[0].OverdriveCount, "Phantom Counter");
Check(true, activation[0].Detail.Contains("35 s"), "Hellhound duration");
Check(15, activation[^1].OverdriveCount, "Overdrive Green Bonus on Primer");
planner.Equip(verification, GearSlot.Melee, "gw:11");
var smooth = calculator.Estimate(verification, new ArtAttack(catalog.ArtById["ga:152"], GearSlot.Melee, 1), []);
Check(true, smooth.Detail!.Contains("509–511 HP normal, 636–638 HP critical"), "Smooth Recovery healing rolls");

skellOverdrive.FrameAugments = ["s:2301", "s:2301", "s:2301"];
skellOverdrive.Scenario.Steps = [new(0, TimelineAction.Overdrive)];
var extended = calculator.Run(skellOverdrive);
Check(41m, extended[^1].Time, "Stacked EXTEND guarantees phase three");
Check(true, extended[0].Detail.Contains("60% for +13 s"), "Conditional Skell phase chance");
debuffs.Gear[GearSlot.ShoulderRight] = new("sw:1124", []);
debuffs.Scenario.AuxEnergy = 1;
debuffs.Scenario.StartingFuel = 60;
debuffs.Scenario.Steps = [new(0, TimelineAction.Art, "sa:61", GearSlot.ShoulderRight),
    new(19.8m, TimelineAction.Art, "sa:61", GearSlot.ShoulderRight, QuickCooldown: true)];
var quickPulse = calculator.Run(debuffs);
Check(0m, quickPulse[^1].AuxEnergy, "A Skell needs one aux unit for the last 0.2 seconds");
Check(0, quickPulse[^1].Fuel, "Quick Cooldown allowed the second cast");
planner.Equip(debuffs, GearSlot.ShoulderRight, "sw:709");
var missiles = calculator.AvailableArts(debuffs).Single(a => a.Art.Id == "sa:49");
Check(6, calculator.Estimate(debuffs, missiles, []).Hits, "Mounted missile magazine replaces ShotNum");
planner.Equip(debuffs, GearSlot.ArmRight, "sw:2204");
var minigun = calculator.AvailableArts(debuffs).Single(a => a.Art.Id == "sa:106" && a.Slot == GearSlot.ArmRight);
Check(6, calculator.Estimate(debuffs, minigun, []).Hits, "Minigun includes its magazine trait");

debuffs.Scenario.EnemyId = 3;
debuffs.Scenario.CustomDefense = debuffs.Scenario.CustomResistance = 0;
var plainMissiles = calculator.Estimate(debuffs, missiles, []);
debuffs.Gear[GearSlot.ShoulderRight] = new("sw:709", ["s:1515"]);
var slayerMissiles = calculator.Estimate(debuffs, missiles, []);
Check(true, slayerMissiles.Minimum > plainMissiles.Minimum, "Skell Mechanoid Slayer applies to Vita");
Check(true, slayerMissiles.Modifiers.Any(m => m.Value == "+40% damage"), "Skell Slayer XX amount");

var mechanics = new BuildDocument { Level = 99 };
var battle = mechanics.Scenario;
battle.EnemyId = 374;
battle.CustomDefense = battle.CustomResistance = 0;
planner.Equip(mechanics, GearSlot.Melee, "gw:9");
planner.Equip(mechanics, GearSlot.Ranged, "gw:3");
mechanics.Skills.Add(new(74, 5));
foreach (var (hp, chance) in new[] { (51, 0.30m), (50, 0.60m), (26, 0.60m), (25, 0.90m) })
{
    battle.PlayerHpPercent = hp;
    Check(chance, calculator.Estimate(mechanics, surge, []).CriticalChance, $"Crisis Catalyst at {hp}% HP");
}
battle.PlayerHpPercent = 100;
mechanics.Skills.Clear();
mechanics.Skills.AddRange([new(13, 5), new(21, 5), new(68, 5)]);
Check(0.40m, calculator.Estimate(mechanics, surge, []).CriticalChance, "Master Edge on an Art with zero shots");
Check(0.90m, calculator.Estimate(mechanics, surge, [], previousCombo: 81).CriticalChance, "CQC Master stacks with Master Edge");
Check(1m, calculator.Estimate(mechanics, surge, [effects[1]]).CriticalChance, "Heatseeker caps critical chance against Blaze");
mechanics.Skills.Clear();
mechanics.Gear[GearSlot.Melee] = new("gw:3206", ["g:1263", "g:1283"]);
Check(0.33m, calculator.Estimate(mechanics, surge, []).CriticalChance, "Ordinary and Theroid critical chance stack");
battle.EnemyId = 375;
Check(0.31m, calculator.Estimate(mechanics, surge, []).CriticalChance, "Family criticals exclude other families");
battle.EnemyId = 374;
mechanics.Gear[GearSlot.Melee] = new("gw:9", []);
mechanics.Arts[0] = new("ga:25", 5);
mechanics.Arts[1] = new("ga:28", 1);
mechanics.Arts[2] = new("ga:26", 1);
mechanics.Arts[3] = new("ga:74", 1);
mechanics.Arts[4] = new("ga:129", 1);
battle.Effects = [new(66, 1, CombatSide.Player)];
battle.Steps = [new(0, TimelineAction.Art, "ga:25", GearSlot.Ranged),
    new(16.5m, TimelineAction.Art, "ga:25", GearSlot.Ranged)];
Check(true, calculator.Run(mechanics).Any(e => e.Detail == "Secondary cooldown."), "Gunforce doubles secondary charge speed");
battle.Steps[1] = battle.Steps[1] with { Time = 11.99m };
Check(true, calculator.Run(mechanics)[^1].Invalid, "Gunforce leaves primary cooldown unchanged");
battle.Effects.Clear();
battle.Steps = [new(0, TimelineAction.Art, "ga:129", GearSlot.Ranged, AssumeDebuffLands: true)];
var stun = calculator.Run(mechanics).Single(e => e.Label == "Stun");
Check(34m / CombatCalculator.FramesPerSecond, stun.Time, "Sky High only applies Stun on the final frame");
battle.Steps = [new(0, TimelineAction.Art, "ga:74", GearSlot.Melee, AssumeDebuffLands: true)];
Check(2, calculator.Run(mechanics).Count(e => e.Label == "Fatigue"), "Side Slash applies on both frames");
mechanics.Gear[GearSlot.Melee] = new("gw:3206", ["g:1423", "g:1423"]);
mechanics.Skills.Add(new(61, 5));
battle.Steps = [new(0, TimelineAction.Art, "ga:28", GearSlot.Ranged), new(40, TimelineAction.SwitchWeapon, Mount: GearSlot.Melee)];
var powerTimes = calculator.Run(mechanics).Where(e => e.Label == "Critical Power").ToArray();
Check(32m, powerTimes[1].Time - powerTimes[0].Time, "Buff Extender and two Critical Power extensions add seconds");
mechanics.Gear[GearSlot.Melee] = new("gw:9", []);
mechanics.Gear[GearSlot.Head] = new("ga:10", ["g:2389"]);
mechanics.Skills.Clear();
mechanics.Skills.Add(new(66, 5));
battle.PlayerHpPercent = 20;
battle.Steps = [new(0, TimelineAction.Overdrive), new(1, TimelineAction.Art, "ga:26", GearSlot.Ranged),
    new(4, TimelineAction.Art, "ga:74", GearSlot.Melee, AssumeDebuffLands: true),
    new(40, TimelineAction.SwitchWeapon, Mount: GearSlot.Melee)];
var purple = calculator.Run(mechanics);
var fatigue = purple.Where(e => e.Label == "Fatigue").ToArray();
Check(25m, fatigue[^1].Time - fatigue[^2].Time, "Aura into a purple Art extends base debuff life by 25%");
Check(10, purple[^1].Resource, "Two purple hits read counts zero and one");
battle.Steps[2] = new(4, TimelineAction.Art, "ga:28", GearSlot.Ranged);
Check(true, calculator.Run(mechanics).Any(e => e.Detail.Contains("Overdrive recovery · HP remaining 29%")),
    "Aura into self-targeted support restores 999 of 10000 HP after float truncation");

build.Scenario.Effects.Clear();
build.Scenario.Steps = [new(0, TimelineAction.Art, flame.Id, GearSlot.Ranged, AssumeDebuffLands: true)];
build.Skills.Add(new(3, 5));
build.Gear[GearSlot.Melee] = new("gw:3206", ["g:2714"]);
var extendedBlaze = calculator.Run(build).Where(e => e.Label == "Blaze" && e.Damage is not null).ToArray();
Check(6, extendedBlaze.Length, "Three extra seconds add a Blaze tick");
Check(34, extendedBlaze[0].Damage!.Minimum, "Flame Trigger scales the triggering hit before tier damage");

battle.Effects = [new(54, 1, CombatSide.Player, 4)];
battle.Steps = [new(5, TimelineAction.SwitchWeapon, Mount: GearSlot.Melee)];
var healing = calculator.Run(mechanics).Where(e => e.Detail.StartsWith("Recovered")).ToArray();
Check(2, healing.Length, "Defensive Stance regenerates every two seconds through expiration");
Check(true, healing[^1].Detail.Contains("28%"), "Two 4% regeneration ticks update HP");
battle.Effects.Clear();
battle.PlayerHpPercent = 100;
battle.Steps = [new(0, TimelineAction.Overdrive), new(1, TimelineAction.Art, "ga:25", GearSlot.Ranged),
    new(4, TimelineAction.Art, "ga:74", GearSlot.Melee, AssumeDebuffLands: true)];
var connected = calculator.Run(mechanics);
Check(8, connected[^1].OverdriveCount, "Purple connects after a ranged Art");
battle.Steps[1] = new(1, TimelineAction.Art, "ga:28", GearSlot.Ranged);
Check(4, calculator.Run(mechanics)[^1].OverdriveCount, "Green doubles each following purple hit");
mechanics.Skills.Add(new(42, 5));
battle.Steps = [new(0, TimelineAction.Overdrive), new(1, TimelineAction.Art, "ga:28", GearSlot.Ranged),
    new(21, TimelineAction.Art, "ga:28", GearSlot.Ranged)];
Check(true, calculator.Run(mechanics).Any(e => e.Time == 21 && e.Detail == "Primary cooldown."),
    "Overdrive loses excess charge at each stage boundary");
battle.Steps[2] = battle.Steps[2] with { Time = 21.04m };
Check(true, calculator.Run(mechanics).Any(e => e.Detail == "Secondary cooldown."),
    "Secondary becomes ready after 601 frames");
battle.Steps[2] = battle.Steps[2] with { Time = 29.61m };
Check(true, calculator.Run(mechanics).Any(e => e.Detail == "Secondary cooldown."),
    "The final tertiary frame is still pending");
battle.Steps[2] = battle.Steps[2] with { Time = 29.64m };
Check(true, calculator.Run(mechanics).Any(e => e.Detail == "Tertiary cooldown."),
    "Tertiary becomes ready after 859 frames");

Console.WriteLine("Combat and catalog checks passed.");

static void Check<T>(T expected, T actual, string name)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException($"{name}. Expected {expected}, received {actual}.");
    }
}
