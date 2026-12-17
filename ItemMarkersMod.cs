using Meitou.Modding;

namespace ItemMarkers;

public sealed class ItemMarkersMod : IMod
{
    public void Initialize(ModContext context)
    {
        var settings = new ItemMarkerSettings();
        context.AddSettings(settings);
        string? atlasProblem = MarkerArt.CheckAtlas(context.Folder);
        if (atlasProblem is not null) context.LogError($"drawing the plain fallback look only: {atlasProblem}");
        var missing = GameAccess.Missing();
        if (missing.Count > 0) { context.LogError($"off: this Meitou build has no {string.Join(", ", missing)} (the game changed; the mod needs an update)"); return; }
        var overlay = new ItemMarkerOverlay(context.Data, context.Population, settings, context.LogError, atlasProblem is null);
        bool ordered;
        try { ordered = ItemCellHook.Install(context.Harmony, overlay, context.LogError, message => context.Log(message)); }
        catch (Exception e) { context.LogError($"off: could not patch the item-cell drawing ({e.GetBaseException().Message})"); return; }
        try { ItemCellHook.WarmUp(); }
        catch (Exception e) { context.LogError($"warm-up skipped, the first item window may open slowly ({e.GetBaseException().Message})"); }
        if (!ordered) context.LogError("cells redrawn by other mods get no background: ScreenRouter.AddInventoryContent could not be patched");
        string? theme;
        try { theme = ThemeHook.Install(context.Harmony, context.LogError); }
        catch (Exception e) { theme = $"could not patch its item windows ({e.GetBaseException().Message})"; }
        if (theme is not null) context.LogError($"no marks with the Meitou UI theme (the classic theme still has them): {theme}");
        else
        {
            try { NueHook.Install(context.Harmony, message => context.Log(message), context.LogError); }
            catch (Exception e) { context.LogError($"no marks in NUE's own inventory windows ({e.GetBaseException().Message})"); }
        }
        context.Log("ready: 4.3.2, inventory, loot, trader, storage and machine cells, classic" + (theme is null ? " and Meitou UI themes" : " UI theme only")
            + (atlasProblem is null ? "" : " (plain fallback look)"));
    }
}

public sealed class ItemMarkerSettings
{
    const string Look = "Grade look", Badges = "Status badges", Size = "Size";

    [Setting("Item markers", Hint = "Show item markers in inventory, loot, trade, storage and machine windows.")]
    public bool Enabled { get; set; } = true;

    [Setting("Storage and machines", Hint = "Also mark items in storage, containers in buildings, furnaces and crafting benches.")]
    public bool Storage { get; set; } = true;

    [Setting("Item grades", SubGroup = Look, Hint = "Mark the grade of weapons, armour, crossbows and prosthetic limbs.")]
    public bool Rarity { get; set; } = true;

    [Setting("Background", SubGroup = Look, Options = [MarkerArt.RisingLight, MarkerArt.Diagonal, MarkerArt.GlowingEdge, MarkerArt.None],
        Hint = "A gradient behind the item, in one colour. It takes the grade's shape (a plain square with the Classic outline).")]
    public string Background { get; set; } = MarkerArt.RisingLight;

    [Setting("Outline", SubGroup = Look, Options = [MarkerArt.FullOutline, MarkerArt.CornersOutline, MarkerArt.ClassicOutline, MarkerArt.None],
        Hint = "Full and Corners show the grade by shape: open sides, square, rounded, cut, stepped, then scooped with gems. Classic is a plain square border: only its colour differs. With Background, Outline and Grade mark all on None, no grade is shown.")]
    public string Outline { get; set; } = MarkerArt.FullOutline;

    [Setting("Grade mark", SubGroup = Look, Options = [MarkerArt.StarsMark, MarkerArt.NumberMark, MarkerArt.None],
        Hint = "Bottom left: one star per grade step (five for the finest), or the grade's number (0 to 5). A tiny item may hide its number to keep its status badges.")]
    public string GradeMark { get; set; } = MarkerArt.StarsMark;

    [Setting("Grade colours", SubGroup = Look, Options = [MarkerArt.KenshiPalette, MarkerArt.RpgPalette, MarkerArt.TooltipPalette, MarkerArt.ContrastPalette],
        Hint = "Kenshi: close to the game's own grade colours. Classic RPG: grey, white, green, blue, purple, orange. Game tooltip: the tooltip's exact colours. High contrast: colours chosen to stay apart with red-green colour blindness.")]
    public string Palette { get; set; } = MarkerArt.KenshiPalette;

    [Setting("Minimum grade", SubGroup = Look, Hint = "The first grade that is marked: 0 Prototype, 1 Shoddy, 2 Standard, 3 High, 4 Specialist, 5 Masterwork.", Min = 0, Max = 5)]
    public int MinimumGrade { get; set; } = 2;

    [Setting("Stolen items", SubGroup = Badges, Hint = "Red warning triangle: the game counts this item as stolen from its owner.")]
    public bool Stolen { get; set; } = true;

    [Setting("Faction uniforms", SubGroup = Badges, Hint = "U badge: this item is a faction's uniform. Colour alone is not treated as a uniform.")]
    public bool FactionUniform { get; set; } = true;

    [Setting("Learned blueprints", SubGroup = Badges, Hint = "K badge: you already know what this blueprint teaches.")]
    public bool Blueprint { get; set; } = true;

    [Setting("Blueprint kinds", SubGroup = Badges, Options = [MarkerArt.KindsIconAndFrame, MarkerArt.KindsIcon, MarkerArt.KindsOff],
        Hint = "What each blueprint teaches. The colour of the frame and icon is the family: red weapons, green armour, pale blue crossbows and backpacks, teal robotic limbs, orange buildings, cream supplies. The icon is the kind: house, tower, lightning, sprout, pickaxe, anvil for buildings; cross, bowl, bolts, crate for supplies.")]
    public string BlueprintKinds { get; set; } = MarkerArt.KindsIconAndFrame;

    [Setting("Known location maps", SubGroup = Badges, Hint = "M badge: you have found every place this map could reveal. Random maps stay unmarked until all of them are found.")]
    public bool MapsKnown { get; set; } = true;

    [Setting("Recently traded", SubGroup = Badges, Hint = "B marks stock that reverses a sale; S marks your item that reverses a purchase. Only during the open trade.")]
    public bool TradeState { get; set; } = true;

    [Setting("Marker size", SubGroup = Size, Hint = "Size of the stars, number and status badges. Badges that do not fit a small item shrink, then become a +N badge.", Min = 8, Max = 24, Step = 1)]
    public int MarkerSize { get; set; } = 14;

    [Setting("Marker opacity", SubGroup = Size, Hint = "How strongly every marker is drawn, in percent.", Min = 40, Max = 100, Step = 5)]
    public int Opacity { get; set; } = 100;
}
