using System.Reflection;
using HarmonyLib;
using Meitou.Data.Ui;

namespace ItemMarkers;

/// <summary>
/// NUE (Native UI Enhancement) 2.0 draws the inventory, trade and storage windows itself, in <c>Nue.Unified.NativeInventory.PaintCells</c>,
/// instead of the Meitou theme's <c>DrawScreen</c>, and it draws only the controls it knows: slots, item backgrounds, item icons (names ending
/// in <c>-icon</c>), buttons and text. Our marks were in its list but never drawn. This patch makes NUE treat our controls as item icons, so it
/// draws them in list order (background marks under the icon, the rest over it) through the game's <c>DrawItemIcon</c>, and a prefix on that
/// method paints ours with the theme's own painters (<see cref="ThemeHook.PaintOurs"/>). NUE loads after us, so it is patched when its
/// assembly loads.
/// <para>
/// Before it draws, NUE lays out each window in a postfix on the game's <c>ScreenRouter.AddFaithfulContent</c> (its <c>EquipmentLayout.Dock</c>),
/// and for trade (both sides), loot, storage, animals and the equipment and limb columns it keeps only the controls named like the game's cells
/// (<c>trade-item-</c>, <c>machine-item-</c>, <c>inventory-item-</c>): ours were deleted there. Two more postfixes on that method, one before
/// every other mod's and one after, note our marks and put back those a layout removed, beside their cell (<see cref="Restore"/>).
/// </para>
/// </summary>
static class NueHook
{
    const string NueAssembly = "Nue.Unified";
    const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    static readonly MethodInfo EndsWith = typeof(string).GetMethod(nameof(string.EndsWith), [typeof(string), typeof(StringComparison)])!;

    /// <summary><c>ScreenRouter.AddFaithfulContent(string id, List&lt;UiControl&gt; controls)</c>: a window's controls, laid out by NUE in its postfix.</summary>
    internal static readonly MethodInfo? FaithfulContent = AccessTools.TypeByName("Meitou.Game.Ui.ScreenRouter")?.GetMethod("AddFaithfulContent", Any);

    /// <summary>The hidden control <see cref="ItemCellHook.Insert"/> adds to a marked cell while NUE 2 is hooked: the cell's rectangle before NUE moves it.</summary>
    internal const string AnchorName = "cell";
    internal static readonly IReadOnlyDictionary<string, string> NoProperties = new Dictionary<string, string>();

    /// <summary>True once NUE 2 is patched: cells then carry an anchor.</summary>
    internal static bool Active { get; private set; }

    internal static bool IsAnchor(UiControl c) => Active && c.Name.EndsWith(":" + AnchorName, StringComparison.Ordinal);

    static Harmony? harmony;
    static Action<string> log = _ => { }, logError = _ => { };
    static int done;   // 0 not yet, 1 patched or given up

