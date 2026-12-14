using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using HarmonyLib;
using Meitou.Game.Host;
using Meitou.Simulation.Trading;

namespace ItemMarkers;

/// <summary>
/// What the game says about the item in a cell (its internal <c>TooltipRuntime.ItemTip</c>). <see cref="Brief"/>: only the name is known (the item
/// held by the mouse). <see cref="Goods"/>: with <see cref="Trade"/>, the player's own item in a trade; otherwise the trader's stock.
/// </summary>
readonly record struct CellItem(string Record, string Material, string Company, int Level, int StolenFrom, string Uniform,
    float MaxCharges, bool Brief, bool Goods, TradeItemView? Trade);

/// <summary>
/// Every game member the mod reaches by name, as compiled accessors (they run for each cell on each layout). A renamed member is null and named by
/// <see cref="Missing"/>.
/// </summary>
static class GameAccess
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    static readonly Type? Interface = AccessTools.TypeByName("Meitou.Game.PlayerInterface");
    static readonly Type? Cells = AccessTools.TypeByName("Meitou.Game.Ui.ItemCells");
    static readonly Type? Tooltips = AccessTools.TypeByName("Meitou.Game.Ui.TooltipRuntime");
    static readonly Type? Tip = Tooltips?.GetNestedType("ItemTip", Any);
    static readonly Type? Router = AccessTools.TypeByName("Meitou.Game.Ui.ScreenRouter");

    /// <summary><c>ItemCells.AddItemCell(controls, name, area, ..., clip, ..., charge, ...)</c>: the one place item cells are drawn.</summary>
    internal static readonly MethodInfo? AddItemCell = Cells is null ? null : AccessTools.Method(Cells, "AddItemCell");
    /// <summary><c>ScreenRouter.AddInventoryContent(string id, List&lt;UiControl&gt; controls)</c>: a character window's cells. NUE rearranges them after it.</summary>
    internal static readonly MethodInfo? AddInventoryContent = Router is null ? null : AccessTools.Method(Router, "AddInventoryContent");

    static readonly Func<object, object?>? cellsInterface = Read<object?>(Cells, Cells?.GetFields(Any).FirstOrDefault(f => f.FieldType == Interface));
    /// <summary><c>PlayerInterface.Session</c>: since Meitou 0.28 an internal property of type <see cref="ClientSession"/> (a local game's
    /// <see cref="WorldSession"/> or a multiplayer client's replica); only its snapshot is read.</summary>
    static readonly Func<object, ClientSession?>? session = Read<ClientSession?>(Interface, Interface?.GetProperty("Session", Any));
    static readonly Func<object, float>? uiScale = Read<float>(Interface, Interface?.GetProperty("UiScale", Any));
    static readonly Func<object, object?>? tooltips = Read<object?>(Interface, Interface?.GetProperty("TooltipRuntime", Any));
    static readonly Func<object, IDictionary?>? itemTips = Read<IDictionary?>(Tooltips, Tooltips?.GetField("ItemTips", Any));
    static readonly Func<object, CellItem>? cellItem = BuildCellItem();

    /// <summary>The members without which nothing can be marked.</summary>
    internal static List<string> Missing() =>
        [.. new (string Name, object? Found)[]
        {
            ("ItemCells.AddItemCell", AddItemCell), ("ItemCells' interface", cellsInterface), ("PlayerInterface's session", session),
            ("PlayerInterface.UiScale", uiScale), ("PlayerInterface.TooltipRuntime", tooltips), ("TooltipRuntime.ItemTips", itemTips),
            ("TooltipRuntime.ItemTip's item facts", cellItem),
        }.Where(x => x.Found is null).Select(x => x.Name)];

    /// <summary>The interface an <c>ItemCells</c> part belongs to.</summary>
    internal static object? InterfaceOf(object cells) => cellsInterface!(cells);
    internal static ClientSession? Session(object ui) => session!(ui);
    internal static float UiScale(object ui) => uiScale!(ui) is var s && float.IsFinite(s) && s > 0 ? s : 1;

    /// <summary>
    /// The item in the cell <paramref name="name"/>. The game stores it at the start of <c>AddItemCell</c>. Two open storage windows use the same
    /// cell names, so a storage cell's is right only inside that same call.
    /// </summary>
    internal static CellItem? ItemIn(object ui, string name) =>
        tooltips!(ui) is { } runtime && itemTips!(runtime)?[name] is { } tip ? cellItem!(tip) : null;

    /// <summary>A field or property read without reflection at call time (a compiled lambda may read internal members).</summary>
    static Func<object, T>? Read<T>(Type? owner, MemberInfo? member)
    {
        if (owner is null || member is null) return null;
        var target = Expression.Parameter(typeof(object));
        try { return Expression.Lambda<Func<object, T>>(Expression.Convert(Expression.MakeMemberAccess(Expression.Convert(target, owner), member), typeof(T)), target).Compile(); }
        catch (InvalidOperationException) { return null; }   // the member's type changed
    }

    static Func<object, CellItem>? BuildCellItem()
    {
        if (Tip is null) return null;
        var target = Expression.Parameter(typeof(object));
        var tip = Expression.Convert(target, Tip);
        var make = typeof(CellItem).GetConstructors().Single(c => c.GetParameters().Length > 1);
        var values = new List<Expression>();
        foreach (var parameter in make.GetParameters())
        {
            // A fact that is gone or changed its type must stop the mod, not become a wrong mark.
            if (Tip.GetProperty(parameter.Name!, Any) is not { } property || property.PropertyType != parameter.ParameterType) return null;
            values.Add(Expression.Property(tip, property));
        }
        return Expression.Lambda<Func<object, CellItem>>(Expression.New(make, values), target).Compile();
    }
}
