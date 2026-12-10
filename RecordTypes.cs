using System.Text;
using Meitou.Data.Fcs;

namespace ItemMarkers;

/// <summary>Record types by their FCS names (WEAPON, MAP_ITEM, ...), which the grade profiles use. The game's members are the same words, each capitalised.</summary>
static class RecordTypes
{
    /// <summary>A record type by its exact FCS name (case counts); null for anything else, a number included.</summary>
    internal static FcsRecordType? Parse(string value) =>
        Enum.TryParse(Member(value), false, out FcsRecordType parsed) && Enum.IsDefined(parsed) && Name(parsed) == value ? parsed : null;

    /// <summary>A record type's FCS name (MapItem: MAP_ITEM; no member has a digit).</summary>
    internal static string Name(FcsRecordType type)
    {
        string member = type.ToString();
        var name = new StringBuilder(member.Length + 4);
        for (int i = 0; i < member.Length; i++)
        {
            if (i > 0 && char.IsUpper(member[i])) name.Append('_');
            name.Append(char.ToUpperInvariant(member[i]));
        }
        return name.ToString();
    }

    static string Member(string value) => string.Concat(value.Split('_').Select(w => w.Length == 0 ? "" : w[..1] + w[1..].ToLowerInvariant()));
}
