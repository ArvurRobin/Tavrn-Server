using System.Globalization;
using Tavrn.Node.Servers;

namespace Tavrn.Node.Chat;

/// <summary>Turns what someone has typed into a query for the search index.</summary>
internal static class SearchWords
{
    public const int LongestEntry = 200;
    private const int MostWords = 10;

    /// <summary>
    /// Returns the query, or nothing if there is no word to look for. Every word is put in quotes, so nothing that was
    /// typed can become a part of the query language.
    /// </summary>
    /// <param name="entered">What the person is looking for.</param>
    /// <param name="server">The only Server whose messages can be found.</param>
    /// <param name="channel">The only channel, or 0 for all.</param>
    /// <param name="hasFile">Only messages with files. Titles have none, so nothing of them is found.</param>
    public static string? CreateQuery(string entered, ServerNumber server, long channel, bool hasFile)
    {
        if (entered.Length > LongestEntry)
        {
            return null;
        }

        string[] words =
        [
            .. entered.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Where(word => word.Any(char.IsLetterOrDigit))
                .Take(MostWords)
                .Select(word => $"\"{word.Replace("\"", "\"\"", StringComparison.Ordinal)}\"*"),
        ];
        if (words.Length == 0)
        {
            return null;
        }

        string place = string.Create(CultureInfo.InvariantCulture, $"\"s{server.Value}\"");
        if (channel != 0)
        {
            place += string.Create(CultureInfo.InvariantCulture, $" AND \"c{channel}\"");
        }

        if (hasFile)
        {
            place += " AND \"file\"";
        }

        return $"place : ({place}) AND text : ({string.Join(" AND ", words)})";
    }
}
