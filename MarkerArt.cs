using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;

namespace ItemMarkers;

/// <summary>The settings that change how markers look (not which items get them). An unknown choice is drawn as the default one.</summary>
readonly record struct MarkerLook(string Background, string Outline, string Mark, string Palette, int MarkerSize, int Opacity, bool AtlasReady)
{
    public float Alpha => Math.Clamp(Opacity, 0, 100) / 100f;
    public float Size => Math.Clamp(MarkerSize, 8, 24);
}

/// <summary>
/// How markers look: the palettes, which atlas sprite each grade gets, and where every marker sits in a cell. It reads no game state, so the checks
/// run it on synthetic cells. The overlay decides what an item is (grade, statuses); this decides what that looks like.
/// </summary>
static class MarkerArt
{
    public const string None = "None";
    public const string RisingLight = "Rising light", Diagonal = "Diagonal", GlowingEdge = "Glowing edge";
    public const string FullOutline = "Full", CornersOutline = "Corners", ClassicOutline = "Classic";
    public const string StarsMark = "Stars", NumberMark = "Number";
    public const string KenshiPalette = "Kenshi", RpgPalette = "Classic RPG", TooltipPalette = "Game tooltip", ContrastPalette = "High contrast";
    public static readonly string[] BackgroundNames = [RisingLight, Diagonal, GlowingEdge, None];
    public static readonly string[] OutlineNames = [FullOutline, CornersOutline, ClassicOutline, None];
    public static readonly string[] MarkNames = [StarsMark, NumberMark, None];
    public static readonly string[] PaletteNames = [KenshiPalette, RpgPalette, TooltipPalette, ContrastPalette];
    public const string KindsIconAndFrame = "Icon and frame", KindsIcon = "Icon only", KindsOff = "Off";
    public static readonly string[] KindNames = [KindsIconAndFrame, KindsIcon, KindsOff];

    /// <summary>
    /// Blueprint families, by colour: weapons, armour, gear (crossbows and backpacks), robotics, buildings, supplies. Green, yellow and blue keep the
    /// game's own meaning (it prints armour blueprints on green paper, crossbows and backpacks on yellow, everything else on blue), so supplies, the
    /// rest, stay pale. Each family's colour is drawn as the frame and icon over the game's own paper, so a blueprint still looks like a blueprint,
    /// and is chosen to stand out on that paper.
    /// </summary>
    public static readonly string[] FamilyNames = ["weapons", "armour", "gear", "robotics", "buildings", "supplies"];
    public static readonly Vector4[] FamilyBright = [Hex("#ff6450"), Hex("#9cf58a"), Hex("#a8d8ff"), Hex("#3fe0c8"), Hex("#ffb347"), Hex("#e8dcc0")];

    /// <summary>
    /// Each kind's family, in the overlay's BlueprintKind order: weapon, armour, crossbow, robotics, building (homes, furniture, tents), parts, backpack,
    /// defence, power, farming, mining, workshop, medicine, food, ammo. Each kind has its own icon shape.
    /// </summary>
    public static readonly int[] KindFamily = [0, 1, 2, 3, 4, 5, 2, 4, 4, 4, 4, 4, 5, 5, 5];
    public static readonly string[] KindControlNames = ["kind-weapon", "kind-armour", "kind-crossbow", "kind-robotics", "kind-building", "kind-item", "kind-backpack",
        "kind-defence", "kind-power", "kind-farming", "kind-mining", "kind-workshop", "kind-medicine", "kind-food", "kind-ammo"];
    /// <summary>A kind's bright colour (its family's), as drawn on the game's own paper.</summary>
    public static Vector4 KindColour(int kind) => FamilyBright[KindFamily[kind]];

