using System.Linq.Expressions;
using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Meitou.Data.Ui;

namespace ItemMarkers;

/// <summary>
/// Meitou's own UI theme (Settings, UI theme "Meitou") draws item windows itself, in <c>MeitouInventoryWindows.DrawScreen</c>, and skips every
/// control it does not know, so our marks were never drawn there (MeitouClient issue 2645). This patch hands our controls to the theme's own image
/// painter, in the same place in the list as the classic theme draws them: under-icon marks before the icon, the rest after it.
/// The two calls the window makes for an item icon (<c>IsItemIcon(c)</c>, then <c>DrawItemIcon(canvas, textures, c)</c>) are routed through
/// <see cref="IsIcon"/> and <see cref="DrawIcon"/>; any other control goes on to the game's own methods unchanged.
/// </summary>
static class ThemeHook
{
    const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    static readonly Type? Windows = AccessTools.TypeByName("Meitou.Game.Ui.Hud.MeitouInventoryWindows");
    static readonly Type? Painter = AccessTools.TypeByName("Meitou.Game.Ui.Hud.MeitouControlPainter");
    static readonly Type? Interface = AccessTools.TypeByName("Meitou.Game.PlayerInterface");
    static readonly MethodInfo? DrawScreen = Windows?.GetMethod("DrawScreen", Any);
    static readonly MethodInfo? IsItemIcon = Windows?.GetMethod("IsItemIcon", Any);
    static readonly MethodInfo? DrawItemIcon = Windows?.GetMethod("DrawItemIcon", Any);

    static Func<UiControl, bool>? gameIsIcon;
    static Action<object, object?, UiControl>? gameDrawIcon;
    static Action<object, object, object?, UiControl>? paintImage;        // canvas, player, textures, control
    static Action<object, UiControl>? fillRect;                            // canvas, control: its Background, square
    static Action<object, UiControl, float>? drawText;                     // canvas, control, scale

    [ThreadStatic] static object? player;
    [ThreadStatic] static float scale;
    static Action<string> logError = _ => { };
    static bool off;

    /// <summary>Null when patched, else why the Meitou theme gets no marks (the classic theme is unaffected).</summary>
    internal static string? Install(Harmony harmony, Action<string> error)
    {
        logError = error;
        if (Windows is null || DrawScreen is null || IsItemIcon is null || DrawItemIcon is null || Painter is null || Interface is null)
            return "this Meitou has no MeitouInventoryWindows drawing to patch";
        try
        {
            gameIsIcon = (Func<UiControl, bool>)Delegate.CreateDelegate(typeof(Func<UiControl, bool>), IsItemIcon);
            gameDrawIcon = Build<Action<object, object?, UiControl>>(DrawItemIcon, null, 0, 1, 2);
            paintImage = BuildPaint();
            fillRect = BuildRect();
            drawText = BuildText();
        }
        catch (Exception e) { return $"the theme's drawing changed ({e.GetBaseException().Message})"; }
        harmony.Patch(DrawScreen, prefix: new HarmonyMethod(typeof(ThemeHook), nameof(BeforeScreen)), transpiler: new HarmonyMethod(typeof(ThemeHook), nameof(Route)));
        return null;
    }

    /// <summary>Parameter names match the game's (Harmony binds them by name).</summary>
    static void BeforeScreen(object player, float s)
    {
        ThemeHook.player = player;
        scale = s;
    }

    /// <summary>Replaces the one call of each icon method in DrawScreen; anything else stops the patch (the game changed).</summary>
    static IEnumerable<CodeInstruction> Route(IEnumerable<CodeInstruction> instructions)
    {
        var list = instructions.ToList();
        int isIcon = 0, drawIcon = 0;
        foreach (var i in list)
        {
            if (i.Calls(IsItemIcon!)) { i.operand = AccessTools.Method(typeof(ThemeHook), nameof(IsIcon)); isIcon++; }
            else if (i.Calls(DrawItemIcon!)) { i.operand = AccessTools.Method(typeof(ThemeHook), nameof(DrawIcon)); drawIcon++; }
        }
        if (isIcon != 1 || drawIcon != 1) throw new InvalidOperationException($"DrawScreen calls IsItemIcon {isIcon} and DrawItemIcon {drawIcon} times, not once each");
        return list;
    }

    internal static bool Ours(UiControl c) => c.Name.StartsWith(ItemCellHook.NamePrefix, StringComparison.Ordinal);

    internal static bool IsIcon(UiControl c) => (!off && Ours(c)) || gameIsIcon!(c);

    static void DrawIcon(object canvas, object? textures, UiControl c)
    {
        if (!Ours(c)) { gameDrawIcon!(canvas, textures, c); return; }
        PaintOurs(canvas, textures, c);
    }

    /// <summary>True once <see cref="Install"/> has built the painters (NUE's hook paints through them too).</summary>
    internal static bool Ready => paintImage is not null && !off;

    /// <summary>Called by <see cref="NueHook"/> before NUE paints a window's cells: the player and scale those cells are drawn at.</summary>
    internal static void SetFrame(object player, float s)
    {
        ThemeHook.player = player;
        scale = s;
    }

