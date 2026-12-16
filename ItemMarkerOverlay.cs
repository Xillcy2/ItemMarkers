using System.Numerics;
using System.Text.Json;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Combat;
using Meitou.Data.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace ItemMarkers;

/// <summary>Decides what an item is (its grade and statuses); <see cref="MarkerArt"/> decides what that looks like.</summary>
sealed class ItemMarkerOverlay
{
    static readonly StatusKind[] StatusOrder = [StatusKind.Stolen, StatusKind.Uniform, StatusKind.Blueprint, StatusKind.Map, StatusKind.BuyBack, StatusKind.SellBack];
    static readonly int[] StatusOrderIndex = [.. StatusOrder.Select(k => (int)k)];

    readonly GameDatabase data;
    readonly PopulationData population;
    readonly ItemMarkerSettings settings;
    readonly Action<string> logError;
    readonly bool atlasReady;
    readonly List<UiControl> badges = new(6);
    readonly IReadOnlyDictionary<string, int[]?> mapSites;
    readonly IReadOnlyList<GradeRule> gradeRules;
    readonly Dictionary<string, GradeRule[]> rulesByItem = new(StringComparer.Ordinal);
    readonly Dictionary<string, GradeRule[]> rulesByMaterial = new(StringComparer.Ordinal);
    readonly Dictionary<FcsRecordType, GradeRule[]> rulesByType = [];
    readonly GradeRule[] untypedRules;
    readonly Dictionary<string, BlueprintKind> blueprintKinds;

    public ItemMarkerOverlay(GameDatabase data, PopulationData population, ItemMarkerSettings settings, Action<string> logError, bool atlasReady)
    {
        this.data = data;
        this.population = population;
        this.settings = settings;
        this.logError = logError;
        this.atlasReady = atlasReady;
        mapSites = BuildMapSites();
        blueprintKinds = BuildBlueprintKinds();
        gradeRules = LoadGradeRules();
        foreach (var group in gradeRules.Where(r => r.ItemId is not null).GroupBy(r => r.ItemId!, StringComparer.Ordinal))
            rulesByItem[group.Key] = group.OrderByDescending(r => r.Priority).ThenBy(r => r.Order).ToArray();
        foreach (var group in gradeRules.Where(r => r.MaterialId is not null).GroupBy(r => r.MaterialId!, StringComparer.Ordinal))
            rulesByMaterial[group.Key] = group.OrderByDescending(r => r.Priority).ThenBy(r => r.Order).ToArray();
        foreach (var group in gradeRules.Where(r => r.ItemId is null && r.MaterialId is null && r.TypeValue is not null).GroupBy(r => r.TypeValue!.Value))
            rulesByType[group.Key] = group.OrderByDescending(r => r.Priority).ThenBy(r => r.Order).ToArray();
        untypedRules = gradeRules.Where(r => r.ItemId is null && r.MaterialId is null && r.TypeValue is null).OrderByDescending(r => r.Priority).ThenBy(r => r.Order).ToArray();
    }

    /// <summary>
    /// Whether the cells named like <paramref name="name"/> are marked: inventories, loot and traders, and with the setting on the game's
    /// machine cells, which include storage and the containers in buildings. Not the item held by the mouse, or the debug windows.
    /// </summary>
    internal bool Marks(string name) => settings.Enabled
        && (name.StartsWith("inventory-item-", StringComparison.Ordinal) || name.StartsWith("trade-item-", StringComparison.Ordinal)
            || settings.Storage && name.StartsWith("machine-", StringComparison.Ordinal));

