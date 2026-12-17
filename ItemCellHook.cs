using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Simulation.Player;

namespace ItemMarkers;

/// <summary>One item cell the game is drawing, and what it knows about the item. <see cref="ChargeBar"/>: a charge line runs along its bottom.</summary>
sealed record ItemCellContext(string CellName, UiRect Bounds, UiRect? Clip, float UiScale, CellItem Item, bool ChargeBar,
    IReadOnlySet<string> KnownResearch, IReadOnlyList<TownKnowledge> Towns);

/// <summary>A cell's marks: those drawn under the item's icon (the background) and those drawn over it.</summary>
sealed class CellMarks
{
    public readonly List<UiControl> Under = new(2), Over = new(4);
    public void Clear() { Under.Clear(); Over.Clear(); }
}

/// <summary>
/// Adds the marks to the game's own item cells: a Harmony postfix on <c>ItemCells.AddItemCell</c>, which draws every inventory, loot, trader,
/// storage, container and machine cell. Marks never take the mouse. A throw turns them off for the session with one log line; the game's own
/// cells are always drawn. Everything here runs on the window thread, during the interface's layout.
/// </summary>
static class ItemCellHook
{
    /// <summary>Other mods recognise our controls by this prefix (NUE does): keep it.</summary>
    internal const string NamePrefix = "ItemMarkers:item-markers:";
    /// <summary>Names of the marks that belong under the icon start with this.</summary>
    internal const string UnderName = "under-";
    const string UnderMark = ":" + UnderName, Background = "-background", Icon = "-icon";

    static ItemMarkerOverlay? overlay;
    static Action<string> logError = _ => { };
    static Action<string> logInfo = _ => { };
    static readonly CellMarks marks = new();
    static bool off, canReorder, reorder, profile;
    static readonly Timing cellTime = new("cells", 500), reorderTime = new("reorders", 100);

    /// <summary>Applies the patches. False: another mod's redrawn cells get no background, because their layers cannot be put in order.</summary>
    internal static bool Install(Harmony harmony, ItemMarkerOverlay markers, Action<string> error, Action<string> info)
    {
        overlay = markers;
        logError = error;
        logInfo = info;
        off = reorder = canReorder = false;
        profile = Environment.GetEnvironmentVariable("ITEMMARKERS_PROFILE") == "1";
        harmony.Patch(GameAccess.AddItemCell, postfix: new HarmonyMethod(typeof(ItemCellHook), nameof(AfterCell)));
        if (GameAccess.AddInventoryContent is null) return false;
        try { harmony.Patch(GameAccess.AddInventoryContent, postfix: new HarmonyMethod(typeof(ItemCellHook), nameof(KeepOrder)) { priority = Priority.Last }); }
        catch (Exception) { return false; }
        return canReorder = true;
    }

    /// <summary>
    /// While the game loads (before any cell is drawn): runs the marking once and compiles the rest, so the first item window opens without a
    /// pause (measured: that one frame took about 40 ms).
    /// </summary>
    internal static void WarmUp()
    {
        const BindingFlags ours = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        foreach (var type in (Type[])[typeof(ItemCellHook), typeof(GameAccess), typeof(MarkerArt), typeof(ItemMarkerOverlay)])
            foreach (var method in type.GetMethods(ours))
                if (!method.ContainsGenericParameters && !method.IsAbstract) RuntimeHelpers.PrepareMethod(method.MethodHandle);
        overlay!.WarmUp();
    }

    /// <summary>The game's cell. Parameter names match the game's (Harmony binds them by name).</summary>
    static void AfterCell(object __instance, List<UiControl> controls, string name, UiRect area, UiRect? clip, float? charge) =>
        Mark(__instance, controls, name, area, clip, charge is not null);

    /// <summary>
    /// NUE (Native UI Enhancement) calls this for the cells it moves, with an empty list. It finds it by this exact name and parameter list:
    /// <b>do not change either</b>. The charge line is not passed: the game draws one for more than one charge.
    /// </summary>
    static void AfterAddItemCell(object __instance, List<UiControl> controls, string name, UiRect area, UiRect? clip) =>
        Mark(__instance, controls, name, area, clip, null);

