using ItemMarkers;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Simulation.Player;
using System.Reflection;

// The game the checks were built against (its DLLs are copied beside them): the item-cell hook below finds its members in it.
var client = Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, "MeitouClient.dll"));
Console.WriteLine($"game: {client.GetName().Version} ({client.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion})");

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

for (int level = 0; level <= 100; level++)
{
    int expected = level < 16 ? 0 : level < 36 ? 1 : level < 51 ? 2 : level < 66 ? 3 : level <= 80 ? 4 : 5;
    Check(ItemMarkerOverlay.WeaponGrade(level) == expected, $"weapon grade mismatch at {level}");
}
Check(ItemMarkerOverlay.WeaponGrade(int.MaxValue) == 5, "high modded weapon level must remain grade 5");
Check(ItemMarkerOverlay.ModelGradeFor(FcsRecordType.Crossbow, 80) == 4, "crossbow grade must follow model level, not quality");
Check(ItemMarkerOverlay.ModelGradeFor(FcsRecordType.LimbReplacement, 95) == 5, "prosthetic grade must follow model level");
Check(ItemMarkerOverlay.ModelGradeFor(FcsRecordType.Armour, 80) is null, "armor must use quality and coverage, not the model-level path");
Check(ItemMarkerOverlay.ArmourQualityGrade(0) == 0, "quality zero is a meaningful base-game quality");
Check(ItemMarkerOverlay.ArmourQualityGrade(float.NaN) is null, "missing/non-finite armor quality must fail closed");
Check(ItemMarkerOverlay.ArmourQualityGrade(101) is null, "out-of-range armor quality must fail closed");
Check(ItemMarkerOverlay.ProfileSchemaSupported(1) && !ItemMarkerOverlay.ProfileSchemaSupported(0) && !ItemMarkerOverlay.ProfileSchemaSupported(2), "only supported profile schema version is accepted");
var validRule = new ItemMarkerOverlay.GradeRule { ItemId = "synthetic_weapon", Type = "WEAPON", Rank = 3, Colour = "#33aaee" };
Check(validRule.Valid(), "valid synthetic profile rule must be accepted");
Check(!(validRule with { Type = "99999" }).Valid(), "undefined numeric profile type must be rejected");
Check(!(validRule with { Type = "WEAPON", LevelMin = 40, LevelMax = 39 }).Valid(), "inverted profile range must be rejected");
Check(!(validRule with { Colour = "#gg0000" }).Valid(), "invalid profile color must be rejected");
Check(!new ItemMarkerOverlay.GradeRule { Rank = 1, Colour = "#ffffff" }.Valid(), "profile rule without a selector must be rejected");
var syntheticData = new GameDatabase();
var syntheticFile = new FcsFile();
syntheticFile.Records.Add(new FcsRecord { RecordType = FcsRecordType.Weapon, StringId = "synthetic-pack-weapon-a", Name = "Synthetic Test Weapon A" });
syntheticFile.Records.Add(new FcsRecord { RecordType = FcsRecordType.Weapon, StringId = "synthetic-pack-weapon-b", Name = "Synthetic Test Weapon B" });
syntheticData.Apply(syntheticFile, "synthetic-weapon-pack.mod");
var syntheticRecord = syntheticData.Find("synthetic-pack-weapon-a")!;
var exactRule = new ItemMarkerOverlay.GradeRule
{
    ItemId = "synthetic-pack-weapon-a", Type = "WEAPON", TypeValue = FcsRecordType.Weapon,
    LevelMin = 40, LevelMax = 60, Rank = 3, Colour = "#33aaee",
};
Check(exactRule.Matches(syntheticRecord, FcsRecordType.Weapon, "", 50), "synthetic mod-added weapon exact rule should match");
Check(!exactRule.Matches(syntheticRecord, FcsRecordType.Weapon, "", 80), "synthetic weapon rule should honor the model range");
Check(!exactRule.Matches(syntheticData.Find("synthetic-pack-weapon-b")!, FcsRecordType.Weapon, "", 50), "exact item rule must not bleed to a different added weapon");
Check(!ItemMarkerOverlay.IsKnownRecordType("99999"), "undefined numeric enum must be rejected");
Check(!ItemMarkerOverlay.IsKnownRecordType("-1"), "negative numeric enum must be rejected");
Check(!ItemMarkerOverlay.IsKnownRecordType("weapon"), "record type names are case-sensitive");
Check(ItemMarkerOverlay.IsKnownRecordType("WEAPON"), "real record type must be accepted");
// Profiles name types the FCS's way on every Meitou (0.17.2 renamed the game's members to Weapon, MapItem, ... without renumbering them).
Check(RecordTypes.Parse("MAP_ITEM") == FcsRecordType.MapItem && RecordTypes.Parse("LIMB_REPLACEMENT") == FcsRecordType.LimbReplacement
    && RecordTypes.Parse("ITEM") == FcsRecordType.Item, "two-word and one-word FCS type names are read");
Check(RecordTypes.Parse("MapItem") is null && RecordTypes.Parse("Weapon") is null && RecordTypes.Parse("MAP__ITEM") is null && RecordTypes.Parse("2") is null,
    "only the exact FCS names are type names");
Check((int)FcsRecordType.Weapon == 2 && (int)FcsRecordType.MapItem == (int)RecordTypes.Parse("MAP_ITEM")!, "the type numbers are the FCS's");
foreach (var type in Enum.GetValues<Meitou.Data.Fcs.FcsRecordType>())
    Check(RecordTypes.Parse(RecordTypes.Name(type)) == type, $"record type {type} reads back from its FCS name {RecordTypes.Name(type)}");

TownKnowledge[] allKnown = [TownKnowledge.Discovered, TownKnowledge.Discovered, TownKnowledge.Discovered];
TownKnowledge[] partial = [TownKnowledge.Discovered, TownKnowledge.None, TownKnowledge.Discovered];
Check(ItemMarkerOverlay.AllSitesDiscovered([0, 2], allKnown), "fully discovered candidates should pass");
Check(!ItemMarkerOverlay.AllSitesDiscovered([0, 1, 2], partial), "partially known random map candidates must fail closed");
Check(!ItemMarkerOverlay.AllSitesDiscovered([], allKnown), "map with no references must fail closed");
Check(!ItemMarkerOverlay.AllSitesDiscovered([0, 3], allKnown), "out-of-range map references must fail closed");

int artChecks = ArtChecks.Run();
int hookChecks = HookChecks.Run();
Console.WriteLine($"ItemMarkers checks passed (rules, maps and profiles; {artChecks} art checks; {hookChecks} settings, cell and hook checks).");