    /// <summary>Adds the marks of the item in <paramref name="context"/>'s cell to <paramref name="marks"/>.</summary>
    internal void Decorate(ItemCellContext context, CellMarks marks)
    {
        var item = context.Item;
        if (item.Brief || !Marks(context.CellName) || !FiniteRect(context.Bounds) || context.Bounds.Width <= 0 || context.Bounds.Height <= 0) return;
        if (item.Record.Length == 0 || data.Find(item.Record) is not { } record) return;

        // A blueprint is the one item whose record is only its look (an ITEM): it carries its research as both its company and its material
        // (ItemFactory.Blueprint), which no other item does.
        var runtimeType = IsBlueprint(item.Company, item.Material) ? FcsRecordType.Blueprint : record.Type;
        var look = Look();

        Span<bool> active = stackalloc bool[6];
        active[(int)StatusKind.Stolen] = settings.Stolen && item.StolenFrom >= 0;
        active[(int)StatusKind.Uniform] = settings.FactionUniform && item.Uniform.Length > 0 && data.Find(item.Uniform) is { Type: FcsRecordType.Faction };
        active[(int)StatusKind.Blueprint] = settings.Blueprint && runtimeType == FcsRecordType.Blueprint && context.KnownResearch.Contains(item.Company);
        active[(int)StatusKind.Map] = settings.MapsKnown && runtimeType == FcsRecordType.MapItem && IsMapKnown(item.Record, context.Towns);
        if (settings.TradeState && item.Trade is { Buyback: true }) active[(int)(item.Goods ? StatusKind.SellBack : StatusKind.BuyBack)] = true;

        // Badges are placed first: they keep their place, and the grade's number makes room for them.
        badges.Clear();
        MarkerArt.AddStatuses(badges, context.Bounds, context.Clip, context.UiScale, active, StatusOrderIndex, look);
        if (settings.Rarity && TryGrade(record, runtimeType, item.Material, item.Level) is { } grade
            && grade.Rank >= Math.Clamp(settings.MinimumGrade, 0, 5))
            MarkerArt.AddGrade(marks.Under, marks.Over, context.Bounds, context.Clip, context.UiScale, grade.Rank, grade.Colour, look, context.ChargeBar, badges);
        if (runtimeType == FcsRecordType.Blueprint && settings.BlueprintKinds != MarkerArt.KindsOff
            && blueprintKinds.TryGetValue(item.Company, out var kind))
            MarkerArt.AddKind(marks.Over, context.Bounds, context.Clip, context.UiScale, (int)kind, look, settings.BlueprintKinds, badges);
        marks.Over.AddRange(badges);
    }

    /// <summary>
    /// What each research teaches, by the most numerous kind of thing it unlocks (ties go to the earlier kind). A research that unlocks nothing
    /// (a level upgrade) has no kind and its blueprint gets no icon.
    /// </summary>
    Dictionary<string, BlueprintKind> BuildBlueprintKinds()
    {
        var kinds = new Dictionary<string, BlueprintKind>(StringComparer.Ordinal);
        foreach (var research in data.OfType(FcsRecordType.Research))
            if (KindOf(research.ReferenceCount) is { } kind)
                kinds[research.StringId] = kind switch
                {
                    BlueprintKind.Building => BuildingKind(BuildingFields
                        .SelectMany(research.GetReferences).Select(r => data.Find(r.TargetStringId)?.GetString("building category") ?? "")),
                    BlueprintKind.Item => SupplyKind(research.GetReferences("enable item")
                        .Select(r => data.Find(r.TargetStringId) is { } item ? item.GetInt("item function") : -1)),
                    _ => kind,
                };
        return kinds;
    }

    /// <summary>
    /// A building research's kind, by the game's own build-menu categories of what it unlocks (the most common wins, ties go to the earlier kind):
    /// homes, furniture and tents; walls and defences; power and lights; farming and food; mining; workshops (crafting, storage, training, tech).
    /// An unknown category counts for nothing; with none known it is a building.
    /// </summary>
    internal static BlueprintKind BuildingKind(IEnumerable<string> categories)
    {
        Span<int> totals = stackalloc int[KindCount];
        foreach (string category in categories)
            if (BuildingCategories.TryGetValue(category, out var kind)) totals[(int)kind]++;
        return Most(totals, BlueprintKind.Building);
    }

    static readonly string[] BuildingFields = ["enable buildings", "improve buildings"];

    internal static readonly IReadOnlyDictionary<string, BlueprintKind> BuildingCategories = new Dictionary<string, BlueprintKind>(StringComparer.OrdinalIgnoreCase)
    {
        ["BUILDINGS"] = BlueprintKind.Building, ["INTERIOR"] = BlueprintKind.Building, ["CAMPING"] = BlueprintKind.Building,
        ["WALLS"] = BlueprintKind.Defence, ["DEFENCE"] = BlueprintKind.Defence,
        ["POWER"] = BlueprintKind.Power, ["LIGHTS"] = BlueprintKind.Power,
        ["FARMING"] = BlueprintKind.Farming, ["FOOD"] = BlueprintKind.Farming,
        ["MINING"] = BlueprintKind.Mining,
        ["CRAFTING"] = BlueprintKind.Workshop, ["STORAGE"] = BlueprintKind.Workshop, ["TRAINING"] = BlueprintKind.Workshop, ["TECH"] = BlueprintKind.Workshop,
    };

