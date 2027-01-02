using Microsoft.Data.Sqlite;
using Tavrn.Hosting.Storage;

namespace Tavrn.Node.Accounts;

/// <summary>SQL for deleted accounts, and for finding those that nobody uses any more.</summary>
internal static class AccountDeletionStore
{
    // A test checks that these three use an index, because they look through all accounts.
    internal const string ListArchivedSql = """
        SELECT account_id FROM accounts WHERE deleted_at IS NOT NULL AND deleted_at <= $latest
        """;

    internal const string ListToWarnSql = """
        SELECT account_id, username, email FROM accounts
        WHERE username IS NOT NULL AND last_used_at <= $lastUse
            AND warned_at IS NULL AND deleted_at IS NULL AND is_waiting = 0
        ORDER BY last_used_at LIMIT $most
        """;

    internal const string ListUnusedSql = """
        SELECT account_id FROM accounts
        WHERE username IS NOT NULL AND last_used_at <= $lastUse
            AND warned_at <= $lastWarning AND deleted_at IS NULL
        """;

    // Accounts that cannot log in at the moment do not count, because they could not run the Node.
    private const string IsLastNodeAdminSql = """
        SELECT EXISTS (SELECT 1 FROM accounts WHERE account_id = $id AND is_node_admin = 1)
            AND NOT EXISTS (
                SELECT 1 FROM accounts
                WHERE is_node_admin = 1 AND account_id <> $id
                    AND suspended_at IS NULL AND deleted_at IS NULL AND password_hash IS NOT NULL)
        """;

    private const string DeletesMessagesSql = "SELECT deletes_messages FROM accounts WHERE account_id = $id";

    private const string ArchiveSql = """
        UPDATE accounts SET deleted_at = $now, deletes_messages = $deletesMessages
        WHERE account_id = $id AND deleted_at IS NULL AND username IS NOT NULL
        """;

    // Counts as a use, or an account that was deleted because nobody used it would soon be deleted again.
    private const string RestoreSql = """
        UPDATE accounts SET deleted_at = NULL, deletes_messages = 0, last_used_at = $now, warned_at = NULL
        WHERE account_id = $id AND deleted_at IS NOT NULL
        """;

    // The empty row stays, so that the number is never given out again. It also still says whether the messages are
    // hidden, because deleting them takes a while.
    private const string EmptySql = """
        DELETE FROM authenticators WHERE account_id = $id;
        DELETE FROM backup_codes WHERE account_id = $id;
        DELETE FROM login_resets WHERE account_id = $id;
        DELETE FROM profile_pictures WHERE account_id = $id;
        UPDATE accounts
        SET username = NULL, password_hash = NULL, email = NULL, is_node_admin = 0, created_at = 0,
            suspended_at = NULL, suspension_reason = NULL, deleted_at = NULL, hides_online_status = 0,
            last_used_at = 0, warned_at = NULL, about = ''
        WHERE account_id = $id;
        """;

    private const string HideMessagesOfEmptySql = """
        UPDATE accounts SET deletes_messages = 1
        WHERE account_id = $id AND username IS NULL AND deletes_messages = 0
        """;

    private const string SetLastUsedSql = """
        UPDATE accounts SET last_used_at = $now, warned_at = NULL WHERE account_id = $id AND username IS NOT NULL
        """;

    private const string SetWarnedSql = """
        UPDATE accounts SET warned_at = $now WHERE account_id = $id AND last_used_at <= $lastUse
        """;

    // Whoever was told an earlier time has to be told the new one, before anything is deleted.
    private const string ForgetWarningsSql = "UPDATE accounts SET warned_at = NULL WHERE warned_at IS NOT NULL";

    /// <summary>Tells whether nobody could run the Node any more without this account.</summary>
    public static bool IsLastNodeAdmin(SqliteConnection connection, AccountId account)
    {
        return connection.ReadAnswer(IsLastNodeAdminSql, ("$id", account.Value));
    }

    /// <summary>Tells whether the messages of a deleted account are hidden and go together with it.</summary>
    public static bool DeletesMessages(SqliteConnection connection, AccountId account)
    {
        return connection.ReadAnswer(DeletesMessagesSql, ("$id", account.Value));
    }

    /// <returns>False if there is no such account, or if it is already deleted.</returns>
    public static bool Archive(SqliteConnection connection, AccountId account, bool deletesMessages, long now)
    {
        return connection.Run(
            ArchiveSql,
            ("$id", account.Value),
            ("$deletesMessages", deletesMessages ? 1 : 0),
            ("$now", now)) == 1;
    }

    /// <returns>False if there is no such account in the archive.</returns>
    public static bool Restore(SqliteConnection connection, AccountId account, long now)
    {
        return connection.Run(RestoreSql, ("$id", account.Value), ("$now", now)) == 1;
    }

    /// <summary>Lists the accounts that came into the archive at this time or earlier.</summary>
    public static List<AccountId> ListArchived(SqliteConnection connection, long latest)
    {
        return connection.ReadAll(ListArchivedSql, ReadId, ("$latest", latest));
    }

    /// <summary>Removes everything about the person. Only the number of the account stays.</summary>
    public static void Empty(SqliteConnection connection, AccountId account)
    {
        SessionStore.RemoveAll(connection, account);
        ReservedUsernameStore.RemoveAll(connection, account);
        connection.Run(EmptySql, ("$id", account.Value));
    }

    /// <summary>Hides the messages that someone left behind when the account was deleted.</summary>
    /// <returns>False if the account still exists, or if its messages are already hidden.</returns>
    public static bool HideMessagesOfEmpty(SqliteConnection connection, AccountId account)
    {
        return connection.Run(HideMessagesOfEmptySql, ("$id", account.Value)) == 1;
    }

    /// <summary>Remembers that the owner has used the account today.</summary>
    public static void SetLastUsed(SqliteConnection connection, AccountId account, long now)
    {
        connection.Run(SetLastUsedSql, ("$id", account.Value), ("$now", now));
    }

    /// <summary>Lists accounts without use since this time whose owners do not know yet what will happen.</summary>
    public static List<AccountOwner> ListToWarn(SqliteConnection connection, long lastUse, int most)
    {
        return connection.ReadAll(ListToWarnSql, AccountCareStore.ReadOwner, ("$lastUse", lastUse), ("$most", most));
    }

    /// <summary>Remembers that the owner was told, unless the account was used in the meantime.</summary>
    /// <returns>How many rows changed.</returns>
    public static int SetWarned(SqliteConnection connection, AccountId account, long lastUse, long now)
    {
        return connection.Run(SetWarnedSql, ("$id", account.Value), ("$lastUse", lastUse), ("$now", now));
    }

    /// <summary>Lets the Node tell all owners again.</summary>
    public static void ForgetWarnings(SqliteConnection connection)
    {
        connection.Run(ForgetWarningsSql);
    }

    /// <summary>Lists accounts without use since this time whose owners were told early enough.</summary>
    public static List<AccountId> ListUnused(SqliteConnection connection, long lastUse, long lastWarning)
    {
        return connection.ReadAll(ListUnusedSql, ReadId, ("$lastUse", lastUse), ("$lastWarning", lastWarning));
    }

    private static AccountId ReadId(SqliteRow row)
    {
        return new AccountId(row.GetInt64(0));
    }
}
