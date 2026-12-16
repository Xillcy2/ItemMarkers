using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using ItemMarkers;
using Meitou.Data.Ui;

/// <summary>Checks of how markers look: the atlas, every style's geometry, the badge layout, the palettes and the Classic fallback.</summary>
static class ArtChecks
{
    static int checks;

    static void Check(bool condition, string message)
    {
        checks++;
        if (!condition) throw new InvalidOperationException(message);
    }

    static byte[] atlas = [];
    static readonly MarkerLook Default = new(MarkerArt.RisingLight, MarkerArt.FullOutline, MarkerArt.StarsMark, MarkerArt.KenshiPalette, 14, 100, true);

    public static int Run()
    {
        string root = PackageRoot();
        AtlasFile(root);
        atlas = Pixels(root);
        Sprites();
        Shapes();
        Ramps();
        OneColour();
        Geometry();
        Looks();
        Badges();
        BadgesWithMarks();
        Palettes();
        Fallback();
        Kinds();
        return checks;
    }

    static string PackageRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "ItemMarkers.csproj"))) return dir.FullName;
        throw new InvalidOperationException("package root (ItemMarkers.csproj) not found above the checks' folder");
    }

    // ------------------------------------------------------------------ atlas

    static void AtlasFile(string root)
    {
        Check(MarkerArt.CheckAtlas(root) is null, $"the packaged atlas must match Atlas.cs: {MarkerArt.CheckAtlas(root)}");
        string temp = Path.Combine(Path.GetTempPath(), "itemmarkers-atlas-check-" + Environment.ProcessId);
        Directory.CreateDirectory(temp);
        try
        {
            Check(MarkerArt.CheckAtlas(temp) is { } missing && missing.Contains("missing"), "a missing atlas must be reported");
            File.WriteAllBytes(Path.Combine(temp, Atlas.File), [1, 2, 3]);
            Check(MarkerArt.CheckAtlas(temp) is not null, "a file that is not a PNG must be refused");
            var bytes = File.ReadAllBytes(Path.Combine(root, Atlas.File));
            var wide = bytes.ToArray();
            wide[18] ^= 1;   // a real PNG header with another width
            File.WriteAllBytes(Path.Combine(temp, Atlas.File), wide);
            Check(MarkerArt.CheckAtlas(temp) is { } size && size.Contains("expects"), "an atlas of another size must be refused");
            bytes[^20] ^= 0x5a;   // a stale or damaged atlas of the right size
            File.WriteAllBytes(Path.Combine(temp, Atlas.File), bytes);
            Check(MarkerArt.CheckAtlas(temp) is { } stale && stale.Contains("does not match"), "an atlas from another build must be refused");
        }
        finally { Directory.Delete(temp, true); }
    }

    /// <summary>The atlas pixels (RGBA), read from the generator's own PNG layout: one IDAT, filter 0 on every row.</summary>
    static byte[] Pixels(string root)
    {
        var file = File.ReadAllBytes(Path.Combine(root, Atlas.File));
        int at = 8;
        using var idat = new MemoryStream();
        while (at < file.Length)
        {
            int length = file[at] << 24 | file[at + 1] << 16 | file[at + 2] << 8 | file[at + 3];
            string tag = System.Text.Encoding.ASCII.GetString(file, at + 4, 4);
            if (tag == "IDAT") idat.Write(file, at + 8, length);
            at += 12 + length;
        }
        idat.Position = 0;
        using var z = new ZLibStream(idat, CompressionMode.Decompress);
        using var raw = new MemoryStream();
        z.CopyTo(raw);
        var rows = raw.ToArray();
        var pixels = new byte[Atlas.Width * Atlas.Height * 4];
        for (int y = 0; y < Atlas.Height; y++)
        {
            Check(rows[y * (Atlas.Width * 4 + 1)] == 0, "the atlas rows must use PNG filter 0 (the generator's layout)");
            Array.Copy(rows, y * (Atlas.Width * 4 + 1) + 1, pixels, y * Atlas.Width * 4, Atlas.Width * 4);
        }
        return pixels;
    }

    static int A(int x, int y) => atlas[(y * Atlas.Width + x) * 4 + 3];
    static int G(int x, int y) => atlas[(y * Atlas.Width + x) * 4];

    static void Sprites()
    {
        var groups = new (string Name, AtlasSprite[][] Sprites, int Count)[]
        {
            ("Outline", Atlas.Outline, 6), ("Corners", Atlas.Corners, 6), ("Gems", Atlas.Gems, 1), ("Matte", Atlas.Matte, 4), ("Glow", Atlas.Glow, 6),
            ("SquareGlow", Atlas.SquareGlow, 4), ("Rise", Atlas.Rise, 6), ("Diagonal", Atlas.Diagonal, 6), ("Pips", Atlas.Pips, 5), ("Chips", Atlas.Chips, 6),
            ("Overflow", Atlas.Overflow, 5), ("Kinds", Atlas.Kinds, MarkerArt.KindFamily.Length),
        };
        var seen = new List<AtlasSprite>();
        foreach (var (name, byDensity, count) in groups)
        {
            bool ramp = name is "Rise" or "Diagonal", plate = !ramp && name is not ("Pips" or "Chips" or "Overflow" or "Kinds");
            float[] densities = plate ? [2f / 3, 1, 2] : ramp ? [1] : [1, 2];
            Check(byDensity.Length == densities.Length && byDensity.All(set => set.Length == count), $"{name}: {count} sprites at every density");
            for (int di = 0; di < densities.Length; di++)
                foreach (var s in byDensity[di])
                {
                    float d = densities[di];
                    Check(MathF.Abs(s.Density - d) < 0.001f && s.Width == (int)MathF.Round(s.LogicalWidth * d) && s.Height == (int)MathF.Round(s.LogicalHeight * d),
                        $"{name}: a density-{d} sprite is drawn at {d}x its logical size");
                    Check(s.X >= 2 && s.Y >= 2 && s.X + s.Width <= Atlas.Width - 2 && s.Y + s.Height <= Atlas.Height - 2, $"{name}: sprite and its gutter inside the atlas");
                    foreach (var other in seen)
                        Check(s.X + s.Width + 2 <= other.X || other.X + other.Width + 2 <= s.X || s.Y + s.Height + 2 <= other.Y || other.Y + other.Height + 2 <= s.Y,
                            $"{name}: sprites overlap or share a gutter (bilinear sampling would bleed)");
                    seen.Add(s);
                    int visible = 0;
                    for (int y = s.Y; y < s.Y + s.Height; y++) for (int x = s.X; x < s.X + s.Width; x++) if (A(x, y) > 40) visible++;
                    Check(visible > 0, $"{name}: a sprite has visible pixels");
                    for (int x = s.X - 1; x <= s.X + s.Width; x++)
                        foreach (int y in (int[])[s.Y - 1, s.Y + s.Height])
                        {
                            int ix = Math.Clamp(x, s.X, s.X + s.Width - 1), iy = Math.Clamp(y, s.Y, s.Y + s.Height - 1);
                            Check(ramp ? A(x, y) == A(ix, iy) && G(x, y) == G(ix, iy) : A(x, y) == 0, $"{name}: gutters repeat a ramp's edge and are transparent elsewhere");
                        }
                    for (int y = s.Y - 1; y <= s.Y + s.Height; y++)
                        foreach (int x in (int[])[s.X - 1, s.X + s.Width])
                        {
                            int ix = Math.Clamp(x, s.X, s.X + s.Width - 1), iy = Math.Clamp(y, s.Y, s.Y + s.Height - 1);
                            Check(ramp ? A(x, y) == A(ix, iy) && G(x, y) == G(ix, iy) : A(x, y) == 0, $"{name}: the side gutters too");
                        }
                    Check(plate == s.Border > 0, $"{name}: only plates are nine-sliced");
                    if (!plate) continue;
                    // The bands between the corners are stretched: every column (row) there must be the same, or a long item would smear.
                    int b = s.Border;
                    Check(b == (int)MathF.Round(12 * d) && 2 * b < s.Width && 2 * b < s.Height, $"{name}: the border leaves a middle band");
                    for (int y = s.Y; y < s.Y + s.Height; y++)
                        for (int x = s.X + b; x < s.X + s.Width - b; x++)
                            Check(A(x, y) == A(s.X + b, y) && (A(x, y) == 0 || G(x, y) == G(s.X + b, y)), $"{name}: top/bottom edge varies along its length at ({x},{y})");
                    for (int x = s.X; x < s.X + s.Width; x++)
                        for (int y = s.Y + b; y < s.Y + s.Height - b; y++)
                            Check(A(x, y) == A(x, s.Y + b) && (A(x, y) == 0 || G(x, y) == G(x, s.Y + b)), $"{name}: left/right edge varies along its length at ({x},{y})");
                    if (name is "Glow" or "SquareGlow") continue;
                    for (int y = s.Y + b; y < s.Y + s.Height - b; y++)
                        for (int x = s.X + b; x < s.X + s.Width - b; x++)
                            Check(A(x, y) == 0, $"{name}: the middle is clear (the item shows through)");
                }
        }
    }

    // ------------------------------------------------------------------ what the painter makes of a sprite

    /// <summary>The atlas at texel coordinates, linearly filtered as the game's painter samples it (straight alpha, no inset).</summary>
    static (float Grey, float Alpha) Linear(float u, float v)
    {
        u -= 0.5f; v -= 0.5f;
        int x = (int)MathF.Floor(u), y = (int)MathF.Floor(v);
        float fx = u - x, fy = v - y, g = 0, a = 0;
        for (int j = 0; j < 2; j++)
            for (int i = 0; i < 2; i++)
            {
                float w = (i == 0 ? 1 - fx : fx) * (j == 0 ? 1 - fy : fy);
                int px = Math.Clamp(x + i, 0, Atlas.Width - 1), py = Math.Clamp(y + j, 0, Atlas.Height - 1);
                g += w * G(px, py) / 255f;
                a += w * A(px, py) / 255f;
            }
        return (g, a);
    }

    /// <summary>A sprite drawn over w x h pixels at a UI scale, as UiPainter.DrawBorderedImage (or a plain stretch) does.</summary>
    static (float Grey, float Alpha)[] Paint(AtlasSprite s, int w, int h, float scale)
    {
        float Map(float at, float size, int start, int length)
        {
            if (s.Border == 0) return start + at / size * length;
            float edge = Math.Min(s.Border * scale / s.Density, size / 2);
            if (at < edge) return start + at / edge * s.Border;
            if (at >= size - edge) return start + length - (size - at) / edge * s.Border;
            return start + s.Border + (at - edge) / (size - 2 * edge) * (length - 2 * s.Border);
        }
        var result = new (float, float)[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                result[y * w + x] = Linear(Map(x + 0.5f, w, s.X, s.Width), Map(y + 0.5f, h, s.Y, s.Height));
        return result;
    }

    /// <summary>The smallest difference between any two pictures: the summed difference of their pixels, in whole pixels.</summary>
    static (float Area, string Pair) Closest(IReadOnlyList<float[]> pictures, int first)
    {
        var best = (Area: float.MaxValue, Pair: "");
        for (int i = 0; i < pictures.Count; i++)
            for (int j = i + 1; j < pictures.Count; j++)
            {
                float area = 0;
                for (int k = 0; k < pictures[i].Length; k++) area += MathF.Abs(pictures[i][k] - pictures[j][k]);
                if (area < best.Area) best = (area, $"grades {first + i} and {first + j}");
            }
        return best;
    }

    /// <summary>
    /// A glow's alpha inside its shape (240/255; it is 1 outside), so its alpha is exactly how much of a pixel the shape covers. Its brightness is
    /// not: the glow is brightest at its edge, where half-covered pixels would count as whole ones.
    /// </summary>
    const float Inside = 240f / 255;

    /// <summary>Without any colour or star, at 720p (UI scale exactly 2/3), each grade must be told apart by its shape.</summary>
    static void Shapes()
    {
        const float scale = 2f / 3, background = 16, line = 8;
        var worst = new Dictionary<string, (float Area, string Where)>();
        foreach (int cell in (int[])[16, 17])
            foreach (var (cw, ch) in ((int, int)[])[(1, 1), (7, 1), (3, 3)])
            {
                int w = cell * cw, h = cell * ch;
                int d = MarkerArt.FrameDensity(scale);
                float[] Alphas(AtlasSprite s) => [.. Paint(s, w, h, scale).Select(p => p.Alpha)];
                var solid = new float[w * h];
                Array.Fill(solid, 1f);
                var pictures = new Dictionary<string, (List<float[]> Grades, int First, float Limit)>
                {
                    ["background shape"] = ([solid, .. Atlas.Matte[d].Select(s => Alphas(s).Select(a => 1 - a).ToArray())], 1, background),
                    ["glow shape"] = ([.. Enumerable.Range(1, 5).Select(g => Paint(Atlas.Glow[d][g], w, h, scale)
                        .Select(p => Math.Clamp((1 - p.Alpha) / (1 - Inside), 0, 1)).ToArray())], 1, background),
                    ["Full line"] = ([.. Atlas.Outline[d].Select(Alphas)], 0, line),
                    ["Corners line"] = ([.. Atlas.Corners[d].Select(Alphas)], 0, line),
                };
                foreach (var (name, (grades, first, limit)) in pictures)
                {
                    var (area, pair) = Closest(grades, first);
                    Check(area >= limit, $"{name} on a {cw}x{ch} item of {cell}-pixel cells: {pair} differ by only {area:0.0} px (at least {limit})");
                    if (!worst.TryGetValue(name, out var known) || area < known.Area) worst[name] = (area, $"{pair}, {cw}x{ch}, {cell} px cells");
                    // The check must be able to fail: two grades with the same art are caught.
                    var same = grades.ToList();
                    same[^1] = same[^2];
                    Check(Closest(same, first).Area < limit, $"{name}: two grades sharing their art must fail the check");
                }
            }
        foreach (var (name, (area, where)) in worst) Console.WriteLine(FormattableString.Invariant($"720p, no colour: {name}, closest {where}: {area:0.0} px"));
    }

    /// <summary>A stretched ramp keeps its strength right to the cell's edges (a transparent gutter would fade them).</summary>
    static void Ramps()
    {
        foreach (var s in Atlas.Rise[0].Concat(Atlas.Diagonal[0]))
            foreach (var (w, h) in ((int, int)[])[(175, 25), (25, 25), (112, 16), (700, 100), (100, 700)])
            {
                var p = Paint(s, w, h, 1);
                Check(p.All(x => MathF.Abs(x.Alpha - 0.94f) < 0.01f), "a ramp is equally solid everywhere, edges included");
                for (int x = 0; x < w; x++)
                    Check(MathF.Abs(p[x].Grey - p[w + x].Grey) < 0.06f && MathF.Abs(p[(h - 1) * w + x].Grey - p[(h - 2) * w + x].Grey) < 0.06f, "and to the top and bottom");
                for (int y = 0; y < h; y++)
                    Check(MathF.Abs(p[y * w].Grey - p[y * w + 1].Grey) < 0.06f && MathF.Abs(p[y * w + w - 1].Grey - p[y * w + w - 2].Grey) < 0.06f, "a ramp's tone holds to the sides");
            }
        for (int g = 0; g < 6; g++)
        {
            var rise = Paint(Atlas.Rise[0][g], 25, 25, 1);
            Check(rise[24 * 25 + 12].Grey > rise[12].Grey + 0.15f, $"grade {g}: the rising light is bright at the bottom");
            var diagonal = Paint(Atlas.Diagonal[0][g], 25, 25, 1);
            Check(diagonal[0].Grey > diagonal[^1].Grey + 0.15f, $"grade {g}: the diagonal is bright at the top left");
        }
    }

    /// <summary>Grey texels and one tint: the dark and the light tone of a background cannot differ in hue.</summary>
    static void OneColour()
    {
        foreach (var s in Atlas.Rise.Concat(Atlas.Diagonal).Concat(Atlas.Glow).Concat(Atlas.SquareGlow).SelectMany(x => x))
            for (int y = s.Y; y < s.Y + s.Height; y++)
                for (int x = s.X; x < s.X + s.Width; x++)
                {
                    int i = (y * Atlas.Width + x) * 4;
                    Check(atlas[i] == atlas[i + 1] && atlas[i] == atlas[i + 2], "background texels are grey");
                }
        var custom = MarkerArt.Hex("#12ab9f");
        foreach (string background in MarkerArt.BackgroundNames)
            foreach (string outline in MarkerArt.OutlineNames)
                for (int rank = 0; rank <= 5; rank++)
                    foreach (var colour in MarkerArt.PaletteNames.Select(p => MarkerArt.GradeColour(p, rank)).Append(custom))
                    {
                        var (under, _) = Draw(new UiRect(0, 0, 75, 75), 1, rank, colour, Default with { Background = background, Outline = outline });
                        var tinted = under.Where(c => c.Name != "under-corners").ToList();
                        Check(tinted.Count == (background == MarkerArt.None ? 0 : 1), $"{background}: one tinted background");
                        foreach (var c in tinted)
                            Check(c.Properties["Colour"] == FormattableString.Invariant($"{colour.X:0.###} {colour.Y:0.###} {colour.Z:0.###} 1"), "a background's one tint is the grade's colour");
                    }
    }

    // ------------------------------------------------------------------ geometry

    static readonly float[] Scales = [0.5f, 2f / 3, 1f, 4f / 3, 2f, 4f];
    static readonly int[] Order = [0, 1, 2, 3, 4, 5];

    static (List<UiControl> Under, List<UiControl> Over) Draw(UiRect cell, float scale, int rank, Vector4 colour, MarkerLook look, bool charge = false, int statuses = 0, UiRect? clip = null)
    {
        Span<bool> active = stackalloc bool[6];
        for (int i = 0; i < 6; i++) active[i] = (statuses >> i & 1) == 1;
        List<UiControl> under = [], over = [], badges = [];
        MarkerArt.AddStatuses(badges, cell, clip, scale, active, Order, look);
        MarkerArt.AddGrade(under, over, cell, clip, scale, rank, colour, look, charge, badges);
        over.AddRange(badges);
        return (under, over);
    }

    static bool Overlap(UiRect a, UiRect b) =>
        a.X + a.Width > b.X + 0.01f && b.X + b.Width > a.X + 0.01f && a.Y + a.Height > b.Y + 0.01f && b.Y + b.Height > a.Y + 0.01f;

    static void Geometry()
    {
        var rng = new Random(20261130);
        int trial = 0;
        foreach (string background in MarkerArt.BackgroundNames)
            foreach (string outline in MarkerArt.OutlineNames)
                foreach (string mark in MarkerArt.MarkNames)
                    foreach (string palette in MarkerArt.PaletteNames)
                        for (int rank = 0; rank <= 5; rank++)
                            for (int mask = 0; mask < 64; mask++, trial++)
                            {
                                float scale = Scales[rng.Next(Scales.Length)];
                                bool real = rng.Next(2) == 0;
                                float w = real ? MathF.Round(25 * scale) * rng.Next(1, 9) : 4 + rng.NextSingle() * 380, h = real ? MathF.Round(25 * scale) * rng.Next(1, 6) : 4 + rng.NextSingle() * 190;
                                var cell = new UiRect(rng.NextSingle() * 1500, rng.NextSingle() * 900, w, h);
                                UiRect? clip = rng.Next(3) switch { 0 => null, 1 => cell, _ => new UiRect(cell.X + rng.NextSingle() * w * 0.5f, cell.Y - 5, w, h * rng.NextSingle()) };
                                var look = new MarkerLook(background, outline, mark, palette, rng.Next(8, 25), rng.Next(40, 101), trial % 13 != 0);
                                var (under, over) = Draw(cell, scale, rank, MarkerArt.GradeColour(palette, rank), look, rng.Next(5) == 0, mask, clip);
                                string what = $"({background}, {outline}, {mark}, grade {rank}, statuses {mask}, scale {scale}, cell {cell})";
                                Check(under.All(c => c.Name.StartsWith("under-", StringComparison.Ordinal)) && !over.Any(c => c.Name.StartsWith("under-", StringComparison.Ordinal)), $"only background parts go under the icon {what}");
                                Check(under.Count <= 2 && over.Count(c => c.Type == "ImageBox" && c.Name.StartsWith("grade-", StringComparison.Ordinal)) <= 3, $"few controls per item {what}");
                                foreach (var c in under.Concat(over)) One(c, cell, clip, look, what);
                                if (!look.AtlasReady) continue;
                                if (over.FirstOrDefault(c => c.Name == "grade-number") is { } number)
                                {
                                    Check(number.Caption == rank.ToString(CultureInfo.InvariantCulture) && number.Bounds.Width >= 5, $"the number is the grade and can be seen {what}");
                                    Check(number.TextScale * MarkerArt.NumberSide <= number.Bounds.Height + 0.01f, $"the digit fits its box {what}");
                                    foreach (var badge in over.Where(c => c.Name.StartsWith("status-", StringComparison.Ordinal)))
                                        Check(!Overlap(number.Bounds, badge.Bounds), $"the number covers {badge.Name} {what}");
                                }
                            }
        Check(MarkerArt.FrameDensity(2f / 3) == 0 && MarkerArt.FrameDensity(0.74f) == 0 && MarkerArt.FrameDensity(1f) == 1 && MarkerArt.FrameDensity(4f / 3) == 2,
            "compact plates at 720p and on the Steam Deck, 1x at 1080p, 2x from 1440p");
        Check(MarkerArt.SpriteDensity(1f) == 0 && MarkerArt.SpriteDensity(2f) == 1, "1x stars and badges at 1080p, 2x from 1.25");
        Check(MarkerArt.Snap(new UiRect(10.4f, 3.6f, 25f, 25f)) == new UiRect(11, 4, 24, 24), "snapping stays inside the cell");
    }

    static void One(UiControl c, UiRect cell, UiRect? clip, MarkerLook look, string what)
    {
        var b = c.Bounds;
        var visible = MarkerArt.VisibleClip(cell, clip);
        Check(float.IsFinite(b.X) && float.IsFinite(b.Y) && b.Width > 0 && b.Height > 0 && float.IsFinite(b.Width) && float.IsFinite(b.Height), $"{c.Name}: finite, non-empty bounds {what}");
        Check(b.X >= cell.X - 0.01f && b.Y >= cell.Y - 0.01f && b.X + b.Width <= cell.X + cell.Width + 0.01f && b.Y + b.Height <= cell.Y + cell.Height + 0.01f, $"{c.Name} at {b} escapes its cell {what}");
        if (c.Clip is { } cc)
            Check(cc.X >= visible.X - 0.01f && cc.Y >= visible.Y - 0.01f && cc.X + cc.Width <= visible.X + visible.Width + 0.01f && cc.Y + cc.Height <= visible.Y + visible.Height + 0.01f, $"{c.Name}: clip reaches past the visible cell {what}");
        Check(c.Pickable == false, $"{c.Name}: markers never take the mouse");
        if (c.Type != "ImageBox") return;
        Check(look.AtlasReady, $"{c.Name}: no atlas sprite may be drawn without a usable atlas");
        var r = UiRect.Parse(c.Properties["ImageRect"]);
        Check(r.X >= 0 && r.Y >= 0 && r.X + r.Width <= Atlas.Width && r.Y + r.Height <= Atlas.Height && c.Properties["ImageTexture"] == Atlas.File, $"{c.Name}: draws from the mod's atlas");
    }

    static string Rect(AtlasSprite s) => FormattableString.Invariant($"{s.X} {s.Y} {s.Width} {s.Height}");

    /// <summary>Which sprite each choice draws, on a 7x1 sword at 1080p.</summary>
    static void Looks()
    {
        var sword = new UiRect(100, 100, 175, 25);
        (List<UiControl> Under, List<UiControl> Over) At(int rank, MarkerLook look, bool charge = false, int statuses = 0) =>
            Draw(sword, 1, rank, MarkerArt.GradeColour(look.Palette, rank), look, charge, statuses);
        for (int rank = 0; rank <= 5; rank++)
        {
            string Image(MarkerLook look, string name) => At(rank, look) is var (u, o) && u.Concat(o).SingleOrDefault(c => c.Name == name) is { } c ? c.Properties["ImageRect"] : "";
            Check(Image(Default, "under-ramp") == Rect(Atlas.Rise[0][rank]) && Image(Default with { Background = MarkerArt.Diagonal }, "under-ramp") == Rect(Atlas.Diagonal[0][rank]), "each grade has its own ramp");
            Check(Image(Default, "under-corners") == (rank < 2 ? "" : Rect(Atlas.Matte[1][rank - 2])), "dark corners cut the ramp to the grade's shape");
            Check(Image(Default with { Outline = MarkerArt.ClassicOutline }, "under-corners") == "", "with Classic the background is square");
            var glow = Default with { Background = MarkerArt.GlowingEdge };
            Check(Image(glow, "under-glow") == Rect(Atlas.Glow[1][rank]) && Image(glow, "under-ramp") == "", "a glow has the grade's shape");
            Check(Image(glow with { Outline = MarkerArt.ClassicOutline }, "under-glow") == Rect(rank < 2 ? Atlas.Glow[1][rank] : Atlas.SquareGlow[1][rank - 2]), "with Classic the glow is square");
            Check(Image(Default, "grade-outline") == Rect(Atlas.Outline[1][rank]) && Image(Default with { Outline = MarkerArt.CornersOutline }, "grade-outline") == Rect(Atlas.Corners[1][rank]), "each grade has its own line");
            Check((Image(Default, "grade-gems") != "") == (rank == 5) && Image(Default with { Outline = MarkerArt.None }, "grade-gems") == "", "only Masterwork's outline has gems");
            Check(Image(Default with { Outline = MarkerArt.None }, "under-corners") == Image(Default, "under-corners"), "the background keeps its shape without an outline");
            Check(Image(Default, "grade-pips") == (rank == 0 ? "" : Rect(Atlas.Pips[0][rank - 1])), "one star per grade step");
            var (_, flat) = At(rank, Default with { Background = MarkerArt.None, Outline = MarkerArt.ClassicOutline, Mark = MarkerArt.NumberMark });
            Check(flat.Count == 5 && flat.All(c => c.Type is "Widget" or "TextBox"), "None + Classic + Number is the first version's look");
            var (none, nothing) = At(rank, Default with { Background = MarkerArt.None, Outline = MarkerArt.None, Mark = MarkerArt.None });
            Check(none.Count == 0 && nothing.Count == 0, "all None draws no grade");
            var (_, withCharge) = At(rank, Default, charge: true);
            Check(withCharge.Where(c => c.Name == "grade-pips").All(c => c.Bounds.Y + c.Bounds.Height <= sword.Y + sword.Height - 5), "stars clear the charge line");
            var (_, number) = At(rank, Default with { Mark = MarkerArt.NumberMark }, statuses: 1);
            var (_, plain) = At(rank, Default with { Mark = MarkerArt.NumberMark });
            Check(number.Single(c => c.Name == "grade-number").Bounds == plain.Single(c => c.Name == "grade-number").Bounds, "a far-away badge does not shrink a long item's number");
            Check(plain.Single(c => c.Name == "grade-number").Bounds.Y > sword.Y + sword.Height / 2, "the number is at the bottom");
        }
        foreach (string mark in (string[])[MarkerArt.StarsMark, MarkerArt.NumberMark])
            foreach (float scale in Scales)
                foreach (var (cw, ch) in ((int, int)[])[(1, 1), (1, 7), (7, 1), (3, 3)])
                {
                    var cell = new UiRect(0, 0, MathF.Round(25 * scale) * cw, MathF.Round(25 * scale) * ch);
                    var (_, over) = Draw(cell, scale, 5, MarkerArt.GradeColour("Kenshi", 5), Default with { Mark = mark });
                    float reach = 6.4f * Math.Min(scale, cell.Width / 24);
                    Check(over.Where(c => c.Name is "grade-pips" or "grade-number").All(c => c.Bounds.X >= reach), $"{mark} starts right of the gem at {scale} on {cw}x{ch}");
                }
        Check(At(5, Default with { Background = "x", Outline = "x", Mark = "x", Palette = "x" }) is var (bu, bo) && At(5, Default) is var (du, d2)
            && bu.Concat(bo).Select(c => c.Name + c.Properties.GetValueOrDefault("ImageRect")).SequenceEqual(du.Concat(d2).Select(c => c.Name + c.Properties.GetValueOrDefault("ImageRect"))),
            "an unknown choice draws the default");
    }

    /// <summary>No grade mark may cost a status: every cell that can show a badge or +N still does, for all 63 sets.</summary>
    static void BadgesWithMarks()
    {
        // Version 3's badges in these same cases (7,938, every one with a badge), so the two versions can be compared without its code.
        const string version3 = "ca562c7f845af4210c18daa010b52a8b3bea34209fda19e200a999420d84b9b9";
        var text = new StringBuilder();
        foreach (float scale in Scales)
            foreach (int size in (int[])[8, 14, 24])
                foreach (var (w, h) in ((float, float)[])[(16, 16), (17, 17), (16, 112), (112, 16), (25, 25), (50, 50), (175, 25)])
                    for (int mask = 1; mask < 64; mask++)
                    {
                        List<UiControl>? first = null;
                        foreach (string mark in MarkerArt.MarkNames)
                        {
                            var (_, over) = Draw(new(0, 0, w, h), scale, 5, MarkerArt.GradeColour("Kenshi", 5), Default with { Mark = mark, MarkerSize = size }, statuses: mask);
                            var badges = over.Where(c => c.Name.StartsWith("status-", StringComparison.Ordinal)).ToList();
                            first ??= badges;
                            Check(badges.Select(c => (c.Name, c.Bounds)).SequenceEqual(first.Select(c => (c.Name, c.Bounds))), $"{mark} moves or hides badges on {w}x{h}");
                            Check(badges.Count > 0, $"a {w}x{h} cell lost its status (statuses {mask}, size {size}, scale {scale}, {mark})");
                        }
                        foreach (var x in first!) text.Append(FormattableString.Invariant($"{x.Name} {x.Bounds.X:0.##} {x.Bounds.Y:0.##} {x.Bounds.Width:0.##} {x.Bounds.Height:0.##};"));
                        text.Append('\n');
                    }
        Check(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()))).Equals(version3, StringComparison.OrdinalIgnoreCase),
            "every badge is where version 3 drew it");
    }

    // ------------------------------------------------------------------ badges

    static void Badges()
    {
        int[] order = [0, 1, 2, 3, 4, 5];
        Span<bool> active = stackalloc bool[6];
        var controls = new List<UiControl>();
        var cells = new[] { new UiRect(0, 0, 25, 25), new UiRect(0, 0, 50, 50), new UiRect(0, 0, 175, 25), new UiRect(3.3f, 7.7f, 16.6f, 16.6f), new UiRect(0, 0, 9, 40) };
        int overflowSeen = 0;
        foreach (var cell in cells)
            foreach (float scale in Scales)
                for (int mask = 1; mask < 64; mask++)
                {
                    for (int i = 0; i < 6; i++) active[i] = (mask >> i & 1) == 1;
                    controls.Clear();
                    MarkerArt.AddStatuses(controls, cell, null, scale, active, order, Default);
                    int count = System.Numerics.BitOperations.PopCount((uint)mask);
                    var badges = controls.Where(c => c.Name.StartsWith("status-", StringComparison.Ordinal) && c.Name != "status-more").ToList();
                    var more = controls.SingleOrDefault(c => c.Name == "status-more");
                    if (controls.Count == 0) { Check(cell.Width < 12 || scale < 0.6f, $"badges vanished on a usable cell {cell} at {scale}"); continue; }
                    int hidden = 0;
                    if (more is not null)
                    {
                        var rect = UiRect.Parse(more.Properties["ImageRect"]);
                        hidden = Array.FindIndex(Atlas.Overflow.SelectMany(set => set).ToArray(), s => s.X == rect.X && s.Y == rect.Y) % 5 + 1;
                        overflowSeen++;
                    }
                    Check(badges.Count + hidden == Math.Min(count, badges.Count + 5), $"mask {mask} on {cell}: {badges.Count} shown + {hidden} counted != {count}");
                    if (count <= 5) Check(badges.Count + hidden == count, $"mask {mask}: a state was dropped without a +N");
                    // shown badges keep priority order and their own colours
                    int bits = mask;
                    var expected = order.Where(k => (bits >> k & 1) == 1).Take(badges.Count).Select(k => "status-" + new[] { "!", "U", "K", "M", "B", "S" }[k]);
                    Check(badges.Select(b => b.Name).SequenceEqual(expected), $"mask {mask}: badges out of priority order");
                    for (int i = 1; i < badges.Count; i++) Check(badges[i].Bounds.X + badges[i].Bounds.Width <= badges[i - 1].Bounds.X, "badges never overlap");
                }
        Check(overflowSeen > 0, "the +N badge was exercised");

        // Layout: shrinks before it hides, and always fits what it reports
        Span<int> widths = [14, 11, 11];
        float unit = 1;
        Check(MarkerArt.Layout(widths, ref unit, 0.72f, 38, 1) == 3 && unit == 1, "three badges fit 38 px at full size");
        unit = 1;
        Check(MarkerArt.Layout(widths, ref unit, 0.72f, 30, 1) == 3 && unit < 1, "three badges shrink to fit 30 px");
        unit = 1;
        int shown = MarkerArt.Layout(widths, ref unit, 0.72f, 18, 1);
        Check(shown < 3 && unit == 0.72f, "badges that cannot fit after shrinking go into +N");
    }

    // ------------------------------------------------------------------ palettes

    static Vector3 Lab(Vector3 srgb)
    {
        static float Lin(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
        var l = new Vector3(Lin(srgb.X), Lin(srgb.Y), Lin(srgb.Z));
        return LabOfLinear(l);
    }

    static Vector3 LabOfLinear(Vector3 l)
    {
        float x = (0.4124f * l.X + 0.3576f * l.Y + 0.1805f * l.Z) / 0.95047f;
        float y = 0.2126f * l.X + 0.7152f * l.Y + 0.0722f * l.Z;
        float z = (0.0193f * l.X + 0.1192f * l.Y + 0.9505f * l.Z) / 1.08883f;
        static float F(float t) => t > 0.008856f ? MathF.Cbrt(t) : 7.787f * t + 16f / 116;
        return new(116 * F(y) - 16, 500 * (F(x) - F(y)), 200 * (F(y) - F(z)));
    }

    /// <summary>Machado, Oliveira and Fernandes (2009) full-severity simulation, applied to linear RGB.</summary>
    static Vector3 Simulate(Vector3 srgb, float[] m)
    {
        static float Lin(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
        var l = new Vector3(Lin(srgb.X), Lin(srgb.Y), Lin(srgb.Z));
        var s = new Vector3(m[0] * l.X + m[1] * l.Y + m[2] * l.Z, m[3] * l.X + m[4] * l.Y + m[5] * l.Z, m[6] * l.X + m[7] * l.Y + m[8] * l.Z);
        return LabOfLinear(Vector3.Clamp(s, Vector3.Zero, Vector3.One));
    }

    static readonly float[] Protan = [0.152286f, 1.052583f, -0.204868f, 0.114503f, 0.786281f, 0.099216f, -0.003882f, -0.048116f, 1.051998f];
    static readonly float[] Deutan = [0.367322f, 0.860646f, -0.227968f, 0.280085f, 0.672501f, 0.047413f, -0.011820f, 0.042940f, 0.968881f];

    static void Palettes()
    {
        var brown = Lab(new Vector3(59, 49, 39) / 255);   // an inventory cell
        foreach (string palette in MarkerArt.PaletteNames)
            for (int rank = 0; rank <= 5; rank++)
            {
                var c = MarkerArt.GradeColour(palette, rank);
                // The tooltip palette copies the game exactly, and the game's grade-0 grey (#666666) barely shows on an inventory cell (about 22): the
                // frame's dark keyline carries it there. The other palettes must stand out on their own.
                if (palette != MarkerArt.TooltipPalette)
                    Check(Vector3.Distance(Lab(new(c.X, c.Y, c.Z)), brown) >= 25, $"{palette} grade {rank} stands out from the cell");
                if (rank == 0) continue;
                var p = MarkerArt.GradeColour(palette, rank - 1);
                float normal = Vector3.Distance(Lab(new(c.X, c.Y, c.Z)), Lab(new(p.X, p.Y, p.Z)));
                if (palette == MarkerArt.TooltipPalette && rank == 5) { Check(normal < 1, "the tooltip palette keeps the game's shared yellow for 4 and 5"); continue; }
                Check(normal >= 25, $"{palette}: grades {rank - 1} and {rank} are too alike ({normal:0.0})");
                if (palette != MarkerArt.ContrastPalette) continue;
                foreach (var m in new[] { Protan, Deutan })
                {
                    float seen = Vector3.Distance(Simulate(new(c.X, c.Y, c.Z), m), Simulate(new(p.X, p.Y, p.Z), m));
                    Check(seen >= 15, $"high contrast: grades {rank - 1} and {rank} are too alike with a colour-vision deficiency ({seen:0.0})");
                }
            }
        Check(MarkerArt.GradeColour("no such palette", 3) == MarkerArt.GradeColour(MarkerArt.KenshiPalette, 3), "an unknown palette name falls back to Kenshi");
        for (int i = 0; i < 6; i++)
            for (int j = i + 1; j < 6; j++)
            {
                var a = MarkerArt.StatusColours[i]; var b = MarkerArt.StatusColours[j];
                Check(Vector3.Distance(Lab(new(a.X, a.Y, a.Z)), Lab(new(b.X, b.Y, b.Z))) >= 15, $"status colours {i} and {j} are too alike");
            }
    }

    // ------------------------------------------------------------------ fallback

    static void Fallback()
    {
        foreach (string background in MarkerArt.BackgroundNames)
            foreach (string outline in MarkerArt.OutlineNames)
                foreach (string mark in MarkerArt.MarkNames)
                {
                    var (under, over) = Draw(new(0, 0, 50, 50), 1, 4, MarkerArt.GradeColour("Kenshi", 4),
                        new(background, outline, mark, "Kenshi", 14, 100, AtlasReady: false), statuses: 3);
                    Check(under.Count == 0 && over.All(c => c.Type is "Widget" or "TextBox"), "without the atlas nothing needs a texture the painter could miss");
                    Check(over.Count(c => c.Name.StartsWith("grade-", StringComparison.Ordinal)) == 5 && over.Single(c => c.Name == "grade-number") is { Caption: "4" } n && n.Bounds.Y < 5,
                        "the fallback is the flat border with its number at the top");
                    Check(over.Any(c => c.Name == "badge-status-codes"), "the fallback still shows statuses");
                }
    }

    // ------------------------------------------------------------------ blueprint kinds

    static void Kinds()
    {
        // Every kind's icon has its own silhouette: two icons drawn without colour differ by at least an eighth of the box.
        int kinds = MarkerArt.KindFamily.Length, families = MarkerArt.FamilyNames.Length;
        Check(kinds == 15 && Atlas.Kinds.All(set => set.Length == kinds) && MarkerArt.KindControlNames.Length == kinds, $"fifteen kinds, each with an icon at both densities ({kinds})");
        Check(families == 6 && MarkerArt.FamilyBright.Length == families
            && MarkerArt.KindFamily.All(f => f >= 0 && f < families) && Enumerable.Range(0, families).All(f => MarkerArt.KindFamily.Contains(f)), "six families, every one used");
        for (int d = 0; d < 2; d++)
            for (int a = 0; a < kinds; a++)
                for (int b = a + 1; b < kinds; b++)
                {
                    var sa = Atlas.Kinds[d][a]; var sb = Atlas.Kinds[d][b];
                    int differ = 0;
                    for (int y = 0; y < sa.Height; y++)
                        for (int x = 0; x < sa.Width; x++)
                            if ((A(sa.X + x, sa.Y + y) > 128 && G(sa.X + x, sa.Y + y) > 128) != (A(sb.X + x, sb.Y + y) > 128 && G(sb.X + x, sb.Y + y) > 128)) differ++;
                    Check(differ >= sa.Width * sa.Height / 8, $"kind icons {a} and {b} at density {d} differ by only {differ} pixels");
                }
        // Families are told apart by colour, pairwise apart.
        for (int a = 0; a < families; a++)
            for (int b = a + 1; b < families; b++)
                Check(Vector4.Distance(MarkerArt.FamilyBright[a], MarkerArt.FamilyBright[b]) > 0.2f, $"family colours {a} and {b} are apart");
        Vector4 blue = new(62 / 255f, 78 / 255f, 125 / 255f, 1), green = new(87 / 255f, 100 / 255f, 67 / 255f, 1), yellow = new(172 / 255f, 158 / 255f, 12 / 255f, 1);
        // On the game's own paper (Icon and frame, Icon only) each family's bright colour stands out on every paper it is sold on, and the families keep
        // the game's meaning: armour is the only green, supplies (the game's blue paper) the only blue-family paper.
        var papers = new Vector4[][] { [blue], [green, blue], [yellow, blue], [blue], [blue], [blue] };
        for (int f = 0; f < families; f++)
            foreach (var paper in papers[f])
                Check(Vector3.Distance(Rgb(MarkerArt.FamilyBright[f]), Rgb(paper)) > 0.5f, $"family colour {f} stands out on its paper {paper}");
        Check(Hue(MarkerArt.FamilyBright[1]) is > 90 and < 150, "armour is green, like its paper");
        for (int f = 0; f < families; f++)
            if (f != 1) Check(Hue(MarkerArt.FamilyBright[f]) is < 75 or > 165, $"family {f} is not green");

        // The icon sits in the bottom-right corner, inside the cell, clear of the status badges, at every size and scale.
        foreach (float scale in (float[])[2f / 3, 1, 4f / 3, 2])
            foreach (var (w, h) in ((float, float)[])[(25, 25), (50, 50), (75, 50), (30, 60), (12, 12), (8, 8), (175, 25)])
                foreach (int size in (int[])[8, 14, 24])
                    for (int kind = 0; kind < kinds; kind++)
                        foreach (bool withBadge in (bool[])[false, true])
                            foreach (string mode in MarkerArt.KindNames)
                            {
                                var cell = new UiRect(100.25f, 40.5f, w * scale, h * scale);
                                var look = Default with { MarkerSize = size };
                                var badges = new List<UiControl>();
                                if (withBadge)
                                {
                                    Span<bool> active = stackalloc bool[6];
                                    active[2] = true;
                                    MarkerArt.AddStatuses(badges, cell, null, scale, active, [0, 1, 2, 3, 4, 5], look);
                                }
                                var over = new List<UiControl>();
                                MarkerArt.AddKind(over, cell, null, scale, kind, look, mode, badges);
                                bool off = mode == MarkerArt.KindsOff, big = cell.Width >= 6 && cell.Height >= 6;
                                var frames = over.Where(c => c.Name == "kind-frame").ToList();
                                over.RemoveAll(c => c.Name == "kind-frame");
                                string what = $"(kind {kind}, {w}x{h} at {scale}, size {size}, badge {withBadge}, {mode})";
                                Check(over.Count <= (off ? 0 : 1), $"one icon at most {what}");
                                Check(frames.Count == (big && mode == MarkerArt.KindsIconAndFrame ? 1 : 0), $"a frame only with Icon and frame {what}");
                                foreach (var c in over.Concat(frames)) One(c, cell, null, look, what);
                                foreach (var fr in frames) Check(fr.Properties["Colour"] == over.FirstOrDefault()?.Properties["Colour"] || over.Count == 0, $"frame and icon share the family colour {what}");
                                var expected = MarkerArt.KindColour(kind);
                                foreach (var icon in over)
                                {
                                    Check(icon.Bounds.Width == icon.Bounds.Height && icon.Bounds.Width >= 6, $"the icon is square and can be seen {what}");
                                    Check(icon.Properties["Colour"].StartsWith(FormattableString.Invariant($"{expected.X:0.###} {expected.Y:0.###} "), StringComparison.Ordinal), $"the icon has the right colour {what}");
                                    var snapped = MarkerArt.Snap(cell);
                                    Check(icon.Bounds.X + icon.Bounds.Width > snapped.X + snapped.Width * 0.5f && icon.Bounds.Y + icon.Bounds.Height > snapped.Y + snapped.Height * 0.5f, $"the icon sits bottom right {what}");
                                    foreach (var badge in badges) Check(!Overlap(icon.Bounds, badge.Bounds), $"the icon covers {badge.Name} {what}");
                                }
                                if (w >= 25 && h >= 25 && size >= 14 && !withBadge && !off) Check(over.Count == 1, $"a normal blueprint cell shows its icon {what}");
                            }
        var order = new List<UiControl>();
        MarkerArt.AddKind(order, new UiRect(0, 0, 50, 50), null, 1, 0, Default, MarkerArt.KindsIconAndFrame, []);
        Check(order.Select(c => c.Name).SequenceEqual(["kind-frame", "kind-weapon"]), "frame, then icon");
        var none = new List<UiControl>();
        MarkerArt.AddKind(none, new UiRect(0, 0, 50, 50), null, 1, 0, Default with { AtlasReady = false }, MarkerArt.KindsIconAndFrame, []);
        Check(none.Count == 0, "no kind icon without a usable atlas");
        MarkerArt.AddKind(none, new UiRect(0, 0, 50, 50), null, 1, 99, Default, MarkerArt.KindsIconAndFrame, []);
        Check(none.Count == 0, "an unknown kind draws nothing");
    }

    static Vector3 Rgb(Vector4 c) => new(c.X, c.Y, c.Z);

    /// <summary>WCAG contrast ratio of two sRGB colours.</summary>
    static float Contrast(Vector3 a, Vector3 b)
    {
        static float L(Vector3 c)
        {
            static float Lin(float v) => v <= 0.03928f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f);
            return 0.2126f * Lin(c.X) + 0.7152f * Lin(c.Y) + 0.0722f * Lin(c.Z);
        }
        float la = L(a), lb = L(b);
        return (MathF.Max(la, lb) + 0.05f) / (MathF.Min(la, lb) + 0.05f);
    }

    /// <summary>Hue in degrees (0 red, 120 green, 240 blue).</summary>
    static float Hue(Vector4 c)
    {
        float max = MathF.Max(c.X, MathF.Max(c.Y, c.Z)), min = MathF.Min(c.X, MathF.Min(c.Y, c.Z)), span = max - min;
        if (span <= 0) return 0;
        float h = max == c.X ? (c.Y - c.Z) / span % 6 : max == c.Y ? (c.Z - c.X) / span + 2 : (c.X - c.Y) / span + 4;
        return (h * 60 + 360) % 360;
    }
}