    /// <summary>
    /// An item research's kind, by the item function of what it unlocks: medicine (first aid kits, splints, robotics repair kits), food, ammunition;
    /// anything else (parts, materials) stays a crate. The most common wins, ties go to the earlier kind.
    /// </summary>
    internal static BlueprintKind SupplyKind(IEnumerable<int> functions)
    {
        Span<int> totals = stackalloc int[KindCount];
        foreach (int function in functions)
            totals[(int)(function switch { 1 or 2 or 12 => BlueprintKind.Medicine, 3 => BlueprintKind.Food, 16 => BlueprintKind.Ammo, _ => BlueprintKind.Item })]++;
        return Most(totals, BlueprintKind.Item);
    }

    static BlueprintKind Most(ReadOnlySpan<int> totals, BlueprintKind none)
    {
        int best = -1;
        for (int k = 0; k < totals.Length; k++)
            if (totals[k] > 0 && (best < 0 || totals[k] > totals[best])) best = k;
        return best < 0 ? none : (BlueprintKind)best;
    }

    /// <summary>The fields of a RESEARCH record that unlock things, and the kind each one counts toward.</summary>
    internal static readonly (string Field, BlueprintKind Kind)[] UnlockFields =
    [
        ("enable weapon type", BlueprintKind.Weapon), ("enable weapon model", BlueprintKind.Weapon),
        ("enable armour", BlueprintKind.Armour),
        ("enable crossbow", BlueprintKind.Crossbow),
        ("enable robotics", BlueprintKind.Robotics),
        ("enable buildings", BlueprintKind.Building), ("improve buildings", BlueprintKind.Building),
        ("enable item", BlueprintKind.Item),
        ("enable backpack", BlueprintKind.Backpack),
    ];

    /// <summary>A research's kind from <paramref name="count"/>, its number of references in a field; null when it unlocks nothing.</summary>
    internal static BlueprintKind? KindOf(Func<string, int> count)
    {
        Span<int> totals = stackalloc int[BaseKindCount];
        foreach (var (field, kind) in UnlockFields) totals[(int)kind] += Math.Max(0, count(field));
        int best = -1;
        for (int k = 0; k < totals.Length; k++)
            if (totals[k] > 0 && (best < 0 || totals[k] > totals[best])) best = k;
        return best < 0 ? null : (BlueprintKind)best;
    }

    /// <summary>Marks a made-up weapon and piece of armour in a cell nobody sees, with every grade and badge, so all this code is ready to run.</summary>
    internal void WarmUp()
    {
        var warm = new CellMarks();
        var controls = new List<UiControl>();
        var cell = new UiRect(0, 0, 175, 25);
        string faction = data.OfType(FcsRecordType.Faction).FirstOrDefault()?.StringId ?? "";
        foreach (var type in (FcsRecordType[])[FcsRecordType.Weapon, FcsRecordType.Armour])
            if (data.OfType(type).FirstOrDefault(r => type == FcsRecordType.Weapon || HasCoverage(r)) is { } record)
                foreach (int grade in (int[])[95, 75, 45])
                {
                    warm.Clear();
                    controls.Clear();
                    controls.Add(new("warm-up-background", "Widget", cell, "", "", "", true, new Dictionary<string, string>(), default));
                    Decorate(new("inventory-item-warm-up", cell, cell, 1, new(record.StringId, "", "", grade, 0, faction, 0, false, false, null), false,
                        new HashSet<string>(), []), warm);
                    ItemCellHook.Insert(controls, "warm-up", cell, warm);
                    ItemCellHook.PutUnderIcons(controls);
                }
    }

    /// <summary>Company and material both name the same RESEARCH record: a blueprint.</summary>
    bool IsBlueprint(string company, string material) =>
        company.Length > 0 && company == material && data.Find(company) is { Type: FcsRecordType.Research };

    MarkerLook Look() => new(settings.Background, settings.Outline, settings.GradeMark, settings.Palette, settings.MarkerSize, settings.Opacity, atlasReady);

