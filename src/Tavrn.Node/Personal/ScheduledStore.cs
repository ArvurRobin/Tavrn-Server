using Google.Protobuf;
using Microsoft.Data.Sqlite;
using Tavrn.Hosting.Storage;
using Tavrn.Node.Accounts;
using Tavrn.Node.Servers;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Personal;

/// <summary>SQL for the messages that the Node sends later.</summary>
internal static class ScheduledStore
{
    private const string AddSql = """
        INSERT INTO scheduled_messages (server_number, account_id, send_at, text, content)
        VALUES ($server, $account, $sendAt, $text, $content)
        RETURNING scheduled_id
        """;

    private const string Columns =
        "SELECT scheduled_id, send_at, text, content, error, is_held FROM scheduled_messages";

    private const string FindSql = $"""
        {Columns} WHERE scheduled_id = $scheduled AND server_number = $server AND account_id = $account
        """;

    private const string ListSql = $"""
        {Columns} WHERE server_number = $server AND account_id = $account ORDER BY send_at, scheduled_id
        """;

    private const string CountSql = """
        SELECT COUNT(*) FROM scheduled_messages WHERE server_number = $server AND account_id = $account
        """;

    private const string RemoveSql = """
        DELETE FROM scheduled_messages
        WHERE scheduled_id = $scheduled AND server_number = $server AND account_id = $account
        """;

    private const string FindDueSql = """
        SELECT scheduled_id, server_id, account_id, accounts.deleted_at IS NULL AND accounts.suspended_at IS NULL
        FROM scheduled_messages JOIN servers USING (server_number) JOIN accounts USING (account_id)
        WHERE send_at <= $now AND error = 0 AND is_held = 0
        ORDER BY send_at LIMIT 1
        """;

    private const string SetErrorSql = """
        UPDATE scheduled_messages SET error = $error
        WHERE scheduled_id = $scheduled AND error = 0
        RETURNING server_number
        """;

    private const string PostponeSql =
        "UPDATE scheduled_messages SET send_at = $sendAt WHERE scheduled_id = $scheduled";

    /// <returns>The ID of the scheduled message.</returns>
    public static long Add(
        SqliteConnection connection,
        ServerNumber server,
        AccountId account,
        SendMessageRequest message,
        long sendAt)
    {
        // The text has a column of its own, because people can export it.
        SendMessageRequest rest = message.Clone();
        rest.Text = "";
        return (long)connection.ReadValue(
            AddSql,
            ("$server", server.Value),
            ("$account", account.Value),
            ("$sendAt", sendAt),
            ("$text", message.Text),
            ("$content", rest.ToByteArray()))!;
    }

    public static ScheduledRow? Find(
        SqliteConnection connection,
        ServerNumber server,
        AccountId account,
        long scheduled)
    {
        return connection.ReadFirst(
            FindSql,
            Read,
            ("$scheduled", scheduled),
            ("$server", server.Value),
            ("$account", account.Value));
    }

    /// <summary>Lists the scheduled messages of a member, the next one first.</summary>
    public static List<ScheduledRow> List(SqliteConnection connection, ServerNumber server, AccountId account)
    {
        return connection.ReadAll(ListSql, Read, ("$server", server.Value), ("$account", account.Value));
    }

    public static long Count(SqliteConnection connection, ServerNumber server, AccountId account)
    {
        return (long)connection.ReadValue(CountSql, ("$server", server.Value), ("$account", account.Value))!;
    }

    public static void Remove(SqliteConnection connection, ServerNumber server, AccountId account, long scheduled)
    {
        connection.Run(
            RemoveSql,
            ("$scheduled", scheduled),
            ("$server", server.Value),
            ("$account", account.Value));
    }

    /// <summary>Returns a message whose time has come, on any Server, or nothing if there is none.</summary>
    public static DueMessage? FindDue(SqliteConnection connection, long now)
    {
        return connection.ReadFirst(
            FindDueSql,
            row => new DueMessage(
                row.GetInt64(0),
                ReadServerId(row.GetBytes(1)),
                new AccountId(row.GetInt64(2)),
                row.GetBoolean(3)),
            ("$now", now));
    }

    /// <summary>Notes why a message could not be sent.</summary>
    /// <returns>Its Server, or nothing if it was cancelled meanwhile.</returns>
    public static ServerNumber? SetError(SqliteConnection connection, long scheduled, ErrorCode error)
    {
        return connection.ReadValue(SetErrorSql, ("$scheduled", scheduled), ("$error", (long)error)) is long server
            ? new ServerNumber(server)
            : null;
    }

    public static void Postpone(SqliteConnection connection, long scheduled, long sendAt)
    {
        connection.Run(PostponeSql, ("$scheduled", scheduled), ("$sendAt", sendAt));
    }

    private static ServerId ReadServerId(byte[] stored)
    {
        return ServerId.TryRead(stored, out ServerId id)
            ? id
            : throw new InvalidOperationException("The database contains a Server ID of a wrong length.");
    }

    private static ScheduledRow Read(SqliteRow row)
    {
        SendMessageRequest message = SendMessageRequest.Parser.ParseFrom(row.GetBytes(3));
        message.Text = row.GetString(2);
        return new ScheduledRow(
            row.GetInt64(0),
            message,
            row.GetInt64(1),
            (ErrorCode)row.GetInt64(4),
            row.GetBoolean(5));
    }
}
