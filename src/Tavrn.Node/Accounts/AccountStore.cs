using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Tavrn.Hosting.Storage;

namespace Tavrn.Node.Accounts;

/// <summary>
/// SQL for the accounts and their logins. <see cref="AccountCareStore"/>, <see cref="AccountDeletionStore"/>,
/// <see cref="AccountEmailStore"/> and <see cref="SecondFactorStore"/> have the rest of it.
/// </summary>
internal static class AccountStore
{
    private const int FewestDigits = 7;
    private const int MostDigits = 9;

    private const string HasNodeAdminSql = "SELECT EXISTS (SELECT 1 FROM accounts WHERE is_node_admin = 1)";
    private const string CountSql = "SELECT COUNT(*) FROM accounts";
    private const string IsIdUsedSql = "SELECT EXISTS (SELECT 1 FROM accounts WHERE account_id = $id)";

    private const string AddAccountSql = """
        INSERT INTO accounts
            (account_id, username, password_hash, is_node_admin, is_waiting, created_at, last_used_at)
        VALUES ($id, $username, $passwordHash, $isNodeAdmin, $isWaiting, $createdAt, $createdAt)
        """;

    private const string ApproveSql = "UPDATE accounts SET is_waiting = 0 WHERE account_id = $id AND is_waiting = 1";

    private const string ExistsSql = "SELECT EXISTS (SELECT 1 FROM accounts WHERE account_id = $id)";

    private const string RemoveWaitingSql = """
        DELETE FROM backup_codes
        WHERE account_id = (SELECT account_id FROM accounts WHERE account_id = $id AND is_waiting = 1);
        DELETE FROM authenticators
        WHERE account_id = (SELECT account_id FROM accounts WHERE account_id = $id AND is_waiting = 1);
        DELETE FROM accounts WHERE account_id = $id AND is_waiting = 1 RETURNING account_id;
        """;

    // Only those who can log in. Otherwise two Node Admins who suspend each other at the same moment would both
    // succeed, and nobody could run the Node any more.
    private const string IsNodeAdminSql = """
        SELECT EXISTS (
            SELECT 1 FROM accounts
            WHERE account_id = $id AND is_node_admin = 1
                AND suspended_at IS NULL AND deleted_at IS NULL AND password_hash IS NOT NULL)
        """;

    private const string HasUsernameSql = "SELECT EXISTS (SELECT 1 FROM accounts WHERE username = $username)";
    private const string FindByUsernameSql = """
        SELECT account_id FROM accounts WHERE username = $username AND is_waiting = 0 AND deleted_at IS NULL
        """;

    private const string ReadUsernameSql = "SELECT username FROM accounts WHERE account_id = $id";

    private const string FindIdentitySql = """
        SELECT account_id, username, is_node_admin, hides_online_status, about, COALESCE(picture_id, 0)
        FROM accounts LEFT JOIN profile_pictures USING (account_id)
        WHERE account_id = $id AND username IS NOT NULL
        """;

    private const string SetUsernameSql = "UPDATE accounts SET username = $username WHERE account_id = $id";

    private const string FindLoginSql = """
        SELECT account_id, password_hash, is_waiting, suspension_reason, deleted_at FROM accounts
        WHERE username = $username AND password_hash IS NOT NULL
        """;

    private const string SetPasswordSql = "UPDATE accounts SET password_hash = $passwordHash WHERE account_id = $id";

    private const string ListWaitingSql = """
        SELECT account_id, username, created_at FROM accounts WHERE is_waiting = 1 ORDER BY created_at LIMIT $most
        """;

    public static bool HasNodeAdmin(SqliteConnection connection)
    {
        return connection.ReadAnswer(HasNodeAdminSql);
    }

    /// <summary>
    /// Returns a random number that no account has or had. It must be used within the same change.
    /// </summary>
    /// <remarks>Random numbers reveal neither how many accounts there are nor who joined first.</remarks>
    public static AccountId ChooseId(SqliteConnection connection)
    {
        int digits = ChooseDigits((long)connection.ReadValue(CountSql)!);
        int lowest = (int)Math.Pow(10, digits - 1);
        while (true)
        {
            // At most half of the numbers are used, so this rarely needs more than one or two rounds.
            var id = new AccountId(RandomNumberGenerator.GetInt32(lowest, lowest * 10));
            if (!connection.ReadAnswer(IsIdUsedSql, ("$id", id.Value)))
            {
                return id;
            }
        }
    }

    /// <summary>Numbers get one more digit once half of the shorter ones are used.</summary>
    public static int ChooseDigits(long accountCount)
    {
        int digits = FewestDigits;
        long available = 9_000_000;
        while (accountCount >= available / 2 && digits < MostDigits)
        {
            digits++;
            available *= 10;
        }

        return digits;
    }