    /// <summary>
    /// One colour per grade 0..5. Kenshi: the tooltip's hue order (grey, bone, teal, green, gold) muted toward the game's rust-and-bone interface, with an
    /// ember colour for grade 5 so it no longer shares grade 4's yellow. Classic RPG: grey, white, green, blue, purple, orange. Game tooltip: the
    /// tooltip's own colours (4 and 5 the same, as in the game). High contrast: Okabe-Ito colours, which stay apart for the common
    /// colour-vision deficiencies.
    /// </summary>
    static readonly Vector4[][] Palettes =
    [
        [Hex("#7d776f"), Hex("#d2c5aa"), Hex("#4fa8c8"), Hex("#6fd58f"), Hex("#f0c63c"), Hex("#ff8a3d")],
        [Hex("#8c8c8c"), Hex("#e2ded6"), Hex("#5fc46a"), Hex("#4f93f0"), Hex("#b070f0"), Hex("#ff9a2e")],
        [Hex("#666666"), Hex("#d9ccbf"), Hex("#4099b3"), Hex("#66fc80"), Hex("#fceb0d"), Hex("#fceb0d")],
        [Hex("#a0a0a0"), Hex("#f2f2f2"), Hex("#56b4e9"), Hex("#00b88a"), Hex("#f0e442"), Hex("#e5562a")],
    ];

    /// <summary>Status badge colours in the overlay's status order: stolen, uniform, learned blueprint, known map, bought back, sold back.</summary>
    public static readonly Vector4[] StatusColours = [Hex("#ef6a5c"), Hex("#5cb8e6"), Hex("#a6d36a"), Hex("#c49cf0"), Hex("#4fd1b5"), Hex("#f5a65b")];
    static readonly string[] StatusCodes = ["!", "U", "K", "M", "B", "S"];
    static readonly string[] StatusControlNames = [.. StatusCodes.Select(c => "status-" + c)];

    public static Vector4 GradeColour(string palette, int rank)
    {
        int p = Array.IndexOf(PaletteNames, palette);
        return Palettes[p < 0 ? 0 : p][Math.Clamp(rank, 0, 5)];
    }

    /// <summary>A pale tint of a grade's colour, for the stars and gems: they must show on a background of that same colour.</summary>
    public static Vector4 Pale(Vector4 colour, float white) => Vector4.Lerp(colour, new Vector4(1, 1, 1, colour.W), white);

    /// <summary>
    /// Which frame set to draw at a UI scale: compact (drawn for 2/3, 720p and Steam Deck) below 0.82, 1x up to 1.25 (1080p), 2x above (1440p, 4K).
    /// The atlas has no mipmaps, so a frame drawn near its own size keeps its single-pixel lines; a shrunk one blurs them.
    /// </summary>
    public static int FrameDensity(float scale) => scale < 0.82f ? 0 : scale < 1.25f ? 1 : 2;

    /// <summary>Which star and badge set to draw at <paramref name="unit"/> screen pixels per logical pixel: 1x, or 2x from 1.25.</summary>
    public static int SpriteDensity(float unit) => unit >= 1.25f ? 1 : 0;

    public static float SafeScale(float scale) => float.IsFinite(scale) ? Math.Clamp(scale, 0.5f, 4f) : 1f;

    /// <summary>The largest rectangle of whole pixels inside <paramref name="r"/>: 1-pixel lines land on pixels instead of blurring across two.</summary>
    public static UiRect Snap(UiRect r)
    {
        float x0 = MathF.Ceiling(r.X - 0.01f), y0 = MathF.Ceiling(r.Y - 0.01f);
        float x1 = MathF.Floor(r.X + r.Width + 0.01f), y1 = MathF.Floor(r.Y + r.Height + 0.01f);
        return x1 > x0 && y1 > y0 ? new(x0, y0, x1 - x0, y1 - y0) : r;
    }

    /// <summary>The cell as far as it is visible: every marker is clipped to it.</summary>
    public static UiRect VisibleClip(UiRect cell, UiRect? clip) => clip is { } c ? c.Intersect(cell) : cell;