    Grade? TryGrade(GameRecord record, FcsRecordType type, string material, int level)
    {
        GradeRule? best = null;
        if (rulesByItem.TryGetValue(record.StringId, out var itemRules)) Consider(itemRules, record, type, material, level, ref best);
        if (material.Length > 0 && rulesByMaterial.TryGetValue(material, out var materialRules)) Consider(materialRules, record, type, material, level, ref best);
        if (rulesByType.TryGetValue(type, out var typeRules)) Consider(typeRules, record, type, material, level, ref best);
        Consider(untypedRules, record, type, material, level, ref best);
        if (best is not null) return new(best.Rank, best.ColourValue);

        int rank;
        switch (type)
        {
            case FcsRecordType.Weapon:
                if (record.Type != FcsRecordType.Weapon || level < 0) return null;
                rank = ModelGradeFor(type, level)!.Value;
                break;
            case FcsRecordType.Armour:
                // Meitou’s armour tooltip grades the level and only shows it for covered armour at levels 1–99.
                if (record.Type != FcsRecordType.Armour || level is <= 0 or >= 100 || !HasCoverage(record)) return null;
                rank = ArmourTooltip.GradeOf(level);
                break;
            case FcsRecordType.Crossbow:
            case FcsRecordType.LimbReplacement:
                if (record.Type != type || level < 0) return null;
                if (ModelGradeFor(type, level) is not { } modelGrade) return null;
                rank = modelGrade;
                break;
            default:
                return null;
        }
        return new(rank, MarkerArt.GradeColour(settings.Palette, rank));
    }

    /// <summary>The same list ArmourData.Coverage is made from, without making it for every armour cell on every layout.</summary>
    static bool HasCoverage(GameRecord record) => record.ReferenceCount("part coverage") > 0;

    internal static int WeaponGrade(int level) => level < 16 ? 0 : level < 36 ? 1 : level < 51 ? 2 : level < 66 ? 3 : level <= 80 ? 4 : 5;

    internal static int? ModelGradeFor(FcsRecordType type, int level) => type switch
    {
        FcsRecordType.Weapon when level >= 0 => WeaponGrade(level),
        FcsRecordType.Crossbow or FcsRecordType.LimbReplacement when level is >= 0 and <= 100 => ArmourTooltip.GradeOf(level),
        _ => null,
    };

    internal static bool ProfileSchemaSupported(int version) => version == 1;

    internal static bool AllSitesDiscovered(ReadOnlySpan<int> sites, IReadOnlyList<TownKnowledge> towns)
    {
        if (sites.Length == 0) return false;
        foreach (int site in sites)
            if ((uint)site >= (uint)towns.Count || (towns[site] & TownKnowledge.Discovered) == 0) return false;
        return true;
    }

    static void Consider(GradeRule[] rules, GameRecord record, FcsRecordType type, string material, int level, ref GradeRule? best)
    {
        foreach (var rule in rules)
        {
            if (best is not null && (rule.Priority < best.Priority || (rule.Priority == best.Priority && rule.Order > best.Order))) break;
            if (rule.Matches(record, type, material, level) && (best is null || rule.Priority > best.Priority || (rule.Priority == best.Priority && rule.Order < best.Order))) best = rule;
        }
    }

    bool IsMapKnown(string recordId, IReadOnlyList<TownKnowledge> towns)
    {
        // A map can reveal random subsets (`towns` Value0 and `unlock count`). The
        // context has no world seed/item reveal set, so only declare it known when all
        // potential reveal sites are discovered. This is conservative and avoids a
        // false positive for partial/random maps.
        return mapSites.TryGetValue(recordId, out var sites) && sites is not null && AllSitesDiscovered(sites, towns);
    }

    IReadOnlyDictionary<string, int[]?> BuildMapSites()
    {
        var byTown = population.Sites
            .Where(s => s.Town.Type is not (TownType.Nest or TownType.NestMarker or TownType.Null))
            .GroupBy(s => s.Town.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(s => s.Index).ToArray(), StringComparer.Ordinal);
        var result = new Dictionary<string, int[]?>(StringComparer.Ordinal);
        foreach (var map in data.OfType(FcsRecordType.MapItem))
        {
            var sites = new List<int>();
            bool invalid = false;
            foreach (var link in map.GetReferences("towns"))
            {
                if (!byTown.TryGetValue(link.TargetStringId, out var matches) || matches.Length == 0) { invalid = true; break; }
                sites.AddRange(matches);
            }
            result[map.StringId] = invalid || sites.Count == 0 ? null : sites.Distinct().Order().ToArray();
        }
        return result;
    }

