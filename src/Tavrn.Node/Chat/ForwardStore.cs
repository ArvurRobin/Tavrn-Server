using Microsoft.Data.Sqlite;
using Tavrn.Hosting.Storage;
using Tavrn.Node.Servers;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Chat;

/// <summary>SQL for where forwarded messages come from, if that is on the same Server.</summary>
internal static class ForwardStore
{
    private const string AddSql = """
        INSERT INTO forwards (message_id, server_number, source_message_id, source_channel_id, source_thread_id)
        VALUES ($message, $server, $source, $channel, $thread)
        """;

    private const string FindSql = """
        SELECT source_message_id, source_channel_id, source_thread_id FROM forwards
        WHERE message_id = $message AND server_number = $server
        """;

    public static void Add(
        SqliteConnection connection,
        ServerNumber server,
        long message,
        long source,
        Place sourcePlace)
    {
        connection.Run(
            AddSql,
            ("$message", message),
            ("$server", server.Value),
            ("$source", source),
            ("$channel", sourcePlace.Channel),
            ("$thread", sourcePlace.Thread));
    }

    /// <summary>Returns the original and its place, or nothing if it was on another Server.</summary>
    public static (long Message, Place Place)? Find(SqliteConnection connection, ServerNumber server, long message)
    {
        List<(long, Place)> found = connection.ReadAll(
            FindSql,
            row => (row.GetInt64(0), new Place(row.GetInt64(1), row.GetInt64(2))),
            ("$message", message),
            ("$server", server.Value));
        return found.Count == 0 ? null : found[0];
    }

    /// <summary>Adds to a forwarded message where the original is.</summary>
    public static void Fill(SqliteConnection connection, ServerNumber server, Message message)
    {
        if (Find(connection, server, (long)message.MessageId) is (long source, Place place))
        {
            message.Forwarded.MessageId = (ulong)source;
            message.Forwarded.ChannelId = (ulong)place.Channel;
            message.Forwarded.ThreadId = (ulong)place.Thread;
        }
    }
}