    // ------------------------------------------------------------------ grade

    /// <summary>
    /// The grade's markers for <paramref name="cell"/>: the background goes to <paramref name="under"/> (under the item's icon), the outline and the
    /// stars or number to <paramref name="over"/>. <paramref name="chargeBar"/>: the cell shows a charge line at its bottom.
    /// <paramref name="badges"/>: the status badges already placed, which a number never covers.
    /// </summary>
    public static void AddGrade(List<UiControl> under, List<UiControl> over, UiRect cell, UiRect? clip, float uiScale, int rank, Vector4 colour, MarkerLook look,
        bool chargeBar, List<UiControl> badges)
    {
        float scale = SafeScale(uiScale);
        rank = Math.Clamp(rank, 0, 5);
        if (!look.AtlasReady)
        {
            ClassicBorder(over, cell, clip, scale, colour, look);
            FallbackNumber(over, cell, clip, scale, rank, colour, look);
            return;
        }
        var box = Snap(cell);
        var visible = VisibleClip(cell, clip);
        int d = FrameDensity(scale);
        bool room = box.Width >= 6 && box.Height >= 6, classic = look.Outline == ClassicOutline;
        if (room && look.Background != None) AddBackground(under, box, visible, scale, d, rank, colour, look, classic);
        bool gems = false;
        if (classic) ClassicBorder(over, cell, clip, scale, colour, look);
        else if (room && look.Outline != None)
        {
            var line = look.Outline == CornersOutline ? Atlas.Corners : Atlas.Outline;
            over.Add(Sprite("grade-outline", box, line[d][rank], colour, look.Alpha, scale, visible, nineSlice: true));
            if (gems = rank == 5) over.Add(Sprite("grade-gems", box, Atlas.Gems[d][0], Pale(colour, 0.45f), look.Alpha, scale, visible, nineSlice: true));
        }
        float inset = gems ? GemReach(box, scale) : 0;
        if (look.Mark == NumberMark) AddNumber(over, box, visible, scale, rank, colour, look, chargeBar, inset, badges);
        else if (look.Mark != None) AddStars(over, box, visible, scale, rank, colour, look, chargeBar, inset);
    }

    /// <summary>
    /// The background in the grade's shape (square with the Classic outline). A ramp is stretched over the whole cell and dark corners cut it to
    /// shape, because a nine-sliced ramp would bend; a glow has its shape in its own sprite.
    /// </summary>
    static void AddBackground(List<UiControl> under, UiRect box, UiRect visible, float scale, int d, int rank, Vector4 colour, MarkerLook look, bool square)
    {
        bool shaped = rank >= 2;
        if (look.Background == GlowingEdge)
        {
            var glow = square && shaped ? Atlas.SquareGlow[d][rank - 2] : Atlas.Glow[d][rank];
            under.Add(Sprite(ItemCellHook.UnderName + "glow", box, glow, colour, look.Alpha, scale, visible, nineSlice: true));
            return;
        }
        var ramp = (look.Background == Diagonal ? Atlas.Diagonal : Atlas.Rise)[0][rank];
        under.Add(Sprite(ItemCellHook.UnderName + "ramp", box, ramp, colour, look.Alpha, 0, visible, nineSlice: false));
        if (shaped && !square) under.Add(Sprite(ItemCellHook.UnderName + "corners", box, Atlas.Matte[d][rank - 2], Vector4.One, look.Alpha, scale, visible, nineSlice: true));
    }

    /// <summary>How far from the cell's side Masterwork's corner gems reach, outline included (a small cell squeezes its corners).</summary>
    static float GemReach(UiRect box, float scale)
    {
        const float border = 12, gem = 7.4f;
        return MathF.Ceiling(gem * Math.Min(scale, box.Width / (2 * border)));
    }

    static float ChargeLift(bool chargeBar, float scale) => chargeBar ? Math.Max(3, 3 * scale) + 2 : 0;

