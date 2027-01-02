using Microsoft.Data.Sqlite;
using Tavrn.Hosting.Storage;
using Tavrn.Node.Accounts;
using Tavrn.Node.Chat;
using Tavrn.Node.Servers;

namespace Tavrn.Node.Personal;

/// <summary>SQL that finds the messages in which someone is mentioned.</summary>
internal static class MentionStore
{
    // What people write themselves is not news to them.
    private const string ListSql = """
        SELECT message_id FROM mentions JOIN messages USING (message_id) JOIN accounts ON account_id = author_id
        WHERE mentions.server_number = $server AND target_kind = $kind AND target_id = $target
            AND message_id < $before AND author_id <> $reader AND deletes_messages = 0
            AND mentions.channel_id IN (SELECT value FROM json_each($channels))
        ORDER BY message_id DESC LIMIT $most
        """;

    /// <summary>Lists the newest messages of one Server with a certain mention.</summary>
    /// <param name="connection">Any connection.</param>
    /// <param name="server">Which Server.</param>
    /// <param name="reader">Who asks.</param>
    /// <param name="mention">The person, or one of the roles and groups of the person.</param>
    /// <param name="channels">The channels where the person can read, as a JSON list.</param>
    /// <param name="before">Only messages before this one.</param>
    /// <param name="most">How many.</param>
    public static List<long> List(
        SqliteConnection connection,
        ServerNumber server,
        AccountId reader,
        Mention mention,
        string channels,
        long before,
        int most)
    {
        return connection.ReadAll(
            ListSql,
            row => row.GetInt64(0),
            ("$server", server.Value),
            ("$kind", (long)mention.Kind),
            ("$target", mention.Target),
            ("$reader", reader.Value),
            ("$channels", channels),
            ("$before", before),
            ("$most", most));
    }
}