    /// <summary>Tells whether this account can run the Node at the moment.</summary>
    public static bool IsNodeAdmin(SqliteConnection connection, AccountId id)
    {
        return connection.ReadAnswer(IsNodeAdminSql, ("$id", id.Value));
    }

    /// <summary>Tells whether an account has this username. Upper and lower case count as the same.</summary>
    public static bool HasUsername(SqliteConnection connection, string username)
    {
        return connection.ReadAnswer(HasUsernameSql, ("$username", username));
    }

    /// <summary>Returns the account with this name, unless it waits for approval or is deleted.</summary>
    public static AccountId? FindByUsername(SqliteConnection connection, string username)
    {
        return connection.ReadValue(FindByUsernameSql, ("$username", username)) is long id ? new AccountId(id) : null;
    }

    /// <param name="connection">Any connection.</param>
    /// <param name="id">An account that is not emptied yet.</param>
    public static string ReadUsername(SqliteConnection connection, AccountId id)
    {
        return (string)connection.ReadValue(ReadUsernameSql, ("$id", id.Value))!;
    }

    /// <summary>Returns how the account is now, or nothing if it no longer exists.</summary>
    public static AccountIdentity? FindIdentity(SqliteConnection connection, AccountId id)
    {
        return connection.ReadFirst(FindIdentitySql, ReadIdentity, ("$id", id.Value));
    }

    /// <summary>Only for <see cref="Usernames"/>, which checks the name and reserves the old one.</summary>
    public static void SetUsername(SqliteConnection connection, AccountId id, string username)
    {
        connection.Run(SetUsernameSql, ("$id", id.Value), ("$username", username));
    }

    public static void AddAccount(SqliteConnection connection, AccountRow account)
    {
        connection.Run(
            AddAccountSql,
            ("$id", account.Id.Value),
            ("$username", account.Username),
            ("$passwordHash", account.PasswordHash),
            ("$isNodeAdmin", account.IsNodeAdmin ? 1 : 0),
            ("$isWaiting", account.IsWaiting ? 1 : 0),
            ("$createdAt", account.CreatedAt));
    }

    /// <returns>False if no such account waits for approval.</returns>
    public static bool Approve(SqliteConnection connection, AccountId id)
    {
        return connection.Run(ApproveSql, ("$id", id.Value)) == 1;
    }

    /// <summary>Deletes an account nobody has used yet, so its number may be given out again.</summary>
    /// <returns>False if no such account waits for approval.</returns>
    public static bool RemoveWaiting(SqliteConnection connection, AccountId id)
    {
        return connection.ReadValue(RemoveWaitingSql, ("$id", id.Value)) is not null;
    }

    /// <summary>Tells whether the number belongs to an account, also to an empty one.</summary>
    public static bool Exists(SqliteConnection connection, AccountId id)
    {
        return connection.ReadAnswer(ExistsSql, ("$id", id.Value));
    }

    /// <summary>Returns what is needed to check a login, or nothing if nobody has this username.</summary>
    public static LoginRow? FindLogin(SqliteConnection connection, string username)
    {
        return connection.ReadFirst(FindLoginSql, ReadLogin, ("$username", username));
    }

    public static void SetPassword(SqliteConnection connection, AccountId id, byte[] passwordHash)
    {
        connection.Run(SetPasswordSql, ("$id", id.Value), ("$passwordHash", passwordHash));
    }

    /// <summary>Lists the accounts that wait for approval, the oldest first.</summary>
    public static List<WaitingAccount> ListWaiting(SqliteConnection connection, int most)
    {
        return connection.ReadAll(ListWaitingSql, ReadWaiting, ("$most", most));
    }

    private static LoginRow ReadLogin(SqliteRow row)
    {
        return new LoginRow(
            new AccountId(row.GetInt64(0)),
            row.GetBytes(1),
            IsWaiting: row.GetBoolean(2),
            SuspensionReason: row.GetStringOrNull(3),
            DeletedAt: row.GetInt64OrNull(4));
    }

    private static AccountIdentity ReadIdentity(SqliteRow row)
    {
        return new AccountIdentity(
            new AccountId(row.GetInt64(0)),
            row.GetString(1),
            row.GetBoolean(2),
            row.GetBoolean(3),
            row.GetString(4),
            row.GetInt64(5));
    }

    private static WaitingAccount ReadWaiting(SqliteRow row)
    {
        return new WaitingAccount(row.GetInt64(0), row.GetString(1), row.GetInt64(2));
    }
}