    /// <summary>One star per grade step in the bottom-left corner, shrunk to fit the cell; raised above a charge line and right of a gem.</summary>
    static void AddStars(List<UiControl> over, UiRect box, UiRect visible, float scale, int rank, Vector4 colour, MarkerLook look, bool chargeBar, float inset)
    {
        int count = rank;
        if (count == 0) return;
        float size = scale * look.Size / 14f;
        float pad = MathF.Round(look.Outline == None ? Math.Max(1, 2 * scale) : Math.Max(2, 3.5f * scale));
        float left = Math.Max(pad, inset);
        var strip = Atlas.Pips[0][count - 1];
        float available = box.Width - left - pad;
        float fit = Math.Min(size, Math.Min(available / strip.LogicalWidth, box.Height * 0.32f / strip.LogicalHeight));
        if (fit * strip.LogicalHeight < 3)
        {
            // Too small for every star: one star still says "graded"; the outline's shape keeps the rest.
            count = 1;
            strip = Atlas.Pips[0][0];
            fit = Math.Min(size, Math.Min(available / strip.LogicalWidth, box.Height * 0.32f / strip.LogicalHeight));
            if (fit * strip.LogicalHeight < 2.5f) return;
        }
        var sprite = Atlas.Pips[SpriteDensity(fit)][count - 1];
        float w = MathF.Round(sprite.LogicalWidth * fit), h = MathF.Round(sprite.LogicalHeight * fit);
        var at = new UiRect(box.X + left, MathF.Round(box.Y + box.Height - pad - ChargeLift(chargeBar, scale) - h), w, h);
        if (at.Y < box.Y + 1 || at.X + at.Width > box.X + box.Width) return;
        over.Add(Sprite("grade-pips", at, sprite, Pale(colour, 0.55f), look.Alpha, fit, visible, nineSlice: false));
    }

    /// <summary>
    /// The grade's number in the bottom-left corner. It shrinks only where it would touch a status badge, and is left out below 5 pixels: a tiny
    /// item may lose its number, never a status.
    /// </summary>
    static void AddNumber(List<UiControl> over, UiRect box, UiRect visible, float scale, int rank, Vector4 colour, MarkerLook look, bool chargeBar, float inset, List<UiControl> badges)
    {
        float side = Math.Min(Math.Clamp(look.Size * scale, 7, 28), Math.Min(box.Width, box.Height) / 2.4f);
        float gap = Math.Min(Math.Max(1, scale), side / 4);
        float x = box.X + Math.Max(gap, inset), bottom = box.Y + box.Height - gap - ChargeLift(chargeBar, scale);
        side = Math.Min(side, Math.Min(box.X + box.Width - x, bottom - box.Y));
        foreach (var badge in badges)
            if (x + side > badge.Bounds.X && x < badge.Bounds.X + badge.Bounds.Width)
                side = Math.Min(side, bottom - (badge.Bounds.Y + badge.Bounds.Height));
        if (side < 5) return;
        NumberBox(over, new(x, bottom - side, side, side), visible, side, rank, colour, look);
    }

    // ------------------------------------------------------------------ blueprint kinds

