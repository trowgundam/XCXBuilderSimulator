# XCX Build Simulator

A local build planner for Xenoblade Chronicles X: Definitive Edition 2.0.0. Run it with the .NET 10 SDK.

```sh
dotnet run --project Web
```

Open the URL printed by the dev server. The simulator assumes all classes, weapon masteries, and unlocks are available. The browser saves each named build. The saved-build picker shows each build's level, class, weapon types, and Skell. **Manage builds** lists every saved build and has controls for creating a build and downloading a library backup. Each row has buttons to duplicate, export, or delete that build. You can undo the last deletion until the page reloads.

The export button opens options to download that build as JSON or copy a compressed base64 code. **Import build** accepts either format and can also restore a library backup. Imports add builds to the library and give any duplicate names a numbered suffix.

Select an equipment slot to see its stats, traits, and augments alongside the live build totals. Confirming the current item or frame preserves its customizations. You can plan with higher-level ground gear. A count next to **Data & rules** flags over-level gear and unavailable Arts. Open it for build-specific calculation coverage. **Undo** restores the last equipment, trait, socket or frame change until you switch builds or reload.

Select the level next to **Max level** to filter by your character’s current level. Equipment and augment pickers remember searches and filters during the session. **Compare equipped** previews stat changes against the current gear, including its customized traits and augments.

Under **Manage builds**, use **Compare** to run two builds with the active build’s target, combat mode and timeline. Shared Arts use primary cooldown. In **Combat lab**, duplicate a step to repeat it one second later. Steps display in time order. DPS uses the time from zero through the final event. Missing expected damage, including damage-over-time snapshots, leaves damage and DPS blank. Expand the results notes for resources and calculation limits.

Use **−** and **+** to plan battle trait upgrades. All traits on an item share its upgrade budget. The minus button undoes planned upgrades down to the original rank. Augment sockets are separate.

For random equipment, **Choose drop traits** sets the original traits in drop order. Choose the ranks the item had when it dropped, then apply upgrades. **Change drop** starts a different roll and resets its upgrades. Until a roll is selected, calculations use the stock traits, if any.

In the Arts menu, hover or focus an icon to preview the Art, or click an icon in the list to equip or remove it. Drag an equipped ground Art to another slot or focus it and use Shift with the left or right arrow key. Dropping on an occupied slot swaps the Arts. Removing an Art leaves its slot empty. Use the arrow keys to move through focused menu rows. In a picker, press Down from the search field to move to the results, Enter on the highlighted result to confirm, or Escape to close the picker.

The Skills tab shows equipped slots above rows of class skill icons. Click an icon in the list to equip or remove it. Hover or focus an icon to see its effect and acquisition rank. The details panel lets you change a skill's equipped rank or compare effects across ranks. Use the red × on an equipped Art or skill to remove it from its slot. Catalog pickers scroll continuously and provide filters for the data available in each list.

Skell gear has separate Weapons, Armor, and Frame augments tabs. Each position in the Weapons tab's Art palette belongs to a weapon mount. Select an Art to inspect its mount. Clear any conflicting mounts before equipping a weapon that needs more than one slot. Frames with fixed loadouts allow augment changes in their available sockets.

`Shared` contains the catalog, build format, stat calculations, and combat timeline. A desktop app can use the same assembly without a browser or Blazor reference. `Web` handles editing and browser storage.

## CI and deployment

GitHub Actions checks pull requests and pushes to `main`. After the whitespace check, the Release build, combat regression tests, and NuGet vulnerability audit run in parallel. Markdown-only changes stop after the whitespace check. Download the static site as the `xcx-site` artifact from a successful build.

1. In the repository's **Settings**, open **Pages** and set **Source** to **GitHub Actions**. [GitHub Pages setup](https://docs.github.com/en/pages/getting-started-with-github-pages/using-custom-workflows-with-github-pages)
2. Open **Actions**, choose **CI and Pages**, and select **Run workflow**. Run it on `main` with **Publish the validated build to GitHub Pages** checked.
3. Open the URL on the deployment job. The workflow sets Blazor's base URL to the configured Pages path.

