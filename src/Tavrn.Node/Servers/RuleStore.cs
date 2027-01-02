using Microsoft.Data.Sqlite;
using Tavrn.Hosting.Storage;
using Tavrn.Node.Servers.Access;

namespace Tavrn.Node.Servers;

/// <summary>SQL for the rules of channels and categories. Both have a table of the same form.</summary>
internal static class RuleStore
{
    private const string RemoveOfChannelSql = """
        DELETE FROM channel_levels
        WHERE server_number = $server AND channel_id = $place AND target_kind = $kind AND target_id = $target
        """;

    private const string RemoveOfCategorySql = """
        DELETE FROM category_levels
        WHERE server_number = $server AND category_id = $place AND target_kind = $kind AND target_id = $target
        """;

    private const string AddToChannelSql = """
        INSERT INTO channel_levels (server_number, channel_id, target_kind, target_id, permission, level)
        VALUES ($server, $place, $kind, $target, $permission, $level)
        """;

    private const string AddToCategorySql = """
        INSERT INTO category_levels (server_number, category_id, target_kind, target_id, permission, level)
        VALUES ($server, $place, $kind, $target, $permission, $level)
        """;

    private const string ListOfChannelSql = """
        SELECT DISTINCT target_kind, target_id FROM channel_levels
        WHERE server_number = $server AND channel_id = $place
        """;

    private const string ListOfCategorySql = """
        SELECT DISTINCT target_kind, target_id FROM category_levels
        WHERE server_number = $server AND category_id = $place
        """;

    /// <summary>Replaces the rule for a role, a group or an account.</summary>
    /// <param name="connection">The connection of the change.</param>
    /// <param name="server">Which Server.</param>
    /// <param name="place">Where it counts.</param>
    /// <param name="target">For whom.</param>
    /// <param name="levels">Permissions that the rule says nothing about have <see cref="Levels.NotSet"/>.</param>
    public static void Set(
        SqliteConnection connection,
        ServerNumber server,
        RulePlace place,
        RuleTarget target,
        byte[] levels)
    {
        connection.Run(
            place.IsCategory ? RemoveOfCategorySql : RemoveOfChannelSql,
            ("$server", server.Value),
            ("$place", place.Id),
            ("$kind", (long)target.Kind),
            ("$target", target.Id));
        foreach ((int permission, byte level) in levels.Index().Skip(1).Where(entry => entry.Item != Levels.NotSet))
        {
            connection.Run(
                place.IsCategory ? AddToCategorySql : AddToChannelSql,
                ("$server", server.Value),
                ("$place", place.Id),
                ("$kind", (long)target.Kind),
                ("$target", target.Id),
                ("$permission", permission),
                ("$level", (long)level));
        }
    }

    /// <summary>Lists for whom there are rules.</summary>
    public static List<RuleTarget> ListTargets(SqliteConnection connection, ServerNumber server, RulePlace place)
    {
        return connection.ReadAll(
            place.IsCategory ? ListOfCategorySql : ListOfChannelSql,
            row => new RuleTarget((RuleTargetKind)row.GetInt64(0), row.GetInt64(1)),
            ("$server", server.Value),
            ("$place", place.Id));
    }
}