    /// <summary>
    /// A blueprint's kind: its icon in the bottom-right corner. <paramref name="mode"/> is a <see cref="KindNames"/> choice. Icon and frame draws a frame
    /// and the icon in the family's colour over the game's paper (an earlier test that covered the paper in the colour hid the blueprint drawing);
    /// Icon only draws just the icon. Everything is drawn over
    /// the item: the game's blueprint picture covers the whole cell, so a background would not show. The icon shrinks to stay clear of the status
    /// badges and is left out below 6 pixels.
    /// </summary>
    public static void AddKind(List<UiControl> over, UiRect cell, UiRect? clip, float uiScale, int kind, MarkerLook look, string mode, List<UiControl> badges)
    {
        if (!look.AtlasReady || (uint)kind >= (uint)KindFamily.Length || mode == KindsOff) return;
        if (Array.IndexOf(KindNames, mode) < 0) mode = KindsIconAndFrame;
        float scale = SafeScale(uiScale);
        var box = Snap(cell);
        if (box.Width < 6 || box.Height < 6) return;
        var visible = VisibleClip(cell, clip);
        int family = KindFamily[kind];
        var tint = FamilyBright[family];
        if (mode == KindsIconAndFrame)
            over.Add(Sprite("kind-frame", box, Atlas.Outline[FrameDensity(scale)][1], tint, look.Alpha, scale, visible, nineSlice: true));
        var logical = Atlas.Kinds[0][kind];
        float pad = MathF.Round(Math.Min(Math.Max(1, 2 * scale), Math.Min(box.Width, box.Height) * 0.08f));
        float unit = Math.Min(scale * look.Size / 14f * 1.2f, Math.Min(box.Width, box.Height) * 0.58f / logical.LogicalHeight);
        float right = box.X + box.Width - pad, bottom = box.Y + box.Height - pad;
        float side = MathF.Round(logical.LogicalHeight * unit);
        foreach (var badge in badges)
            if (right - side < badge.Bounds.X + badge.Bounds.Width && right > badge.Bounds.X)
                side = Math.Min(side, MathF.Floor(bottom - (badge.Bounds.Y + badge.Bounds.Height) - 1));
        if (side < 6) return;
        unit = side / logical.LogicalHeight;
        var sprite = Atlas.Kinds[SpriteDensity(unit)][kind];
        over.Add(Sprite(KindControlNames[kind], new(right - side, bottom - side, side, side), sprite, tint, look.Alpha, unit, visible, nineSlice: false));
    }

    // ------------------------------------------------------------------ statuses

    /// <summary>
    /// A badge per active status in the top-right corner, right to left in priority order, each in its own colour and with its own letter (stolen is a
    /// warning triangle). Badges shrink to fit; any that still do not fit become a "+N" badge, so no state is dropped without a sign.
    /// </summary>
    public static void AddStatuses(List<UiControl> controls, UiRect cell, UiRect? clip, float uiScale, ReadOnlySpan<bool> active, ReadOnlySpan<int> order, MarkerLook look)
    {
        Span<int> kinds = stackalloc int[order.Length];
        int count = 0;
        foreach (int kind in order) if (active[kind]) kinds[count++] = kind;
        if (count == 0) return;
        float scale = SafeScale(uiScale);
        if (!look.AtlasReady)
        {
            ClassicStatuses(controls, cell, clip, scale, active, order, look);
            return;
        }
        var box = Snap(cell);
        var visible = VisibleClip(cell, clip);
        float alpha = look.Alpha;
        float pad = MathF.Round(Math.Min(Math.Max(1, 2 * scale), Math.Min(box.Width, box.Height) * 0.12f));
        float gap = MathF.Round(Math.Max(1, scale));
        float available = box.Width - 2 * pad;
        Span<int> widths = stackalloc int[count];
        int tallest = Atlas.Overflow[0][0].LogicalHeight;
        for (int i = 0; i < count; i++)
        {
            widths[i] = Atlas.Chips[0][kinds[i]].LogicalWidth;
            tallest = Math.Max(tallest, Atlas.Chips[0][kinds[i]].LogicalHeight);
        }
        // unit: screen pixels per logical pixel of a badge (an 11-pixel badge at 1080p and the default size), never taller than the cell allows
        float tallestUnit = (box.Height - 2 * pad - 0.5f) / tallest;
        float unit = Math.Min(Math.Min(scale * look.Size / 14f, box.Height * 0.45f / ChipHeight), tallestUnit);
        float smallest = Math.Min(Math.Max(6f / ChipHeight, unit * 0.72f), tallestUnit);
        int shown = Layout(widths, ref unit, smallest, available, gap);
        if (unit * ChipHeight < 5) return;
        int d = SpriteDensity(unit);
        float x = box.X + box.Width - pad, y = box.Y + pad;
        for (int i = 0; i < shown; i++)
        {
            var sprite = Atlas.Chips[d][kinds[i]];
            float w = MathF.Round(sprite.LogicalWidth * unit), h = MathF.Round(sprite.LogicalHeight * unit);
            x -= w;
            controls.Add(Sprite(StatusControlNames[kinds[i]], new(x, y, w, h), sprite, StatusColours[kinds[i]], alpha, unit, visible, nineSlice: false));
            x -= gap;
        }
        if (shown < count)
        {
            var more = Atlas.Overflow[d][Math.Min(count - shown, 5) - 1];
            float w = MathF.Round(more.LogicalWidth * unit), h = MathF.Round(more.LogicalHeight * unit);
            controls.Add(Sprite("status-more", new(x - w, y, w, h), more, Hex("#e8dcc4"), alpha, unit, visible, nineSlice: false));
        }
    }

