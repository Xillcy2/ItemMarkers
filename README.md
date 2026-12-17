# Item Markers for Meitou (4.3.2)

A read-only C# code mod for **the newest Meitou** (built and tested on 0.33.0; net11.0; older versions are not supported). Markers show with both UI themes, the classic one and Meitou's own (since 4.1.0). Blueprints show what they teach (since 4.2.0).
What players see and every setting: `README.txt`. Design and checks: `Kenshi Modding/MeitouClient Notes/item-markers-v4/spec.md`.

## How it works

- `ItemCellHook.cs` adds a Harmony postfix to `Meitou.Game.Ui.ItemCells.AddItemCell`, which draws every item cell (inventory, loot, trade, storage,
  containers, furnaces, benches). It inserts background marks after the cell's own background and the others after its icon.
- The item comes from the tooltip entry the game stored for that cell **in the same call**. Two storage windows reuse the same cell names, so
  never read that entry later. `GameAccess.cs` holds every private game member used, compiled once. A missing one turns the mod off with one log line.
- `ItemMarkerOverlay.cs` decides what to mark (a blueprint's kind: the most numerous kind its research unlocks, read once at start), `MarkerArt.cs` lays out the pictures and `RecordTypes.cs` reads type names in grade profiles.
- Blueprint kinds follow the game's own blueprint papers (`Meitou.Data` `GameDatabase.AddGearBlueprints`, `ItemFactory.Blueprint`): every armour
  piece has its own blueprint on green paper, every crossbow and backpack on yellow paper, and every other research on blue paper unless its
  `blueprint item` names another. So armour is the only green kind, and a backpack is its own kind, not armour.
- Since 4.3.0 colour = family (weapons, armour, gear, robotics, buildings, supplies), shape = kind (15 icons). Buildings split by the game's
  build-menu `building category` of what they unlock, supplies by `item function`. The colour is only the frame and icon: a test build that covered
  the whole paper in the family colour stopped looking like a blueprint (owner review), so the game's paper always shows.
- `WarmUp` runs the marking once while the game loads. Without it, the first item window paused for about 40 ms.
- **Keep for NUE:** the private method `AfterAddItemCell(object, List<UiControl>, string, UiRect, UiRect?)` and the control name prefix
  `ItemMarkers:item-markers:`. NUE 1.x finds both by name, and adds our marks after its icons. `KeepOrder` then moves the backgrounds back under them.
- **NUE 2.0 (since 4.3.1):** NUE draws the inventory, trade and storage windows itself (`Nue.Unified.NativeInventory.PaintCells`) and skips
  controls it does not know. `NueHook.cs` patches it when its assembly loads (it loads after us): its one `name.EndsWith("-icon")` test also
  accepts our prefix, so it draws our marks in list order through the game's `DrawItemIcon`, and a prefix there paints ours with the theme's
  painters (`ThemeHook.PaintOurs`). If NUE changes that method, one log line says so and only NUE's windows lose the marks.
- **NUE 2.0 layouts (since 4.3.2):** before drawing, NUE lays out each window in a postfix on `ScreenRouter.AddFaithfulContent`
  (`EquipmentLayout.Dock`). For trade (both sides), loot, storage, animals and the equipment and limb columns it keeps only controls named like
  the game's cells (`trade-item-`, `machine-item-`, `inventory-item-`), which deleted ours; only the plain inventory grid kept them. `NueHook`
  adds two postfixes to that method, one before every other mod's (`Priority.First`) and one after (`Priority.Last`): the first notes our marks,
  the last puts back the ones a layout removed, beside their cell (`NueHook.Restore`). The anchor keeps the cell's old rectangle, so `Follow`
  then moves them to where NUE put the cell.
- **Manifest `apiVersion` 9, not 10 (since 4.3.2):** the Meitou launcher 1.26.2 has API 9 as its newest and lists API 10 mods as "Will not load"
  although the game (0.33.0, API 1 to 10) loads them (MeitouClient issue 2797). The game reads `apiVersion` only for that range check, and
  `"gameVersion": ">=0.33.0"` still keeps older games out. Set it back to the newest API once a launcher release knows API 10.

## Art

`python3 tools/make_atlas.py` draws everything and writes `ItemMarkers_Atlas.png` and `Atlas.cs` together. Rebuild afterwards: the mod checks the
picture's SHA-256 and draws plain frames if it does not match. There are separate sets for 720p, 1080p and 1440p and up. Backgrounds are white,
tinted with one colour each. The art is our own; none comes from another mod or game.

## Custom grades

Put UTF-8 `.json` profiles in `grades/` beside `ItemMarkers.dll`, then restart Meitou. Start from `example.json.disabled`. Limits: 64 files, 64 KiB
per file, 512 rules. Conditions are exact ids or types, all of them must match, and at least one is required. A bad file is skipped whole. Higher
priority wins, then file name order, then rule order.

## Build, check, install

    ../_sdk/dotnet11/dotnet.exe build ItemMarkers.csproj -c Release
    ../_sdk/dotnet11/dotnet.exe build tests/ItemMarkers.Checks.csproj -c Release
    ../_sdk/dotnet11/dotnet.exe tests/bin/Release/net11.0/ItemMarkers.Checks.dll

The first command fills `dist/ItemMarkers/` with the whole package, source files included. `-p:GameDir=<folder holding MeitouClient.dll>` builds against
another game. The checks cover rules, art (shapes measured without colour at 720p, stretching, every mix of settings) and the real game classes.

`bash tools/install.sh` replaces the whole installed folder with `dist/ItemMarkers/`, after backing it up. It leaves `mods.cfg`, the trust list
and the Workshop alone. Start Meitou with `ITEMMARKERS_PROFILE=1` to log the hook's average and longest times.