To deploy automatically after successful pushes to `main`, set the repository Actions variable `DEPLOY_TO_GITHUB_PAGES` to `true`. Deployment uses the static artifact from the same run and waits for all three validation jobs.

## Catalog

The checked-in catalog comes from the 2.0.0 cartridge. Regenerate it from the local BDAT export and the matching resource archive. The importer reads `common` and `common_ms` from the same export. It makes no network requests.

```sh
python tools/project_appendages.py \
  "Non-Git Resources/path/to/export" \
  "Non-Git Resources/path/to/sts.arh" \
  "Non-Git Resources/appendages.json"
python tools/import_catalog.py \
  --tables "Non-Git Resources/path/to/export" \
  --appendages "Non-Git Resources/appendages.json"
```

The appendage projector uses the system xxHash library and `zstd` to read the archive. Keep game files, keys, and raw exports in `Non-Git Resources/`. Appendage selectors use the resource IDs because the game supplies a generic appendage label. The data includes multiple internal variants with the same display name. IDs distinguish them.

The drop editor combines gold and silver item sources with the count and trait tables. It checks possible rolls, not their likelihood or whether a particular enemy drops the item. The 2.0.0 executable selects the pools at `0x856d0`, rolls trait counts at `0x873f0` and excludes previously selected IDs at `0x874f0`. For upgrades it adds each counter to its original trait ID at `0x33ebe0`, totals the counters at `0x33ec30` and checks the current rank’s recipe at `0x53fb20`.

Older builds record only final trait IDs. The importer prefers matching stock traits, then a valid roll requiring the fewest upgrades. Invalid replacements revert to the original traits. A random item with no matching roll returns to its stock state.

The game’s shop tables identify which variants can be installed in each socket. Variants with no shop classification still appear as innate traits when equipment references them. Existing saves preserve installed variants whose socket category is unresolved.

## Game icons

The PNG atlases live in `Web/wwwroot/game-icons/atlases/` and are served under `game-icons/atlases/`. The web build embeds the sprite index. Entries without a mapped sprite use the built-in symbols.

The character plate, menu rail, rings, Skell mark, and skill-slot placeholders in `Web/wwwroot/menu-art/` are converted Definitive Edition menu textures.