    static int ChipHeight => Atlas.Chips[0][1].LogicalHeight;

    /// <summary>
    /// How many badges of logical <paramref name="widths"/> fit in <paramref name="available"/> pixels: the size (<paramref name="unit"/>, pixels per logical
    /// pixel) shrinks toward <paramref name="smallest"/> first; the badges that still do not fit go into one "+N" badge at the end of the row.
    /// </summary>
    internal static int Layout(ReadOnlySpan<int> widths, ref float unit, float smallest, float available, float gap)
    {
        static float Row(ReadOnlySpan<int> w, int n, float u, float gap)
        {
            float total = 0;
            for (int i = 0; i < n; i++) total += MathF.Round(w[i] * u) + (i > 0 ? gap : 0);
            return total;
        }
        for (float u = unit; u >= smallest - 0.001f; u -= 0.02f)
            if (Row(widths, widths.Length, u, gap) <= available) { unit = u; return widths.Length; }
        unit = smallest;
        float more = MathF.Round(Atlas.Overflow[0][0].LogicalWidth * unit);
        for (int shown = widths.Length - 1; shown >= 0; shown--)
            if (Row(widths, shown, unit, gap) + (shown > 0 ? gap : 0) + more <= available) return shown;
        // Not even the "+N" badge fits: it shrinks to the width there is (the caller draws nothing once it is too small to read).
        unit = Math.Max(0, MathF.Floor(available) / Atlas.Overflow[0][0].LogicalWidth);
        return 0;
    }

    // ------------------------------------------------------------------ flat parts: the Classic outline, the number, and the fallback without the atlas

    /// <summary>The first version's flat border: every grade has the same shape.</summary>
    static void ClassicBorder(List<UiControl> controls, UiRect cell, UiRect? clip, float scale, Vector4 colour, MarkerLook look)
    {
        var r = cell;
        float unit = Math.Min(Math.Max(1, scale * 2), Math.Min(r.Width, r.Height) / 5);
        if (unit <= 0) return;
        var frame = colour with { W = 0.9f * look.Alpha };
        Flat(controls, "grade-top", new(r.X, r.Y, r.Width, unit), frame, cell, clip);
        Flat(controls, "grade-bottom", new(r.X, r.Y + r.Height - unit, r.Width, unit), frame, cell, clip);
        Flat(controls, "grade-left", new(r.X, r.Y, unit, r.Height), frame, cell, clip);
        Flat(controls, "grade-right", new(r.X + r.Width - unit, r.Y, unit, r.Height), frame, cell, clip);
    }