    internal static void Install(Harmony h, Action<string> info, Action<string> error)
    {
        harmony = h;
        log = info;
        logError = error;
        AppDomain.CurrentDomain.AssemblyLoad += (_, e) => Try(e.LoadedAssembly);
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies()) Try(a);
    }

    static void Try(Assembly a)
    {
        if (Volatile.Read(ref done) != 0 || a.GetName().Name != NueAssembly) return;
        if (Interlocked.Exchange(ref done, 1) != 0) return;
        try
        {
            string? problem = Patch(a);
            if (problem is not null) { logError($"no marks in NUE's own inventory windows: {problem}"); return; }
            string? keep = KeepThroughLayout(harmony!, FaithfulContent);
            if (keep is null) log("NUE 2 found: marks are drawn in its inventory, trade, loot and storage windows");
            else logError($"NUE 2 found, but its trade, loot and storage windows lose their marks: {keep}");
        }
        catch (Exception e) { logError($"no marks in NUE's own inventory windows: could not patch NUE ({e.GetBaseException().Message})"); }
    }

    /// <summary>The two postfixes around other mods' layout of a window (NUE's among them) on <paramref name="target"/>; null when applied.</summary>
    internal static string? KeepThroughLayout(Harmony h, MethodInfo? target)
    {
        if (target is null) return "this Meitou has no ScreenRouter.AddFaithfulContent";
        var p = target.GetParameters();
        if (p.Length != 2 || p[1].Name != "controls" || p[1].ParameterType != typeof(List<UiControl>))
            return "ScreenRouter.AddFaithfulContent takes other parameters (the game changed; Item Markers needs an update)";
        h.Patch(target, postfix: new HarmonyMethod(typeof(NueHook), nameof(Remember)) { priority = Priority.First });
        h.Patch(target, postfix: new HarmonyMethod(typeof(NueHook), nameof(PutBack)) { priority = Priority.Last });
        return null;
    }

    /// <summary>The window lists being laid out (window thread only), each with our marks as they were before other mods' layout. Rarely more than one.</summary>
    [ThreadStatic] static List<(List<UiControl> Window, List<UiControl> Marks)>? noted;

    /// <summary>Runs before every other mod's postfix (Harmony postfix, first). Parameter names match the game's.</summary>
    static void Remember(List<UiControl> controls)
    {
        var list = noted ??= [];
        for (int i = list.Count - 1; i >= 0; i--)
            if (ReferenceEquals(list[i].Window, controls)) list.RemoveAt(i);
        if (!Active) return;
        List<UiControl>? ours = null;
        for (int i = 0; i < controls.Count; i++)
            if (ThemeHook.Ours(controls[i])) (ours ??= []).Add(controls[i]);
        if (ours is null) return;
        if (list.Count >= 8) list.Clear();   // never grows: an entry is left behind only when the game's method threw after ours
        list.Add((controls, ours));
    }

    /// <summary>Runs after every other mod's postfix (Harmony postfix, last): our marks a layout removed go back beside their cell.</summary>
    static void PutBack(List<UiControl> controls)
    {
        var list = noted;
        if (list is null) return;
        for (int i = list.Count - 1; i >= 0; i--)
        {
            if (!ReferenceEquals(list[i].Window, controls)) continue;
            var marks = list[i].Marks;
            list.RemoveAt(i);
            try { Restore(controls, marks); }
            catch (Exception e) { logError($"marks in NUE's windows may be missing this frame ({e.GetBaseException().Message})"); }
            return;
        }
    }

    /// <summary>
    /// Puts our <paramref name="marks"/> (in their original order) that are no longer in <paramref name="controls"/> back as
    /// <see cref="ItemCellHook.Insert"/> placed them: the anchor and the marks under the icon right after the cell's background, the others right
    /// after its icon. A cell whose background a layout removed gets nothing back (it is not drawn); a cell that still has any of its marks is
    /// left as it is. The anchor keeps the cell's old rectangle, so <see cref="Follow"/> moves the marks to where the layout put the cell.
    /// </summary>
    internal static void Restore(List<UiControl> controls, IReadOnlyList<UiControl> marks)
    {
        int still = 0;
        for (int i = 0; i < controls.Count; i++)
            if (ThemeHook.Ours(controls[i])) still++;
        if (still >= marks.Count) return;   // nothing removed: the usual case, no allocation
        HashSet<string>? kept = null;
        if (still > 0)
            for (int i = 0; i < controls.Count; i++)
                if (ThemeHook.Ours(controls[i]) && Cell(controls[i].Name) is { } cell) (kept ??= []).Add(cell);
        int from = 0;
        while (from < marks.Count)
        {
            string? cell = Cell(marks[from].Name);
            int end = from + 1;
            while (end < marks.Count && Cell(marks[end].Name) == cell) end++;
            if (cell is not null && kept?.Contains(cell) != true && LastIndex(controls, cell + "-background") is var bg and >= 0)
            {
                int at = bg + 1;
                for (int k = from; k < end; k++)
                    if (!Over(marks[k], cell)) controls.Insert(at++, marks[k]);
                int icon = IndexFrom(controls, cell + "-icon", at);
                at = icon >= 0 ? icon + 1 : at;
                for (int k = from; k < end; k++)
                    if (Over(marks[k], cell)) controls.Insert(at++, marks[k]);
            }
            from = end;
        }
    }

    /// <summary>A mark drawn over the icon: neither the anchor nor a mark whose own name starts with <see cref="ItemCellHook.UnderName"/>.</summary>
    static bool Over(UiControl mark, string cell)
    {
        string own = mark.Name[(ItemCellHook.NamePrefix.Length + cell.Length + 1)..];
        return own != AnchorName && !own.StartsWith(ItemCellHook.UnderName, StringComparison.Ordinal);
    }

    static int LastIndex(List<UiControl> controls, string name)
    {
        for (int i = controls.Count - 1; i >= 0; i--)
            if (controls[i].Name == name) return i;
        return -1;
    }

    static int IndexFrom(List<UiControl> controls, string name, int start)
    {
        for (int i = start; i < controls.Count; i++)
            if (controls[i].Name == name) return i;
        return -1;
    }

    static string? Patch(Assembly nue)
    {
        if (!ThemeHook.Ready) return "the Meitou theme drawing could not be patched";
        var paintCells = nue.GetType("Nue.Unified.NativeInventory")?.GetMethod("PaintCells", Any);
        if (paintCells is null) return "this NUE has no NativeInventory.PaintCells (NUE changed; Item Markers needs an update)";
        var drawItemIcon = AccessTools.TypeByName("Meitou.Game.Ui.Hud.MeitouInventoryWindows")?.GetMethod("DrawItemIcon", Any);
        if (drawItemIcon is null) return "this Meitou has no MeitouInventoryWindows.DrawItemIcon";
        var p = paintCells.GetParameters();
        if (p.Length < 5 || p[0].Name != "canvas" || p[1].Name != "player" || p[3].Name != "controls" || p[3].ParameterType != typeof(IReadOnlyList<UiControl>)
            || p[4].Name != "scale" || p[4].ParameterType != typeof(float))
            return "NUE's PaintCells takes other parameters (NUE changed; Item Markers needs an update)";
        harmony!.Patch(drawItemIcon, prefix: new HarmonyMethod(typeof(NueHook), nameof(BeforeDrawItemIcon)));
        harmony.Patch(paintCells, prefix: new HarmonyMethod(typeof(NueHook), nameof(BeforePaintCells)),
            transpiler: new HarmonyMethod(typeof(NueHook), nameof(Route)));
        Active = true;
        return null;
    }

    /// <summary>Parameter names match NUE's (Harmony binds them by name). NUE moves and resizes the game's cells (by their names) to its own
    /// grid, but not our marks: each mark goes where its cell went, scaled with it.</summary>
    static void BeforePaintCells(object player, float scale, ref IReadOnlyList<UiControl> controls)
    {
        ThemeHook.SetFrame(player, scale);
        try { controls = Follow(controls); }
        catch (Exception e) { logError($"marks in NUE's windows may be misplaced this frame ({e.GetBaseException().Message})"); }
    }

    /// <summary>Our marks moved and scaled from their cell's old rectangle (its anchor) to where its background now is. Unchanged list when nothing moved.</summary>
    internal static IReadOnlyList<UiControl> Follow(IReadOnlyList<UiControl> controls)
    {
        Dictionary<string, UiRect>? old = null;
        for (int i = 0; i < controls.Count; i++)
            if (IsAnchor(controls[i]) && Cell(controls[i].Name) is { } cell) (old ??= [])[cell] = controls[i].Bounds;
        if (old is null) return controls;
        var now = new Dictionary<string, UiControl>(old.Count);
        for (int i = 0; i < controls.Count; i++)
        {
            string n = controls[i].Name;
            if (n.EndsWith("-background", StringComparison.Ordinal) && old.ContainsKey(n[..^"-background".Length])) now[n[..^"-background".Length]] = controls[i];
        }
        List<UiControl>? moved = null;
        for (int i = 0; i < controls.Count; i++)
        {
            var c = controls[i];
            if (!ThemeHook.Ours(c) || Cell(c.Name) is not { } cell || !old.TryGetValue(cell, out var from) || !now.TryGetValue(cell, out var bg)) continue;
            var to = bg.Bounds;
            if (to == from && bg.Clip == c.Clip) continue;
            float sx = from.Width > 0 ? to.Width / from.Width : 1, sy = from.Height > 0 ? to.Height / from.Height : 1;
            var b = c.Bounds;
            var placed = c with
            {
                Bounds = new UiRect(to.X + (b.X - from.X) * sx, to.Y + (b.Y - from.Y) * sy, b.Width * sx, b.Height * sy),
                Clip = bg.Clip ?? c.Clip,
                TextScale = sx == 1 && sy == 1 ? c.TextScale : (c.TextScale ?? 1) * Math.Min(sx, sy),
            };
            (moved ??= [.. controls])[i] = placed;
        }
        return moved ?? controls;
    }

    /// <summary>The cell name in one of our control names (<c>ItemMarkers:item-markers:&lt;cell&gt;:&lt;mark&gt;</c>).</summary>
    static string? Cell(string name)
    {
        if (!name.StartsWith(ItemCellHook.NamePrefix, StringComparison.Ordinal)) return null;
        int end = name.IndexOf(':', ItemCellHook.NamePrefix.Length);
        return end < 0 ? null : name[ItemCellHook.NamePrefix.Length..end];
    }

    /// <summary>Swaps NUE's one <c>name.EndsWith("-icon", …)</c> test for <see cref="IconOrOurs"/>; anything else stops the patch (NUE changed).</summary>
    static IEnumerable<CodeInstruction> Route(IEnumerable<CodeInstruction> instructions)
    {
        var list = instructions.ToList();
        int found = 0;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].opcode != System.Reflection.Emit.OpCodes.Ldstr || list[i].operand as string != "-icon") continue;
            for (int j = i + 1; j < Math.Min(i + 4, list.Count); j++)
            {
                if (!list[j].Calls(EndsWith)) continue;
                list[j].opcode = System.Reflection.Emit.OpCodes.Call;
                list[j].operand = AccessTools.Method(typeof(NueHook), nameof(IconOrOurs));
                found++;
                break;
            }
        }
        if (found != 1) throw new InvalidOperationException($"NUE's PaintCells tests for \"-icon\" {found} times, not once");
        return list;
    }

    static bool IconOrOurs(string name, string suffix, StringComparison comparison) =>
        name.EndsWith(suffix, comparison) || (ThemeHook.Ready && name.StartsWith(ItemCellHook.NamePrefix, StringComparison.Ordinal));

    /// <summary>Our controls never reach the game's icon drawing: we paint them; every other control goes on to the game's method.</summary>
    static bool BeforeDrawItemIcon(object[] __args)
    {
        if (__args.Length < 3 || __args[2] is not UiControl c || !ThemeHook.Ours(c)) return true;
        ThemeHook.PaintOurs(__args[0], __args[1], c);
        return false;
    }
}
