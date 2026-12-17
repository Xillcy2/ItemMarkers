using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using ItemMarkers;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Ui;
using Meitou.Game.Host;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Trading;

/// <summary>
/// The settings page, the rules and the cell hook against the real game: its settings group, its item details, its own AddItemCell with the real
/// patch on it, and NUE's lookup and calls. The interface is a real one that never started (no window, no world).
/// </summary>
static class HookChecks
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static int checks;

    static void Check(bool condition, string message)
    {
        checks++;
        if (!condition) throw new InvalidOperationException(message);
    }

    static ItemMarkerSettings settings = new();
    static readonly List<string> errors = [];
    static object ui = null!, cells = null!;
    static Type tipType = null!;

    public static int Run()
    {
        var missing = GameAccess.Missing();
        Check(missing.Count == 0, $"not found in this game: {string.Join(", ", missing)}");
        Check(GameAccess.AddInventoryContent is not null, "ScreenRouter.AddInventoryContent not found");
        NueLookup();
        Order();
        Start();
        var harmony = new Harmony("itemmarkers.check");
        try
        {
            Check(ItemCellHook.Install(harmony, Overlay(), errors.Add, _ => { }), "both patches applied");
            var patched = harmony.GetPatchedMethods().Select(m => m.Name).Order().ToList();
            Check(patched.SequenceEqual(["AddInventoryContent", "AddItemCell"]), $"patched: {string.Join(", ", patched)}");
            Check(ThemeHook.Install(harmony, errors.Add) is null, "the Meitou theme's item windows patched");
            Check(Harmony.GetPatchInfo(AccessTools.Method(AccessTools.TypeByName("Meitou.Game.Ui.Hud.MeitouInventoryWindows"), "DrawScreen")) is { } screen
                && screen.Prefixes.Count == 1 && screen.Transpilers.Count == 1, "DrawScreen has our prefix and transpiler");
            Theme();
            ItemCellHook.WarmUp();
            RealCells();
            Rules();
            Nue();
            Settings();
            AfterAnError();
            Nue2(harmony);   // last: once NUE 2 is hooked, marked cells also carry an anchor
        }
        finally { harmony.UnpatchAll("itemmarkers.check"); }
        Check(errors.Count == 1, $"one line for the error made on purpose, the hook reported: {string.Join(" | ", errors)}");
        return checks;
    }

    /// <summary>Our controls (any type) go to our painter in the Meitou theme; the game's own controls keep its rule.</summary>
    static void Theme()
    {
        UiControl Control(string name, string type) => new(name, type, new(0, 0, 10, 10), "", "", "", true, new Dictionary<string, string>(), default);
        foreach (var type in (string[])["ImageBox", "Widget", "TextBox"])
            Check(ThemeHook.IsIcon(Control(ItemCellHook.NamePrefix + "inv-1:grade-outline", type)), $"our {type} is drawn by the theme hook");
        Check(ThemeHook.IsIcon(Control("inventory-item-3-icon", "ImageBox")), "the game's icon is still an icon");
        Check(!ThemeHook.IsIcon(Control("inventory-item-3-label", "ImageBox")), "another game image is still skipped as before");
        Check(!ThemeHook.IsIcon(Control("inventory-item-3-icon", "Widget")), "the game's rule for non-images is unchanged");
    }

    /// <summary>NUE 2.0 paints item windows itself: our patch must apply to the real NUE DLL (its one "-icon" test) and to DrawItemIcon.</summary>
    static void Nue2(Harmony harmony)
    {
        string dll = Environment.GetEnvironmentVariable("NUE_DLL") ?? @"E:\SteamLibrary\steamapps\common\Kenshi\mods\NUE (Native UI Enhancement)\Nue.Unified.dll";
        if (!File.Exists(dll)) { Console.WriteLine($"NUE 2 check skipped: no {dll}"); return; }
        var logged = new List<string>();
        NueHook.Install(harmony, logged.Add, errors.Add);
        var nue = System.Reflection.Assembly.LoadFrom(dll);
        Check(logged.Any(l => l.StartsWith("NUE 2 found", StringComparison.Ordinal)), $"NUE 2 patched when it loads: {string.Join(" | ", logged)} {string.Join(" | ", errors)}");
        var paint = AccessTools.Method(nue.GetType("Nue.Unified.NativeInventory"), "PaintCells");
        Check(Harmony.GetPatchInfo(paint) is { } p && p.Prefixes.Count == 1 && p.Transpilers.Count == 1, "NUE's PaintCells has our prefix and transpiler");
        var icon = AccessTools.Method(AccessTools.TypeByName("Meitou.Game.Ui.Hud.MeitouInventoryWindows"), "DrawItemIcon");
        Check(Harmony.GetPatchInfo(icon) is { } q && q.Prefixes.Count == 1, "DrawItemIcon has our prefix");
        var instructions = PatchProcessor.GetCurrentInstructions(paint);
        Check(instructions.Count(i => i.operand is System.Reflection.MethodInfo m && m.Name == "IconOrOurs") == 1, "NUE's \"-icon\" test now accepts our marks");
        // NUE moves and halves the cell; our mark follows it, the game's controls are left alone.
        UiControl C(string name, UiRect r, UiRect? clip = null) => new(name, "ImageBox", r, "", "", "", true, new Dictionary<string, string>(), default) { Clip = clip };
        string cell = "inventory-item-7-2", ours = ItemCellHook.NamePrefix + cell + ":";
        var moved = NueHook.Follow([C(cell + "-background", new(500, 300, 20, 20), new(400, 200, 300, 300)), C(ours + NueHook.AnchorName, new(100, 100, 40, 40)),
            C(ours + "grade-outline", new(110, 120, 20, 10)), C(cell + "-icon", new(500, 300, 20, 20))]);
        Check(moved[2].Bounds == new UiRect(505, 310, 10, 5) && moved[2].Clip == new UiRect(400, 200, 300, 300), $"a mark follows its cell: {moved[2].Bounds}");
        Check(moved[0].Bounds == new UiRect(500, 300, 20, 20) && moved[3].Bounds == new UiRect(500, 300, 20, 20), "the game's controls are unchanged");
        IReadOnlyList<UiControl> still = [C(cell + "-background", new(100, 100, 40, 40)), C(ours + NueHook.AnchorName, new(100, 100, 40, 40)), C(ours + "x", new(1, 2, 3, 4))];
        Check(ReferenceEquals(NueHook.Follow(still), still), "nothing moved: the same list");
        Check(logged.Any(l => l.Contains("trade, loot and storage", StringComparison.Ordinal)), $"NUE's layouts keep our marks: {string.Join(" | ", logged)}");
        Check(Harmony.GetPatchInfo(NueHook.FaithfulContent!) is { } f && f.Postfixes.Count == 2
            && f.Postfixes.Any(x => x.PatchMethod.Name == "Remember" && x.priority == Priority.First)
            && f.Postfixes.Any(x => x.PatchMethod.Name == "PutBack" && x.priority == Priority.Last), "ScreenRouter.AddFaithfulContent has our first and last postfixes");
        NueLayout(harmony, nue);
    }

    /// <summary>A window as the game builds it and then hands to NUE: <c>AddFaithfulContent(id, controls)</c>'s parameters.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Window(string id, List<UiControl> controls) { if (id.Length < 0) controls.Clear(); }

    static Func<UiControl, bool> nueStockFilter = null!;

    /// <summary>NUE's own trade-stock layout as a postfix with its default priority, applied after ours as NUE loads after us: its real filter
    /// (taken from its DLL), then its grid moving the game's cells.</summary>
    static void NueLike(List<UiControl> controls)
    {
        controls.RemoveAll(c => nueStockFilter(c));
        for (int i = 0; i < controls.Count; i++)
            if (controls[i].Name.StartsWith("trade-item-", StringComparison.Ordinal))
                controls[i] = controls[i] with { Bounds = new(controls[i].Bounds.X + 1000, controls[i].Bounds.Y + 500, controls[i].Bounds.Width, controls[i].Bounds.Height), Clip = new UiRect(900, 400, 400, 400) };
    }

    /// <summary>
    /// NUE 2.0's trade stock grid (<c>EquipmentLayout.StockGrid</c>) keeps only controls named <c>trade-item-</c>: the real filter deletes our marks.
    /// With our two postfixes around a layout, every mark comes back in its place in the list, and then follows its moved cell.
    /// </summary>
    static void NueLayout(Harmony harmony, Assembly nue)
    {
        var layout = nue.GetType("Nue.Unified.EquipmentLayout");
        var lambda = layout?.GetNestedTypes(Any).SelectMany(t => t.GetMethods(Any)).SingleOrDefault(m => m.Name.Contains("<StockGrid>", StringComparison.Ordinal)
            && m.ReturnType == typeof(bool) && m.GetParameters() is [{ ParameterType: var t }] && t == typeof(UiControl));
        Check(lambda is not null, "NUE 2.0's stock grid filter found in its DLL");
        object? closure = lambda!.IsStatic ? null : Activator.CreateInstance(lambda.DeclaringType!);
        if (closure is not null && lambda.DeclaringType!.GetField("machine", Any) is { } machine) machine.SetValue(closure, null);   // a trader, not a storage machine
        nueStockFilter = c => (bool)lambda.Invoke(closure, [c])!;

        UiControl C(string name, UiRect r, string type = "ImageBox") => new(name, type, r, "", "", "", true, new Dictionary<string, string>(), default);
        string cell = "trade-item-4", ours = ItemCellHook.NamePrefix + cell + ":";
        var area = new UiRect(10, 20, 64, 64);
        List<UiControl> built = [C("trader", new(0, 0, 800, 600), "Window"), C("trade-item-3-background", new(80, 20, 64, 64)), C("trade-item-3-icon", new(80, 20, 64, 64)),
            C(cell + "-background", area)];
        var marks = new CellMarks();
        marks.Under.Add(C(ItemCellHook.UnderName + "grade-background", area));
        marks.Over.Add(C("grade-outline", area));
        marks.Over.Add(C("grade-stars", new(12, 70, 30, 10)));
        built.Add(C(cell + "-icon", area));
        built.Add(C(cell + "-charge", new(10, 80, 64, 4), "Widget"));
        ItemCellHook.Insert(built, cell, null, marks);
        string[] before = [.. built.Select(c => c.Name)];
        Check(before.SequenceEqual(["trader", "trade-item-3-background", "trade-item-3-icon", cell + "-background", ours + NueHook.AnchorName,
            ours + "under-grade-background", cell + "-icon", ours + "grade-outline", ours + "grade-stars", cell + "-charge"]), $"marks inserted with an anchor: {string.Join(", ", before)}");
        Check(nueStockFilter(built[5]) && nueStockFilter(built[4]) && !nueStockFilter(built[3]) && !nueStockFilter(built[0]),
            "NUE's real stock filter deletes our marks and keeps the game's cells (the 4.3.1 bug)");

        // Without our postfixes the layout leaves no mark; with them, every mark is back where Insert put it.
        var target = AccessTools.Method(typeof(HookChecks), nameof(Window));
        var bare = new List<UiControl>(built);
        var nueOnly = new Harmony("itemmarkers.check.nue");
        nueOnly.Patch(target, postfix: new HarmonyMethod(typeof(HookChecks), nameof(NueLike)));
        try
        {
            Window("trader", bare);
            Check(!bare.Any(ThemeHook.Ours), "the layout alone deletes every mark");
            Check(NueHook.KeepThroughLayout(harmony, target) is null, "our two postfixes applied");
            nueOnly.Unpatch(target, HarmonyPatchType.Postfix, "itemmarkers.check.nue");
            nueOnly.Patch(target, postfix: new HarmonyMethod(typeof(HookChecks), nameof(NueLike)));   // applied after ours, as NUE is
            var kept = new List<UiControl>(built);
            Window("trader", kept);
            string[] after = [.. kept.Select(c => c.Name)];
            Check(after.SequenceEqual(before), $"every mark back in its place after the layout: {string.Join(", ", after)}");
            var drawn = NueHook.Follow(kept);
            var outline = drawn.Single(c => c.Name == ours + "grade-outline");
            var stars = drawn.Single(c => c.Name == ours + "grade-stars");
            Check(outline.Bounds == new UiRect(1010, 520, 64, 64) && outline.Clip == new UiRect(900, 400, 400, 400), $"the outline follows the moved cell: {outline.Bounds}");
            Check(stars.Bounds == new UiRect(1012, 570, 30, 10), $"the stars follow the moved cell: {stars.Bounds}");
            var again = new List<UiControl>(built);
            Window("trader", again);
            Check(again.Count == kept.Count, "the next frame gives the same list (nothing left over from the last)");
            var untouched = new List<UiControl> { C("trader", new(0, 0, 800, 600), "Window"), C(cell + "-background", area), C(ours + NueHook.AnchorName, area) };
            NueHook.Restore(untouched, [untouched[2]]);
            Check(untouched.Count == 3, "a list that kept its marks is left alone");
            var gone = new List<UiControl> { C("trader", new(0, 0, 800, 600), "Window") };
            NueHook.Restore(gone, [.. built.Where(ThemeHook.Ours)]);
            Check(gone.Count == 1, "a cell the layout removed gets no marks back");
        }
        finally
        {
            nueOnly.UnpatchAll("itemmarkers.check.nue");
            harmony.Unpatch(target, HarmonyPatchType.Postfix, harmony.Id);
        }
    }

    // ------------------------------------------------------------------ set-up

    static ItemMarkerOverlay Overlay()
    {
        var db = new GameDatabase();
        var file = new FcsFile();
        void Add(FcsRecordType type, string id) => file.Records.Add(new FcsRecord { RecordType = type, StringId = id, Name = id });
        Add(FcsRecordType.Weapon, "blade");
        var armour = new FcsRecord { RecordType = FcsRecordType.Armour, StringId = "test-coat", Name = "Test coat" };
        armour.References["part coverage"] = [new FcsReference("chest", 100, 0, 0)];
        file.Records.Add(armour);
        Add(FcsRecordType.Armour, "no-coverage");
        Add(FcsRecordType.Faction, "faction");
        Add(FcsRecordType.Item, "blueprint-look");
        var research = new FcsRecord { RecordType = FcsRecordType.Research, StringId = "research", Name = "research" };
        research.References["enable armour"] = [new FcsReference("test-coat", 0, 0, 0), new FcsReference("no-coverage", 0, 0, 0)];
        research.References["enable weapon type"] = [new FcsReference("blade", 0, 0, 0)];
        file.Records.Add(research);
        // the game's own blueprint of one backpack (GameDatabase.AddGearBlueprints: "<id>.TECH.1", on the yellow gear paper), and a research that
        // teaches as many armours as backpacks
        var pack = new FcsRecord { RecordType = FcsRecordType.Research, StringId = "test-pack.TECH.1", Name = "Test pack" };
        pack.References["enable backpack"] = [new FcsReference("test-pack", 0, 0, 0)];
        file.Records.Add(pack);
        var mixed = new FcsRecord { RecordType = FcsRecordType.Research, StringId = "research-mixed", Name = "research-mixed" };
        mixed.References["enable armour"] = [new FcsReference("test-coat", 0, 0, 0)];
        mixed.References["enable backpack"] = [new FcsReference("test-pack", 0, 0, 0)];
        file.Records.Add(mixed);
        // buildings and items are split by what they unlock: the game's build-menu category and the item function
        foreach (var (id, category) in ((string, string)[])[("wall-a", "WALLS"), ("turret-b", "DEFENCE"), ("bed-c", "INTERIOR"), ("odd-d", "SOMETHING NEW")])
        {
            var building = new FcsRecord { RecordType = FcsRecordType.Building, StringId = id, Name = id };
            building.Strings["building category"] = category;
            file.Records.Add(building);
        }
        var walls = new FcsRecord { RecordType = FcsRecordType.Research, StringId = "research-walls", Name = "research-walls" };
        walls.References["enable buildings"] = [new FcsReference("wall-a", 0, 0, 0), new FcsReference("turret-b", 0, 0, 0), new FcsReference("bed-c", 0, 0, 0)];
        file.Records.Add(walls);
        var odd = new FcsRecord { RecordType = FcsRecordType.Research, StringId = "research-odd", Name = "research-odd" };
        odd.References["enable buildings"] = [new FcsReference("odd-d", 0, 0, 0), new FcsReference("missing-building", 0, 0, 0)];
        file.Records.Add(odd);
        foreach (var (id, function) in ((string, int)[])[("rice", 3), ("bun", 3), ("splint", 2)])
        {
            var item = new FcsRecord { RecordType = FcsRecordType.Item, StringId = id, Name = id };
            item.Ints["item function"] = function;
            file.Records.Add(item);
        }
        var cooking = new FcsRecord { RecordType = FcsRecordType.Research, StringId = "research-cooking", Name = "research-cooking" };
        cooking.References["enable item"] = [new FcsReference("rice", 0, 0, 0), new FcsReference("bun", 0, 0, 0), new FcsReference("splint", 0, 0, 0)];
        file.Records.Add(cooking);
        Add(FcsRecordType.Research, "research-upgrade");
        Add(FcsRecordType.Item, "maker");
        foreach (string map in (string[])["map-one", "map-both", "map-lost"])
        {
            var record = new FcsRecord { RecordType = FcsRecordType.MapItem, StringId = map, Name = map };
            string[] towns = map == "map-one" ? ["town-0"] : map == "map-both" ? ["town-0", "town-1"] : ["town-0", "no-such-town"];
            record.References["towns"] = [.. towns.Select(t => new FcsReference(t, 0, 0, 0))];
            file.Records.Add(record);
        }
        db.Apply(file, "synthetic.mod");
        return new(db, new PopulationData { Db = db, Sites = [Site(0), Site(1)], Factions = [] }, settings, errors.Add, atlasReady: true);
    }

    static TownSite Site(int index)
    {
        var town = (TownData)RuntimeHelpers.GetUninitializedObject(typeof(TownData));
        typeof(TownData).GetProperty("Id")!.SetValue(town, "town-" + index);
        typeof(TownData).GetProperty("Type")!.SetValue(town, TownType.Town);
        return new(index, town, default, default);
    }

    static void Start()
    {
        var game = typeof(WorldSession).Assembly;
        var interfaceType = game.GetType("Meitou.Game.PlayerInterface", true)!;
        tipType = game.GetType("Meitou.Game.Ui.TooltipRuntime", true)!.GetNestedType("ItemTip", Any)!;
        ui = RuntimeHelpers.GetUninitializedObject(interfaceType);
        interfaceType.GetField("Height", Any)!.SetValue(ui, 1080);
        var scale = interfaceType.GetField("_interfaceScale", Any);
        scale?.SetValue(ui, 1f);
        Check(MathF.Abs(GameAccess.UiScale(ui) - 1) < 1e-4f, $"UI scale at 1080 lines reads {GameAccess.UiScale(ui)}");
        interfaceType.GetField("Height", Any)!.SetValue(ui, 720);
        Check(MathF.Abs(GameAccess.UiScale(ui) - 2f / 3) < 1e-4f, "UI scale at 720 lines is 2/3");
        interfaceType.GetField("Height", Any)!.SetValue(ui, 1080);

        var snapshot = RuntimeHelpers.GetUninitializedObject(typeof(WorldSnapshot));
        var empty = typeof(Meitou.Simulation.Production.ResearchSnapshot).GetField("Empty", Any)?.GetValue(null)
            ?? typeof(Meitou.Simulation.Production.ResearchSnapshot).GetProperty("Empty", Any)!.GetValue(null)!;
        typeof(WorldSnapshot).GetProperty("Research", Any)!.SetValue(snapshot, empty);
        typeof(WorldSnapshot).GetProperty("Towns", Any)!.SetValue(snapshot, Array.Empty<Meitou.Simulation.Player.TownKnowledge>());
        var session = RuntimeHelpers.GetUninitializedObject(typeof(WorldSession));
        GC.SuppressFinalize(session);
        typeof(WorldSession).GetField("_held", Any)!.SetValue(session, true);
        typeof(WorldSession).GetField("_heldCurrent", Any)!.SetValue(session, snapshot);
        interfaceType.GetFields(Any).First(f => f.FieldType == typeof(ClientSession)).SetValue(ui, session);

        var host = interfaceType.GetField("_uiHost", Any)!;
        host.SetValue(ui, Activator.CreateInstance(host.FieldType, true));
        cells = Activator.CreateInstance(game.GetType("Meitou.Game.Ui.ItemCells", true)!, Any, null, [ui], null)!;
        Check(ReferenceEquals(GameAccess.InterfaceOf(cells), ui), "the cells lead back to their interface");
        Check(ReferenceEquals(GameAccess.Session(ui), session), "the interface leads to its session");
    }

    static InventoryItemView View(int level = 90, string record = "blade") => new(0, record, record, "main", 0, 0, 7, 1, 1, 1, 0) { Level = level };

    static object TipOf(InventoryItemView view, TradeItemView? trade = null) =>
        tipType.GetMethods(Any).Single(m => m.Name == "Of" && m.GetParameters().Length == 3).Invoke(null, [view, trade, null])!;

    static TradeItemView Stock(bool buyback)
    {
        var view = (TradeItemView)RuntimeHelpers.GetUninitializedObject(typeof(TradeItemView));
        foreach (var p in typeof(TradeItemView).GetProperties(Any))
            if (p.PropertyType == typeof(string) && p.CanWrite) p.SetValue(view, "");
        typeof(TradeItemView).GetProperty("Record")!.SetValue(view, "blade");
        typeof(TradeItemView).GetProperty("Level")!.SetValue(view, 90);
        typeof(TradeItemView).GetProperty("StolenFrom")!.SetValue(view, -1);
        typeof(TradeItemView).GetProperty("Buyback")!.SetValue(view, buyback);
        return view;
    }

    static object TipOf(TradeItemView stock) => tipType.GetMethods(Any).Single(m => m.Name == "Of" && m.GetParameters().Length == 1).Invoke(null, [stock])!;

    static readonly UiRect Area = new(100, 100, 175, 25);

    /// <summary>Draws a cell with the game's own (patched) AddItemCell; a null tip gives the name-only one.</summary>
    static List<UiControl> Cell(string name, object? tip, List<UiControl>? into = null, float? charge = null)
    {
        var controls = into ?? [];
        var arguments = GameAccess.AddItemCell!.GetParameters().Select(p => p.Name switch
        {
            "controls" => controls, "name" => name, "area" => Area, "record" => "blade", "material" => "", "itemName" => "Blade", "quantity" => 1, "tip" => tip,
            "property" => "Test", "index" => 0, "clip" => (object?)null, "charge" => charge, _ => p.DefaultValue,
        }).ToArray();
        GameAccess.AddItemCell.Invoke(cells, arguments);
        return controls;
    }

    static List<string> Marks(IEnumerable<UiControl> controls, string cell) =>
        [.. controls.Where(c => c.Name.StartsWith($"ItemMarkers:item-markers:{cell}:", StringComparison.Ordinal)).Select(c => c.Name[(c.Name.LastIndexOf(':') + 1)..])];

    // ------------------------------------------------------------------ cells

    static void RealCells()
    {
        string[] all = ["under-ramp", "under-corners", "grade-outline", "grade-gems", "grade-pips"];
        foreach (string name in (string[])["inventory-item-3.1-7", "trade-item-2", "machine-item-4", "machine-in1", "machine-in2", "machine-out"])
        {
            var drawn = Cell(name, TipOf(View()));
            Check(Marks(drawn, name).SequenceEqual(all), $"{name} is marked: {string.Join(", ", Marks(drawn, name))} {string.Join(" | ", errors)}");
            // No icon is loaded here: every mark sits between the cell's background and its text.
            Check(drawn[0].Name == name + "-background" && drawn[^1].Name == name && drawn.Count == 2 + all.Length, $"{name}: background, marks, text");
            Check(drawn.Where(c => c.Name.StartsWith("ItemMarkers:", StringComparison.Ordinal)).All(c => c.Pickable == false), "marks never take the mouse");
            Check(Marks(Cell(name, null), name).Count == 0, $"{name} with only its name known is not marked");
        }
        foreach (string name in (string[])["held-item", "debug-stock-0", "debug-drag-item"])
            Check(Marks(Cell(name, TipOf(View())), name).Count == 0, $"{name} is never marked");

        // Two storage windows draw the same cell names: each shows its own item.
        var both = new List<UiControl>();
        Cell("machine-item-0", TipOf(View(60)), both);
        int second = both.Count;
        Cell("machine-item-0", TipOf(View(90) with { StolenFrom = 3 }), both);
        string Outline(IEnumerable<UiControl> part) => part.Single(c => c.Name.EndsWith(":grade-outline", StringComparison.Ordinal)).Properties["ImageRect"];
        string Sprite(int grade) => Atlas.Outline[1][grade] is var s ? $"{s.X} {s.Y} {s.Width} {s.Height}" : "";
        settings.MinimumGrade = 0;
        foreach (var (level, rank) in new[] { (5, 0), (20, 1), (40, 2), (60, 3), (80, 4), (95, 5) })
        {
            // Quality is unrelated to armor grade on this host. The tooltip uses Level.
            var coat = View(level, "test-coat") with { Quality = 100 };
            Check(Outline(Cell("inventory-item-0", TipOf(coat))) == Sprite(rank), $"armour level {level} must draw grade {rank}, even at quality 100");
            var stock = Stock(false);
            typeof(TradeItemView).GetProperty("Record")!.SetValue(stock, coat.Record);
            typeof(TradeItemView).GetProperty("Level")!.SetValue(stock, level);
            typeof(TradeItemView).GetProperty("Quality")!.SetValue(stock, coat.Quality);
            Check(Outline(Cell("trade-item-0", TipOf(stock))) == Sprite(rank), $"trader armour level {level} must draw grade {rank}");
        }
        settings.MinimumGrade = 2;
        const string ungraded = "inventory-item-1";
        foreach (int level in new[] { -1, 0, 100, 101 })
            Check(Marks(Cell(ungraded, TipOf(View(level, "test-coat") with { Quality = 100 })), ungraded).Count == 0,
                $"armour level {level} has no grade in the game tooltip");
        Check(Marks(Cell(ungraded, TipOf(View(95, "no-coverage") with { Quality = 100 })), ungraded).Count == 0,
            "armour with no coverage has no grade");
        Check(Outline(both.Take(second)) == Sprite(3) && Outline(both.Skip(second)) == Sprite(5), "two storage windows keep their own grades");
        Check(!both.Take(second).Any(c => c.Name.EndsWith("status-!", StringComparison.Ordinal)) && both.Skip(second).Any(c => c.Name.EndsWith("status-!", StringComparison.Ordinal)), "and their own badges");
        Check(both[second].Name == "machine-item-0-background" && both[^1].Name == "machine-item-0", "the second window's marks stay in its own cell");

        Check(Marks(Cell("trade-item-1", TipOf(Stock(true))), "trade-item-1").Contains("status-B"), "stock that reverses a sale gets B");
        Check(!Marks(Cell("trade-item-1", TipOf(Stock(false))), "trade-item-1").Any(m => m is "status-B" or "status-S"), "ordinary stock gets neither");
        Check(Marks(Cell("inventory-item-3.1-0", TipOf(View(), Stock(true))), "inventory-item-3.1-0").Contains("status-S"), "your item that reverses a purchase gets S");
        Check(Marks(Cell("machine-item-1", TipOf(View() with { Uniform = "faction" })), "machine-item-1").Contains("status-U"), "a uniform in storage gets U");
        Check(!Marks(Cell("machine-item-1", TipOf(View() with { Uniform = "maker" })), "machine-item-1").Contains("status-U"), "a uniform that names no faction gets nothing");

        float Bottom(List<UiControl> c) => c.Single(x => x.Name.EndsWith(":grade-pips", StringComparison.Ordinal)).Bounds is var b ? b.Y + b.Height : 0;
        Check(Bottom(Cell("machine-item-2", TipOf(View()), charge: 0.5f)) < Bottom(Cell("machine-item-2", TipOf(View()))), "the charge line reaches the hook");

        // With an icon: background, under, icon, over, text.
        var withIcon = new List<UiControl> { Plain("x"), Plain("c-background"), Plain("c-icon"), Plain("c-charge"), Plain("c") };
        var marks = new CellMarks();
        marks.Under.AddRange([Plain("under-a"), Plain("under-b")]);
        marks.Over.AddRange([Plain("o1"), Plain("o2")]);
        ItemCellHook.Insert(withIcon, "c", null, marks);
        const string P = "ItemMarkers:item-markers:c:";
        Check(withIcon.Select(c => c.Name).SequenceEqual(["x", "c-background", P + "under-a", P + "under-b", "c-icon", P + "o1", P + "o2", "c-charge", "c"]), "under the icon, then over it, below the charge line and text");

    }

    /// <summary>The rules, through the overlay itself.</summary>
    static void Rules()
    {
        Check(errors.Count == 0, $"no error so far: {string.Join(" | ", errors)}");
        var overlay = Overlay();
        TownKnowledge[] towns = [];
        List<string> Decorated(CellItem item, params string[] known)
        {
            var m = new CellMarks();
            overlay.Decorate(new("machine-item-0", Area, null, 1, item, false, new HashSet<string>(known), towns), m);
            return [.. m.Under.Concat(m.Over).Select(c => c.Name)];
        }
        CellItem blade = new("blade", "", "", 90, 3, "faction", 0, false, false, null);
        Check(Decorated(blade).SequenceEqual(["under-ramp", "under-corners", "grade-outline", "grade-gems", "grade-pips", "status-!", "status-U"]),
            $"drawn in order, badges on top: {string.Join(", ", Decorated(blade))}");
        CellItem Blueprint(string company, string material) => new("blueprint-look", material, company, 0, -1, "", 0, false, false, null);
        Check(Decorated(Blueprint("research", "research"), "research").Contains("status-K"), "a known blueprint gets K");
        Check(!Decorated(Blueprint("research", "research")).Contains("status-K"), "an unknown blueprint gets no K");
        Check(!Decorated(Blueprint("maker", "maker"), "maker").Contains("status-K"), "an item whose company is a maker is not a blueprint");
        Check(!Decorated(Blueprint("research", "other"), "research").Contains("status-K"), "company alone naming a research is not enough");
        Check(Decorated(Blueprint("research", "research") with { Brief = true }, "research").Count == 0, "name-only items are never marked");
        settings.Blueprint = false;
        Check(!Decorated(Blueprint("research", "research"), "research").Contains("status-K"), "Learned blueprints off");
        settings.Blueprint = true;
        var kinds = Decorated(Blueprint("research", "research"));
        Check(kinds.SequenceEqual(["kind-frame", "kind-armour"]), $"a blueprint shows what it teaches (two armours beat one weapon), with a frame by default: {string.Join(", ", kinds)}");
        Check(Decorated(Blueprint("research", "research"), "research").SequenceEqual(["kind-frame", "kind-armour", "status-K"]), "a known blueprint keeps its K");
        Check(Decorated(Blueprint("research-upgrade", "research-upgrade")).Count == 0, "a research that unlocks nothing gets no kind");
        Check(Decorated(Blueprint("test-pack.TECH.1", "test-pack.TECH.1")).SequenceEqual(["kind-frame", "kind-backpack"]),
            $"a backpack's blueprint shows a backpack, not armour: {string.Join(", ", Decorated(Blueprint("test-pack.TECH.1", "test-pack.TECH.1")))}");
        Check(Decorated(Blueprint("research-mixed", "research-mixed")).SequenceEqual(["kind-frame", "kind-armour"]), "a tie between armour and backpacks goes to armour");
        Check(Decorated(Blueprint("research-walls", "research-walls")).Contains("kind-defence"), "walls and a turret beat one bed: defence");
        Check(Decorated(Blueprint("research-odd", "research-odd")).Contains("kind-building"), "an unknown or missing building category is a plain building");
        Check(Decorated(Blueprint("research-cooking", "research-cooking")).Contains("kind-food"), "two foods beat one splint: food");
        settings.BlueprintKinds = "Something old";
        Check(Decorated(Blueprint("research", "research")).SequenceEqual(["kind-frame", "kind-armour"]), "an unknown choice draws the default, icon and frame");
        Check(!Decorated(Blueprint("research", "other")).Any(n => n.Contains("kind-")), "an item that is not a blueprint gets no kind");
        settings.BlueprintKinds = MarkerArt.KindsIcon;
        Check(Decorated(Blueprint("research", "research")).SequenceEqual(["kind-armour"]), "Icon only: no frame");
        settings.BlueprintKinds = MarkerArt.KindsOff;
        Check(Decorated(Blueprint("research", "research")).Count == 0, "Blueprint kinds off");
        settings.BlueprintKinds = MarkerArt.KindsIconAndFrame;

        bool Known(string map, params TownKnowledge[] discovered)
        {
            towns = discovered;
            return Decorated(new CellItem(map, "", "", 0, -1, "", 0, false, false, null)).Contains("status-M");
        }
        const TownKnowledge yes = TownKnowledge.Discovered, no = TownKnowledge.None;
        Check(Known("map-one", yes, no) && Known("map-both", yes, yes), "a map whose every place is found gets M");
        Check(!Known("map-one", no, yes) && !Known("map-both", yes, no) && !Known("map-both", no, yes), "a partly known map does not");
        Check(!Known("map-lost", yes, yes), "a map that names a place this world lacks does not");
        settings.MapsKnown = false;
        Check(!Known("map-one", yes, yes), "Known location maps off");
        settings.MapsKnown = true;
    }

    static UiControl Plain(string name) => new(name, "Widget", Area, "", "", "", true, new Dictionary<string, string>(), default);

    // ------------------------------------------------------------------ NUE

    static MethodInfo nue = null!;

    static void NueLookup()
    {
        // Exactly what NUE does (meitou/InventoryAvatar/ItemMarkersCompatibility.cs).
        nue = AccessTools.Method(AccessTools.TypeByName("ItemMarkers.ItemCellHook"), "AfterAddItemCell",
            [typeof(object), typeof(List<UiControl>), typeof(string), typeof(UiRect), typeof(UiRect?)])!;
        Check(nue is { IsStatic: true }, "NUE finds our cell hook by its name and parameters");
        Check(ItemCellHook.NamePrefix == "ItemMarkers:item-markers:", "NUE's prefix for our controls");
    }

    static void Order()
    {
        string U(string cell, string part) => $"ItemMarkers:item-markers:{cell}:{part}";
        List<string> Sorted(params string[] names)
        {
            var controls = names.Select(Plain).ToList();
            ItemCellHook.PutUnderIcons(controls);
            return [.. controls.Select(c => c.Name)];
        }
        string a = "inventory-item-1.1-0", b = "inventory-item-1.1-1";
        string[] copy = [a + "-background", a + "-icon", U(a, "under-ramp"), U(a, "under-corners"), U(a, "grade-outline"), a];
        string[] good = [a + "-background", U(a, "under-ramp"), U(a, "under-corners"), a + "-icon", U(a, "grade-outline"), a];
        Check(Sorted(copy).SequenceEqual(good), "the background marks go under the icon, in order");
        Check(Sorted([.. copy, "NueRack", .. copy]).SequenceEqual([.. good, "NueRack", .. good]), "a cell drawn twice keeps each copy's marks (NUE's weapon rack)");
        Check(Sorted(good).SequenceEqual(good), "marks already in place do not move");
        Check(Sorted(b + "-background", U(b, "under-glow"), b + "-icon", a + "-background", a + "-icon", U(a, "under-glow")).SequenceEqual(
            [b + "-background", U(b, "under-glow"), b + "-icon", a + "-background", U(a, "under-glow"), a + "-icon"]), "each cell's marks stay with it");
        Check(Sorted(U(a, "under-glow"), "other").SequenceEqual([U(a, "under-glow"), "other"]), "a mark without its cell stays where it is");
    }

    /// <summary>NUE's own steps: draw a cell, move it, call our hook with an empty list for each copy, add the marks after the icon.</summary>
    static void Nue()
    {
        const string name = "inventory-item-3.1-9";
        Cell(name, TipOf(View() with { MaxCharges = 4 }));
        var window = new List<UiControl>();
        foreach (var at in (UiRect[])[new(10, 10, 60, 60), new(200, 10, 175, 25)])
        {
            window.Add(Plain(name + "-background") with { Bounds = at, Clip = at });
            window.Add(Plain(name + "-icon"));
            var marks = new List<UiControl>();
            nue.Invoke(null, [cells, marks, name, at, (UiRect?)at]);
            Check(marks.Count == 5, $"NUE's call returns the marks ({marks.Count})");
            Check(marks.All(m => m.Bounds.X >= at.X && m.Bounds.X + m.Bounds.Width <= at.X + at.Width), "sized for NUE's slot");
            float lift = at.Y + at.Height - Bottom(marks);
            Check(lift >= 5, "the charge line is worked out for NUE's call");
            window.AddRange(marks);
        }
        typeof(ItemCellHook).GetMethod("KeepOrder", Any)!.Invoke(null, [window]);
        foreach (int start in (int[])[0, 7])
            Check(window[start].Name == name + "-background" && window[start + 1].Name.EndsWith(":under-ramp", StringComparison.Ordinal)
                && window[start + 2].Name.EndsWith(":under-corners", StringComparison.Ordinal) && window[start + 3].Name == name + "-icon",
                $"copy {start / 7}: {string.Join(", ", window.Skip(start).Take(4).Select(c => c.Name))}");
        Check(window[1].Bounds.X < 100 && window[8].Bounds.X >= 200, "each copy kept its own marks");

        var info = Harmony.GetPatchInfo(GameAccess.AddInventoryContent);
        Check(info!.Postfixes.Single(p => p.owner == "itemmarkers.check").priority == Priority.Last, "our ordering runs after every other mod's");

        // Without the ordering patch, marks drawn over an icon must not include a background that would hide it.
        var can = typeof(ItemCellHook).GetField("canReorder", Any)!;
        can.SetValue(null, false);
        var safe = new List<UiControl>();
        nue.Invoke(null, [cells, safe, name, Area, (UiRect?)null]);
        can.SetValue(null, true);
        Check(safe.Count == 3 && !safe.Any(c => c.Name.Contains(":under-")), "no background when its layer cannot be put right");
    }

    static float Bottom(List<UiControl> marks) => marks.Single(m => m.Name.EndsWith("grade-pips", StringComparison.Ordinal)).Bounds is var b ? b.Y + b.Height : 0;

    // ------------------------------------------------------------------ settings

    /// <summary>Meitou's own settings group: it accepts the settings, and every choice changes the next cell drawn.</summary>
    static void Settings()
    {
        var group = (ModSettingsGroup)Activator.CreateInstance(typeof(ModSettingsGroup), Any, null, ["ItemMarkers", "ItemMarkers", settings], null)!;
        ModSetting Setting(string key) => group.Settings.Single(s => s.Key == key);
        string Picture(int level = 90, string cell = "machine-item-5", InventoryItemView? view = null) => string.Join("\n", Cell(cell, TipOf(view ?? View(level)))
            .Where(c => c.Name.StartsWith("ItemMarkers:", StringComparison.Ordinal))
            .Select(c => $"{c.Name} {c.Bounds} {c.TextColour} {c.Background} {string.Join(",", c.Properties.OrderBy(p => p.Key).Select(p => p.Value))}"));

        var defaults = new Dictionary<string, string>
        {
            ["Enabled"] = "true", ["Storage"] = "true", ["Rarity"] = "true", ["Background"] = "Rising light", ["Outline"] = "Full", ["GradeMark"] = "Stars",
            ["Palette"] = "Kenshi", ["MinimumGrade"] = "2", ["Stolen"] = "true", ["FactionUniform"] = "true", ["Blueprint"] = "true", ["BlueprintKinds"] = "Icon and frame", ["MapsKnown"] = "true",
            ["TradeState"] = "true", ["MarkerSize"] = "14", ["Opacity"] = "100",
        };
        Check(group.Settings.Select(s => s.Key).SequenceEqual(defaults.Keys), $"the settings: {string.Join(", ", group.Settings.Select(s => s.Key))}");
        foreach (var s in group.Settings) Check(string.Equals(s.Text, defaults[s.Key], StringComparison.OrdinalIgnoreCase), $"{s.Key} starts as {s.Text}");

        var load = typeof(ModSetting).GetMethod("Load", Any)!;
        var choices = new Dictionary<string, string[]>
        {
            ["Background"] = MarkerArt.BackgroundNames, ["Outline"] = MarkerArt.OutlineNames, ["GradeMark"] = MarkerArt.MarkNames, ["Palette"] = MarkerArt.PaletteNames,
        };
        Check(Setting("BlueprintKinds").Options.SequenceEqual(MarkerArt.KindNames), "Blueprint kinds: the page offers its three choices");
        foreach (string name in MarkerArt.KindNames) Check((bool)load.Invoke(Setting("BlueprintKinds"), [name])!, $"Blueprint kinds takes {name}");
        load.Invoke(Setting("BlueprintKinds"), [MarkerArt.KindsIconAndFrame]);
        foreach (var (key, names) in choices)
        {
            Check(Setting(key).Options.SequenceEqual(names), $"{key}: the page offers {string.Join(", ", Setting(key).Options)}");
            var pictures = new HashSet<string>();
            foreach (string name in names)
            {
                Check((bool)load.Invoke(Setting(key), [name])!, $"{key} takes {name}");
                Check(pictures.Add(Picture()), $"{key} {name} changes the next draw");
            }
            load.Invoke(Setting(key), [names[0]]);
        }
        int[] levels = [0, 20, 40, 60, 75, 90];
        for (int minimum = 0; minimum <= 5; minimum++)
        {
            load.Invoke(Setting("MinimumGrade"), [minimum.ToString()]);
            Check(Picture(levels[minimum]) != "" && (minimum == 0 || Picture(levels[minimum - 1]) == ""), $"minimum grade {minimum}");
        }
        load.Invoke(Setting("MinimumGrade"), ["2"]);
        load.Invoke(Setting("Storage"), ["false"]);
        Check(Picture() == "" && Picture(cell: "machine-out") == "" && Picture(cell: "inventory-item-1.1-0") != "" && Picture(cell: "trade-item-0") != "", "Storage off unmarks only machine cells");
        load.Invoke(Setting("Storage"), ["true"]);
        load.Invoke(Setting("Rarity"), ["false"]);
        Check(Picture() == "" && Picture(view: View() with { StolenFrom = 1 }).Contains("status-!"), "grades off keeps the badges");
        load.Invoke(Setting("Stolen"), ["false"]);
        Check(Picture(view: View() with { StolenFrom = 1 }) == "", "Stolen off");
        load.Invoke(Setting("FactionUniform"), ["false"]);
        Check(Picture(view: View() with { Uniform = "faction" }) == "", "Faction uniforms off");
        foreach (string key in (string[])["Rarity", "Stolen", "FactionUniform"]) load.Invoke(Setting(key), ["true"]);
        load.Invoke(Setting("TradeState"), ["false"]);
        Check(!Marks(Cell("trade-item-1", TipOf(Stock(true))), "trade-item-1").Contains("status-B"), "Recently traded off, stock");
        Check(!Marks(Cell("inventory-item-3.1-0", TipOf(View(), Stock(true))), "inventory-item-3.1-0").Contains("status-S"), "Recently traded off, your goods");
        load.Invoke(Setting("TradeState"), ["true"]);
        string normal = Picture(view: View() with { StolenFrom = 1 });
        load.Invoke(Setting("MarkerSize"), ["8"]);
        Check(Picture(view: View() with { StolenFrom = 1 }) != normal, "Marker size changes the next draw");
        load.Invoke(Setting("MarkerSize"), ["14"]);
        load.Invoke(Setting("Opacity"), ["50"]);
        Check(Picture().Contains(" 0.5"), "opacity reaches the art");
        load.Invoke(Setting("Opacity"), ["100"]);
        load.Invoke(Setting("Enabled"), ["false"]);
        Check(Picture() == "", "markers off");
        load.Invoke(Setting("Enabled"), ["true"]);
        var refused = (IList)typeof(ModSettingsGroup).GetMethod("Load", Any)!.Invoke(group, [new Dictionary<string, string> { ["GradeStyle"] = "Corners", ["Pips"] = "false", ["Palette"] = "High contrast" }])!;
        Check(refused.Count == 2 && settings.Palette == "High contrast", "older saved styles are ignored; a saved colour set is kept");
    }

    /// <summary>An error turns the marks off with one line. NUE marks already drawn are still put under their icon, and cells keep drawing.</summary>
    static void AfterAnError()
    {
        Check(errors.Count == 0, $"no error before this: {string.Join(" | ", errors)}");
        const string name = "inventory-item-3.1-9";
        Cell(name, TipOf(View()));
        var marks = new List<UiControl>();
        nue.Invoke(null, [cells, marks, name, Area, (UiRect?)null]);
        List<UiControl> window = [Plain(name + "-background"), Plain(name + "-icon"), .. marks];
        // Another cell of the same window fails: its interface has no session.
        var session = ui.GetType().GetFields(Any).First(f => f.FieldType == typeof(ClientSession));
        var real = session.GetValue(ui);
        var broken = RuntimeHelpers.GetUninitializedObject(typeof(WorldSession));
        GC.SuppressFinalize(broken);
        session.SetValue(ui, broken);
        var other = Cell("inventory-item-3.1-10", TipOf(View()));
        Cell("inventory-item-3.1-11", TipOf(View()));
        session.SetValue(ui, real);
        Check(other.Count == 2 && other[^1].Name == "inventory-item-3.1-10", "the game's own cell is drawn all the same");
        Check(errors.Count == 1 && errors[0].Contains("off for this session"), $"one line: {string.Join(" | ", errors)}");
        typeof(ItemCellHook).GetMethod("KeepOrder", Any)!.Invoke(null, [window]);
        Check(window[1].Name.EndsWith(":under-ramp", StringComparison.Ordinal) && window[3].Name == name + "-icon", "marks already drawn still go under their icon");
        Check(Marks(Cell(name, TipOf(View())), name).Count == 0, "and nothing more is marked");
    }
}