    /// <summary>The fallback's number, top left as in the first version (its status strip may cover it).</summary>
    static void FallbackNumber(List<UiControl> controls, UiRect r, UiRect? clip, float scale, int rank, Vector4 colour, MarkerLook look)
    {
        float side = Math.Min(Math.Clamp(look.Size * scale, 7, 28), Math.Min(r.Width, r.Height) / 2.4f);
        if (side < 2) return;
        float gap = Math.Min(Math.Max(1, scale), side / 4);
        var area = new UiRect(r.X + gap, r.Y + gap, side, side).Intersect(r).Intersect(clip ?? r);
        if (area.Width > 0 && area.Height > 0) NumberBox(controls, area, VisibleClip(r, clip), side, rank, colour, look);
    }

    /// <summary>The box a number of text scale 1 fits in with its line above and below (seen in game: smaller boxes cut the digit off).</summary>
    internal const float NumberSide = 21.5f;

    static void NumberBox(List<UiControl> controls, UiRect area, UiRect clip, float side, int rank, Vector4 colour, MarkerLook look) =>
        controls.Add(new("grade-number", "TextBox", area, rank.ToString(CultureInfo.InvariantCulture), "", "", true, CenteredText,
            BadgeBackground with { W = BadgeBackground.W * look.Alpha }, TextColour: colour with { W = look.Alpha }, Pickable: false,
            TextScale: side / NumberSide, Clip: clip));

    static void ClassicStatuses(List<UiControl> controls, UiRect cell, UiRect? clip, float scale, ReadOnlySpan<bool> active, ReadOnlySpan<int> order, MarkerLook look)
    {
        var r = cell;
        int count = 0;
        foreach (int kind in order) if (active[kind]) count++;
        float alpha = look.Alpha;
        float gap = Math.Min(Math.Max(0.25f, scale * 0.5f), Math.Min(r.Width, r.Height) / (count + 3));
        float width = Math.Max(0, (r.Width - gap * (count + 1)) / count);
        float height = Math.Min(Math.Max(2, 9 * scale), r.Height * 0.35f);
        if (height <= 0) return;
        var codes = new System.Text.StringBuilder(count);
        int i = 0;
        foreach (int kind in order)
        {
            if (!active[kind]) continue;
            codes.Append(StatusCodes[kind]);
            if (width > 0) Flat(controls, $"status-{StatusCodes[kind]}-swatch", new(r.X + gap + i * (width + gap), r.Y + gap, width, height), StatusColours[kind] with { W = alpha }, cell, clip);
            i++;
        }
        float labelY = r.Y + gap + height;
        float labelHeight = Math.Min(height, Math.Max(0, r.Y + r.Height - gap - labelY));
        if (labelHeight <= 0) return;
        controls.Add(new("badge-status-codes", "TextBox", new(r.X + gap, labelY, Math.Max(0, r.Width - 2 * gap), labelHeight), codes.ToString(), "", "", true, CenteredText,
            BadgeBackground with { W = BadgeBackground.W * alpha }, TextColour: new Vector4(1, 1, 1, alpha), Pickable: false, TextScale: Math.Min(0.58f * scale, labelHeight / 8),
            Clip: VisibleClip(cell, clip)));
    }

    static void Flat(List<UiControl> controls, string name, UiRect bounds, Vector4 colour, UiRect cell, UiRect? clip)
    {
        bounds = bounds.Intersect(cell);
        if (clip is { } c) bounds = bounds.Intersect(c);
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        controls.Add(new(name, "Widget", bounds, "", "", "", true, EmptyProperties, colour, Pickable: false, Clip: VisibleClip(cell, clip)));
    }

    static readonly Vector4 BadgeBackground = new(0.035f, 0.03f, 0.025f, 0.94f);
    static readonly IReadOnlyDictionary<string, string> CenteredText = new Dictionary<string, string> { ["TextAlign"] = "Center VCenter", ["FontName"] = "Kenshi_StandardFont_Medium" };
    static readonly IReadOnlyDictionary<string, string> EmptyProperties = new Dictionary<string, string>();

    // ------------------------------------------------------------------ atlas sprites

