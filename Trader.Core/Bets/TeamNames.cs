using System.Globalization;
using System.Text;

namespace Trader.Core.Bets;

public static class TeamNames
{
    private static readonly HashSet<string> Filler =
    [
        "fc", "cf", "sc", "sl", "cd", "ac", "as", "afc", "ud", "cp", "sad", "fk", "sk", "ssc", "de", "da", "do", "di", "del", "the", "club", "clube", "futebol"
    ];

    // Portuguese, English and local spellings of the same city or club.
    private static readonly Dictionary<string, string> Aliases = new()
    {
        ["marselha"] = "marseille",
        ["munique"] = "munich",
        ["munchen"] = "munich",
        ["colonia"] = "koln",
        ["cologne"] = "koln",
        ["lisbon"] = "lisboa",
        ["milao"] = "milan",
        ["milano"] = "milan",
        ["internazionale"] = "inter",
        ["napoles"] = "napoli",
        ["turim"] = "torino",
        ["turin"] = "torino",
        ["genova"] = "genoa",
        ["sevilha"] = "sevilla",
        ["seville"] = "sevilla",
        ["estrasburgo"] = "strasbourg",
        ["hamburgo"] = "hamburg",
        ["hamburger"] = "hamburg",
        ["estugarda"] = "stuttgart",
        ["friburgo"] = "freiburg",
        ["wolves"] = "wolverhampton",
        ["utd"] = "united",
        ["nottm"] = "nottingham",
        ["nott"] = "nottingham",
        ["lyonnais"] = "lyon",
        ["lyonnaise"] = "lyon"
    };

    public static IReadOnlyList<string> Tokens(string name) =>
        Plain(name).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(t => !Filler.Contains(t))
            .Select(t => Aliases.GetValueOrDefault(t, t))
            .ToList();

    public static string Key(string name) => string.Join(' ', Tokens(name));

    public static string Plain(string value)
    {
        StringBuilder builder = new();

        foreach (char c in value.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
            }
        }

        return string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