The converter uses xc3_tex and Pillow. It reads the extracted `.wilay` archives and named common BDAT tables from `Non-Git Resources/`. Rebuild or publish after regenerating the PNGs and sprite index. [xc3_tex download](https://github.com/ScanMountGoat/xc3_lib/releases/tag/v0.22.0)

```sh
python tools/export_icons.py /path/to/xc3_tex \
  "Non-Git Resources/path/to/icon-archives" \
  "Non-Git Resources/path/to/export/common" \
  Web/wwwroot/game-icons
```

## Calculation coverage

Equipment pickers can filter by weapon type, attribute, and level. Search also matches effect descriptions. The preview shows each effect separately from its calculation coverage.

The stat sheet uses the executable’s level and class rounding and its separate equipment and skill caps for supported stats. Skell frame HP and armor appendage HP are separate values.

Ground damage estimates use the executable’s attack and accuracy inputs, weapon stability, hit and critical rolls, defense, resistance, appendage hardness, and damage cap. The Art-specific cooldown table controls post-cap bonuses. The modifiers list shows how supported skills, augments, statuses, and Overdrive affect the selected hit. Expected damage samples the verified roll distributions and appears when the required inputs are available. Calculation notes still list excluded effects such as Crush.GP, but unrelated resource rewards and defensive bonuses leave Art and timeline damage estimates available. Unresolved damage modifiers still block expected damage and DPS.

The timeline assumes eligible hits land for resource gains and ground Overdrive. An Art must be affordable before its activation bonuses apply. Arts: Gain TP, Arts.GP and TP Overdrive trigger once per use. Primer and supported positional, combo, Bind and aura bonuses grant resources on impact. The timeline omits uncertain critical-hit, morale and targeting bonuses and does not simulate allies. Blood Sacrifice spends half the current HP, rounded down, and subsequent damage estimates use the remaining HP. Essence Exchange swaps current HP and TP up to each maximum. Starting HP is estimated from the configured percentage and stat sheet.

Critical Power adds damage on critical hits. Early Bird raises its effective tier up to VI. Overwhelm scales with remaining HP. Black Bane and Sky Sunder count eligible target debuffs. Slayer and family-specific critical bonuses check the enemy’s family. Critical chance includes Master Edge, CQC Master, Heatseeker and both HP thresholds for Crisis Catalyst. Master Edge checks whether the Art has zero shots, which also includes some ranged Arts. Enemies in the same genus can belong to different families. Shadowrunner checks rear position and Astrolibrium checks the damage attribute. Incoming damage modifiers such as Defending apply to the integer roll before the damage cap.

The timeline consumes Supercharge on the first eligible impact, including healing and Blood Sacrifice. Shots grouped into one impact share that bonus. The exact removal timing for multi-hit Arts still needs in-game confirmation.

Matching weapon power, stability, fuel and recast bonuses combine before rounding. Secondary Accelerator and Secondary CD Reducer shorten the secondary and tertiary charges. Quick Cooldown restores one second per Aux Energy unit on foot and half a second in a Skell. Costs round up after conversion. Cooldowns advance in 30 Hz steps from the cast. A completed stage discards any excess progress on its final update. Gunforce and similar effects increase the secondary and tertiary rates. Actual frame pacing and floating-point accumulation can shift boundary cases. Mounted Skell weapons supply their own GP per hit and magazine size for projectile Arts. Custom.WP-SPEED and Custom.WP-FUEL modify that weapon’s cooldown and fuel cost in the timeline. Where the Art has a status cooldown bonus, charging it raises the tier up to VI and adds the listed bonus in seconds. You choose whether enemy debuffs land. Blaze and Shock use the triggering normal-hit damage range, and each tick checks the target’s current resistance and Conduction Rise.

Healing estimates report normal and critical ranges before recipient modifiers or overhealing. They do not assume the caster receives the heal. The timeline applies personal recovery from Arts augments, Healing Aura, Lifeline and periodic regeneration such as Defensive Stance. Sprint-dependent recovery and recharge are excluded. Third Eye and Yamato Spirit double their TP bonus during an aura.

The timeline checks the Art’s final-hit flag before applying a status on each explicit hit frame. Buff Extender and status-specific extensions add seconds. Flame Trigger increases the damage used to calculate Blaze ticks. Status replacement checks group priority and tier. Reapplying the same status preserves the longer remaining duration. The timeline reports the 15% equal-tier promotion chance below tier VI and keeps the existing tier. Untimed damage effects tick only through the simulated events.

Ground Overdrive applies activation bonuses after spending TP. Red Zone affects accuracy and critical chance. Green and blue count bonuses apply on the corresponding Arts. A purple hit uses the count before that hit for its TP gain. Following a blue Art with a purple Art extends base debuff duration by 25%. Following it with a self-targeted green Art restores 10% of maximum HP with game rounding. The activation shockwave is excluded.

With Draw.OPENING-DMG equipped, Skell estimates show opening body damage per normal and critical hit alongside the regular ranges. Multi-hit totals assume every hit lands with the indicated hit type. The timeline’s **Opening attack** option defaults to on. The executable checks an opening flag at `0x7699c` and adds the type 19 bonus at `0x7e13c`. The timeline assumes the first valid direct-damage Art receives that flag on every hit. Setup actions, rejected casts and non-damaging Arts leave it available. The exact in-game flag lifetime remains unverified.

Skell Overdrive uses the frame’s effect rows and the executable’s guaranteed phase durations, zero fuel use, cooldown, accuracy, critical chance, and outgoing attack and damage bonuses. Overdrive.EXTEND increases each continuation chance. The timeline includes guaranteed phases, lists conditional rolls in order and deducts GP at the guaranteed end. It omits battle-specific continuation bonuses, random outcomes, automatic cockpit triggers, attacks against the player, reflected damage and some conditional effects. Combat results identify omitted effects where applicable.

Run the calculator’s regression checks with `dotnet run --project tools/CombatChecks`.