    /// <summary>
    /// An atlas sprite as an ImageBox tinted by <paramref name="colour"/>: nine-sliced frames keep their corners at <paramref name="unit"/> pixels per logical
    /// pixel whatever the cell's size; other sprites stretch to <paramref name="at"/>. Property sets are shared between cells (the painter matches by content).
    /// </summary>
    static UiControl Sprite(string name, UiRect at, AtlasSprite sprite, Vector4 colour, float alpha, float unit, UiRect clip, bool nineSlice)
    {
        var tint = new Vector4(colour.X, colour.Y, colour.Z, Math.Clamp(colour.W * alpha, 0, 1));
        return new(name, "ImageBox", at, "", "", "", true, Properties(sprite, tint, nineSlice ? unit : 0), Vector4.Zero, Pickable: false, Clip: clip);
    }

    readonly record struct PropertyKey(int X, int Y, int Width, int Height, int Colour, int Unit);
    static readonly ConcurrentDictionary<PropertyKey, IReadOnlyDictionary<string, string>> properties = new();

    static IReadOnlyDictionary<string, string> Properties(AtlasSprite sprite, Vector4 tint, float unit)
    {
        int packed = (int)(Byte(tint.X) | Byte(tint.Y) << 8 | Byte(tint.Z) << 16 | Byte(tint.W) << 24);
        var key = new PropertyKey(sprite.X, sprite.Y, sprite.Width, sprite.Height, packed, (int)MathF.Round(unit * 1000));
        if (properties.TryGetValue(key, out var known)) return known;
        if (properties.Count > 4096) properties.Clear();
        var made = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ImageTexture"] = Atlas.File,
            ["ImageRect"] = FormattableString.Invariant($"{sprite.X} {sprite.Y} {sprite.Width} {sprite.Height}"),
            ["Colour"] = FormattableString.Invariant($"{tint.X:0.###} {tint.Y:0.###} {tint.Z:0.###} {tint.W:0.###}"),
        };
        if (unit > 0 && sprite.Border > 0)
        {
            made["ImageBorder"] = sprite.Border.ToString(CultureInfo.InvariantCulture);
            made["ImageBorderScale"] = (unit / sprite.Density).ToString("0.####", CultureInfo.InvariantCulture);
        }
        properties[key] = made;
        return made;
    }

    static uint Byte(float v) => (uint)Math.Clamp((int)MathF.Round(v * 255), 0, 255);

    /// <summary>
    /// Null when the atlas beside the mod is the one this build was made with, else why not. A missing texture would make the game's painter throw while
    /// drawing, so without a usable atlas the mod draws a plain look instead.
    /// </summary>
    public static string? CheckAtlas(string folder)
    {
        try
        {
            string path = Path.Combine(folder, Atlas.File);
            if (!File.Exists(path)) return $"{Atlas.File} is missing from the mod folder";
            using var stream = File.OpenRead(path);
            Span<byte> head = stackalloc byte[24];
            if (stream.Read(head) != 24 || head[12] != 'I' || head[13] != 'H' || head[14] != 'D' || head[15] != 'R') return $"{Atlas.File} is not a PNG file";
            int width = head[16] << 24 | head[17] << 16 | head[18] << 8 | head[19];
            int height = head[20] << 24 | head[21] << 16 | head[22] << 8 | head[23];
            if (width != Atlas.Width || height != Atlas.Height) return $"{Atlas.File} is {width}x{height}, not the {Atlas.Width}x{Atlas.Height} this build expects";
            stream.Position = 0;
            string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)).ToLowerInvariant();
            return hash == Atlas.Sha256 ? null : $"{Atlas.File} does not match this build (reinstall the mod)";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"{Atlas.File} could not be read ({e.Message})";
        }
    }

    public static Vector4 Hex(string colour) => new(
        byte.Parse(colour.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255f,
        byte.Parse(colour.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255f,
        byte.Parse(colour.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255f, 1);
}