    static void Mark(object cells, List<UiControl> controls, string name, UiRect area, UiRect? clip, bool? chargeBar)
    {
        if (off || overlay is null || !overlay.Marks(name)) return;
        long started = profile ? Stopwatch.GetTimestamp() : 0;
        try
        {
            if (GameAccess.InterfaceOf(cells) is not { } ui || GameAccess.ItemIn(ui, name) is not { Brief: false } item
                || GameAccess.Session(ui)?.CurrentSnapshot is not { } snapshot)
                return;
            marks.Clear();
            overlay.Decorate(new(name, area, clip, GameAccess.UiScale(ui), item, chargeBar ?? item.MaxCharges > 1, snapshot.Research.Known, snapshot.Towns), marks);
            Insert(controls, name, clip, marks);
        }
        catch (Exception e) { TurnOff("drawing an item cell", e); }
        finally { if (profile) cellTime.Add(started); }
    }

    /// <summary>Puts a cell's marks in its just-added controls: the background right after the cell's own, the rest right after the icon.</summary>
    internal static void Insert(List<UiControl> controls, string name, UiRect? clip, CellMarks marks)
    {
        if (marks.Under.Count == 0 && marks.Over.Count == 0) return;
        string prefix = NamePrefix + name + ":";
        UiControl Named(UiControl c) => c with { Name = prefix + c.Name, Pickable = false, Clip = c.Clip ?? clip };
        int at = LastIndex(controls, name + Background);
        if (at < 0)
        {
            // Only the marks are wanted; the caller draws them over its icon (NUE). KeepOrder moves the background marks under it afterwards.
            if (canReorder)
            {
                foreach (var c in marks.Under) controls.Add(Named(c));
                reorder |= marks.Under.Count > 0;
            }
            foreach (var c in marks.Over) controls.Add(Named(c));
            return;
        }
        if (NueHook.Active)
            controls.Insert(++at, new UiControl(prefix + NueHook.AnchorName, "Widget", controls[at - 1].Bounds, "", "", "", false, NueHook.NoProperties, default)
                { Pickable = false, Clip = controls[at - 1].Clip });
        at++;
        foreach (var c in marks.Under) controls.Insert(at++, Named(c));
        if (at < controls.Count && controls[at].Name == name + Icon) at++;
        foreach (var c in marks.Over) controls.Insert(at++, Named(c));
    }

    /// <summary>After other mods have rearranged a character window's cells: every background mark goes back under its icon.</summary>
    static void KeepOrder(List<UiControl> controls)
    {
        if (!reorder) return;   // even when an error has turned the marks off since: those already drawn must not cover an icon
        reorder = false;
        long started = profile ? Stopwatch.GetTimestamp() : 0;
        try { PutUnderIcons(controls); }
        catch (Exception e) { TurnOff("ordering a window's marks", e); }
        finally { if (profile) reorderTime.Add(started); }
    }

    /// <summary>
    /// Moves each background mark to just after the nearest background of its cell before it, keeping their order. A cell may be drawn more than
    /// once (NUE's weapon rack), so each copy is matched by position.
    /// </summary>
    internal static void PutUnderIcons(List<UiControl> controls)
    {
        var result = new List<UiControl>(controls.Count);
        foreach (var control in controls)
        {
            int at = CellOf(control.Name) is { } cell ? LastIndex(result, cell + Background) : -1;
            if (at < 0)
            {
                result.Add(control);
                continue;
            }
            for (at++; at < result.Count && CellOf(result[at].Name) is not null;) at++;
            result.Insert(at, control);
        }
        controls.Clear();
        controls.AddRange(result);
    }

    /// <summary>The cell a background mark belongs to; null for any other control.</summary>
    static string? CellOf(string name)
    {
        if (!name.StartsWith(NamePrefix, StringComparison.Ordinal)) return null;
        int end = name.IndexOf(UnderMark, NamePrefix.Length, StringComparison.Ordinal);
        return end < 0 ? null : name[NamePrefix.Length..end];
    }

    static int LastIndex(List<UiControl> controls, string name)
    {
        for (int i = controls.Count - 1; i >= 0; i--)
            if (controls[i].Name == name) return i;
        return -1;
    }

    static void TurnOff(string what, Exception e)
    {
        off = true;
        logError($"item markers off for this session after an error while {what}: {e}");
    }

    /// <summary>With ITEMMARKERS_PROFILE=1: the average and longest time of the whole hook, logged every so many calls.</summary>
    sealed class Timing(string what, int every)
    {
        long ticks, longest;
        int calls;

        public void Add(long started)
        {
            long took = Stopwatch.GetTimestamp() - started;
            ticks += took;
            longest = Math.Max(longest, took);
            if (++calls < every) return;
            double us = 1_000_000d / Stopwatch.Frequency;
            logInfo(FormattableString.Invariant($"profile: {calls} {what}, average {ticks * us / calls:0.##} us, longest {longest * us:0.#} us"));
            ticks = longest = calls = 0;
        }
    }
}
