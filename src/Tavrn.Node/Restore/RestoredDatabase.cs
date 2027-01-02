using Microsoft.Data.Sqlite;
using Tavrn.Hosting.Storage;
using Tavrn.Node.Accounts;
using Tavrn.Node.Backups;
using Tavrn.Node.Servers.Access;
using Tavrn.Node.Storage;

namespace Tavrn.Node.Restore;

/// <summary>Prepares a database from a backup, so that nobody confuses it with the one that was lost.</summary>
internal static class RestoredDatabase
{
    // Apps and the list of deletions remember numbers that were given out after the backup. New ones therefore begin
    // far above them. Even at 100 messages per second, a day has fewer than 10 million.
    private const long NumberGap = 1_000_000_000;

    private const string ListCountersSql = """
        SELECT name FROM sqlite_schema WHERE type = 'table' AND sql LIKE '%AUTOINCREMENT%'
        """;

    private const string MoveCounterSql = """
        UPDATE sqlite_sequence SET seq = seq + $gap WHERE name = $table
        """;

    private const string AddCounterSql = "INSERT INTO sqlite_sequence (name, seq) VALUES ($table, $gap)";
    private const string RemoveSessionsSql = "DELETE FROM sessions";
    private const string HoldScheduledSql = "UPDATE scheduled_messages SET is_held = 1 WHERE error = 0";

    /// <summary>Brings the database up to date with what is known about the time after the backup.</summary>
    /// <param name="databaseFile">The restored file.</param>
    /// <param name="deletions">The newest list of deletions.</param>
    /// <param name="known">The newest entry that the backup already contains.</param>
    /// <param name="cancellationToken">Gives up.</param>
    /// <returns>Accounts that could not be deleted again.</returns>
    /// <exception cref="RestoreException">A newer version has written the backup.</exception>
    public static async Task<IReadOnlyList<AccountId>> PrepareAsync(
        string databaseFile,
        IReadOnlyList<Deletion> deletions,
        long known,
        CancellationToken cancellationToken)
    {
        // Also adds what newer versions than that of the backup need.
        IReadOnlyList<SchemaChange> changes = SchemaChanges.FromAssembly(typeof(RestoredDatabase).Assembly);
        if (!Database.TryOpen(databaseFile, changes, TimeProvider.System, out Database? database))
        {
            throw new RestoreException(
                "The backup was made by a newer version of the Tavrn Node. Install that version first.");
        }

        await using (database)
        {
            var permissions = new Permissions(database);
            return await database.WriteAsync(
                connection => Prepare(connection, permissions, deletions, known),
                cancellationToken);
        }
    }

    private static IReadOnlyList<AccountId> Prepare(
        SqliteConnection connection,
        Permissions permissions,
        IReadOnlyList<Deletion> deletions,
        long known)
    {
        Deletion[] missed = [.. deletions.Where(deletion => deletion.Id > known)];
        IReadOnlyList<AccountId> kept =
            new RepeatedDeletions(connection, permissions, TimeProvider.System.GetUtcNow()).Apply(missed);

        // Repeating them has noted them a second time. The original entries fit to the older backups.
        DeletionStore.ReplaceAfter(connection, known, missed);

        // A device that was logged out after the backup would otherwise be logged in again.
        connection.Run(RemoveSessionsSql);

        // Some may have been sent or cancelled after the backup, and nobody wants to send a message twice.
        connection.Run(HoldScheduledSql);

        // Apps then load everything again, instead of continuing from a number that now means something else.
        NodeSettingsTable.Remove(connection, NodeSettingsTable.EventLogId);
        foreach (string table in connection.ReadAll(ListCountersSql, row => row.GetString(0)))
        {
            if (connection.Run(MoveCounterSql, ("$table", table), ("$gap", NumberGap)) == 0)
            {
                connection.Run(AddCounterSql, ("$table", table), ("$gap", NumberGap));
            }
        }

        return kept;
    }
}
