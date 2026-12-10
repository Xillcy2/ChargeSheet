using Meitou.Simulation.Crime;
using Meitou.Simulation.Population;

namespace ChargeSheet.Game;

/// <summary>Game names for the ids entries keep, in the player's language (the game's own lookups). Serial step only: see <see cref="SheetSystem.Resolve"/>.</summary>
internal static class Names
{
    /// <summary>A line's game text keeps the dialogue tokens (/HIM/, /SACRED/) the game fills when it says it: shown here as plain words.</summary>
    internal static string Tokens(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, "/([A-Z_]+)/", m => m.Groups[1].Value.ToLowerInvariant().Replace('_', ' '));

    internal static string Of(PopulationData data, char kind, string id)
    {
        if (id.Length == 0) return "";
        try
        {
            switch (kind)
            {
                case 'f':
                {
                    int index = data.FactionIndex(id);
                    return index >= 0 ? data.ShownFactionName(index) : data.Db.Find(id)?.ShownName() ?? id;
                }
                case 't':
                    return id.StartsWith('=') ? id[1..] : data.Db.Find(id)?.ShownName() ?? id;
                case 'p':
                    return data.Db.Find(id)?.ShownName() ?? "";
                case 'l':
                    return Tokens(data.Dialogue.Node(id)?.Texts.FirstOrDefault(t => t.Length > 0) ?? "");
                case 'c':
                    return Enum.TryParse<CrimeCode>(id, out var code) && code != CrimeCode.None ? CrimeTable.Name(code) : id;
                default:
                    return data.Db.Find(id)?.ShownName() ?? id;
            }
        }
        catch (Exception)
        {
            return kind is 'p' or 'l' ? "" : id;
        }
    }
}