    /// <summary>Draws one of our controls with the theme's own painters: images, plain fills and text, as the classic theme does.</summary>
    internal static void PaintOurs(object canvas, object? textures, UiControl c)
    {
        if (off || player is not { } ui || paintImage is null || NueHook.IsAnchor(c)) return;
        try
        {
            switch (c.Type)
            {
                case "ImageBox": paintImage!(canvas, ui, textures, c); break;
                case "Widget": fillRect!(canvas, c); break;
                case "TextBox":
                    fillRect!(canvas, c);
                    drawText!(canvas, c, scale);
                    break;
            }
        }
        catch (Exception e)
        {
            off = true;
            logError($"marks off in the Meitou theme for this session after an error while drawing them: {e}");
        }
    }

    // ------------------------------------------------------------------ calls into the game's internal drawing, compiled once

    /// <summary>A static game method as a delegate of object parameters; <paramref name="map"/> says which delegate parameter feeds each game one.</summary>
    static T Build<T>(MethodInfo method, Func<ParameterExpression[], Expression[]>? args, params int[] map) where T : Delegate
    {
        var invoke = typeof(T).GetMethod("Invoke")!;
        var ps = invoke.GetParameters().Select(p => Expression.Parameter(p.ParameterType, p.Name)).ToArray();
        var gp = method.GetParameters();
        var values = args?.Invoke(ps) ?? map.Select((m, k) => (Expression)ps[m]).ToArray();
        var call = Expression.Call(method, values.Select((v, k) => Convert(v, gp[k].ParameterType)));
        return Expression.Lambda<T>(call, ps).Compile();
    }

    static Expression Convert(Expression e, Type to) => e.Type == to ? e : Expression.Convert(e, to);

    /// <summary><c>MeitouControlPainter.PaintImage(canvas, player.UiResources, textures, c, c.Bounds)</c>: atlas rect, tint and nine-slice as in the classic theme.</summary>
    static Action<object, object, object?, UiControl> BuildPaint()
    {
        var method = Painter!.GetMethod("PaintImage", Any) ?? throw new MissingMethodException("MeitouControlPainter.PaintImage");
        var resources = Interface!.GetField("UiResources", Any) ?? throw new MissingFieldException("PlayerInterface.UiResources");
        var gp = method.GetParameters();
        if (gp.Length < 5 || gp[3].ParameterType != typeof(UiControl) || gp[4].ParameterType != typeof(UiRect)) throw new MissingMethodException("PaintImage(canvas, resources, textures, control, rect, ...)");
        return Build<Action<object, object, object?, UiControl>>(method, ps =>
        {
            var list = new List<Expression>
            {
                ps[0], Expression.Field(Convert(ps[1], Interface), resources), ps[2], ps[3], Expression.Property(ps[3], nameof(UiControl.Bounds)),
            };
            for (int k = 5; k < gp.Length; k++) list.Add(Expression.Constant(gp[k].DefaultValue, gp[k].ParameterType));
            return [.. list];
        });
    }

    /// <summary><c>canvas.Renderer.Rect(c.Bounds, c.Background)</c>: a square fill, like the classic theme's plain widget.</summary>
    static Action<object, UiControl> BuildRect()
    {
        var canvasType = DrawItemIcon!.GetParameters()[0].ParameterType;
        var rendererProperty = canvasType.GetProperty("Renderer", Any) ?? throw new MissingMemberException("KitCanvas.Renderer");
        var rect = rendererProperty.PropertyType.GetMethods(Any).FirstOrDefault(m => m.Name == "Rect" && m.GetParameters() is { Length: >= 2 } p
            && p[0].ParameterType == typeof(UiRect) && p[1].ParameterType == typeof(Vector4)) ?? throw new MissingMethodException("MeitouUiRenderer.Rect");
        var canvas = Expression.Parameter(typeof(object));
        var c = Expression.Parameter(typeof(UiControl));
        var gp = rect.GetParameters();
        var args = new List<Expression> { Expression.Property(c, nameof(UiControl.Bounds)), Expression.Property(c, nameof(UiControl.Background)) };
        for (int k = 2; k < gp.Length; k++) args.Add(Expression.Constant(gp[k].DefaultValue, gp[k].ParameterType));
        var call = Expression.Call(Expression.Property(Convert(canvas, canvasType), rendererProperty), rect, args);
        return Expression.Lambda<Action<object, UiControl>>(call, canvas, c).Compile();
    }

    /// <summary><c>DrawAlignedText(canvas, c, paperInk: false, s)</c>: the window's own text drawing (font, alignment, colour).</summary>
    static Action<object, UiControl, float> BuildText()
    {
        var method = Windows!.GetMethod("DrawAlignedText", Any) ?? throw new MissingMethodException("MeitouInventoryWindows.DrawAlignedText");
        return Build<Action<object, UiControl, float>>(method, ps => [ps[0], ps[1], Expression.Constant(false), ps[2]]);
    }
}