    IReadOnlyList<GradeRule> LoadGradeRules()
    {
        string folder = Path.Combine(Path.GetDirectoryName(typeof(ItemMarkerOverlay).Assembly.Location) ?? "", "grades");
        if (!Directory.Exists(folder)) return [];
        var rules = new List<GradeRule>();
        int order = 0;
        foreach (string file in Directory.EnumerateFiles(folder, "*.json").Order(StringComparer.Ordinal).Take(64))
        {
            try
            {
                var info = new FileInfo(file);
                if (info.Length is <= 0 or > 65536) throw new InvalidDataException("profile size is outside 1..65536 bytes");
                var profile = JsonSerializer.Deserialize<GradeProfile>(File.ReadAllBytes(file)) ?? throw new InvalidDataException("empty profile");
                if (!ProfileSchemaSupported(profile.SchemaVersion)) throw new InvalidDataException("schemaVersion must be 1");
                if (profile.Rules is null || profile.Rules.Count == 0) throw new InvalidDataException("profile rules are missing or empty");
                if (rules.Count + profile.Rules.Count > 512) throw new InvalidDataException("profile set exceeds 512 rules");
                var fileRules = new List<GradeRule>();
                foreach (var rule in profile.Rules)
                {
                    if (rule is null || !rule.Valid()) throw new InvalidDataException("a grade rule has invalid match fields, enum, range, rank or colour");
                    fileRules.Add(rule with { Order = order++, TypeValue = rule.Type is null ? null : RecordTypes.Parse(rule.Type) });
                }
                rules.AddRange(fileRules);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                logError($"grade profile '{Path.GetFileName(file)}' skipped ({e.Message})");
            }
        }
        return rules.OrderByDescending(r => r.Priority).ThenBy(r => r.Order).ToArray();
    }

    static bool FiniteRect(UiRect r) => float.IsFinite(r.X) && float.IsFinite(r.Y) && float.IsFinite(r.Width) && float.IsFinite(r.Height);

    enum StatusKind { Stolen, Uniform, Blueprint, Map, BuyBack, SellBack }
    /// <summary>
    /// What a blueprint teaches; the order of the atlas's Kinds sprites and <see cref="MarkerArt.KindFamily"/>. The first seven come from the research's
    /// unlock fields (backpacks are their own kind: the game sells them on the crossbows' yellow paper, and a backpack is not armour); buildings and
    /// items are then split by what they unlock (<see cref="BuildingKind"/>, <see cref="SupplyKind"/>). Item is the parts crate, Building the home.
    /// </summary>
    internal enum BlueprintKind { Weapon, Armour, Crossbow, Robotics, Building, Item, Backpack, Defence, Power, Farming, Mining, Workshop, Medicine, Food, Ammo }
    internal const int BaseKindCount = (int)BlueprintKind.Backpack + 1, KindCount = (int)BlueprintKind.Ammo + 1;
    readonly record struct Grade(int Rank, Vector4 Colour);

    internal sealed class GradeProfile
    {
        public int SchemaVersion { get; init; } = 1;
        public List<GradeRule?>? Rules { get; init; } = [];
    }

    internal sealed record GradeRule
    {
        public string? ItemId { get; init; }
        public string? MaterialId { get; init; }
        public string? Type { get; init; }
        public int? LevelMin { get; init; }
        public int? LevelMax { get; init; }
        public int Rank { get; init; }
        public string Colour { get; init; } = "";
        public int Priority { get; init; }
        public int Order { get; init; }
        public FcsRecordType? TypeValue { get; init; }
        public Vector4 ColourValue => MarkerArt.Hex(Colour);

        public bool Valid()
        {
            bool hasMatch = !string.IsNullOrWhiteSpace(ItemId) || !string.IsNullOrWhiteSpace(MaterialId) || !string.IsNullOrWhiteSpace(Type);
            bool validType = Type is null || IsKnownRecordType(Type);
            return hasMatch && Rank is >= 0 and <= 5
                && (LevelMin is null || LevelMin >= 0)
                && (LevelMax is null || LevelMax >= 0 && (LevelMin is null || LevelMax >= LevelMin))
                && Priority is >= -10000 and <= 10000 && IsHexColour(Colour) && validType;
        }

        public bool Matches(GameRecord record, FcsRecordType runtimeType, string material, int level) =>
            (ItemId is null || ItemId == record.StringId) && (MaterialId is null || MaterialId == material)
            && (TypeValue is null || TypeValue == runtimeType)
            && (LevelMin is null || level >= LevelMin) && (LevelMax is null || level <= LevelMax);

        static bool IsHexColour(string value) => value.Length == 7 && value[0] == '#' && value.AsSpan(1).ToString().All(Uri.IsHexDigit);
    }

    /// <summary>A record type name a profile may use: an FCS name, exactly (<see cref="RecordTypes.Parse"/>: the same names on every Meitou).</summary>
    internal static bool IsKnownRecordType(string value) => RecordTypes.Parse(value) is not null;
}
