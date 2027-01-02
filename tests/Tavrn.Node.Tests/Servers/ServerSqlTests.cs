using System.Reflection;
using System.Text.RegularExpressions;
using Tavrn.Node.ActionLogs;
using Tavrn.Node.Chat;
using Tavrn.Node.Exports;
using Tavrn.Node.Files;
using Tavrn.Node.Personal;
using Tavrn.Node.Profiles;
using Tavrn.Node.Reports;
using Tavrn.Node.Repositories;
using Tavrn.Node.Servers;
using Tavrn.Node.Tests.Accounts;
using Xunit;

namespace Tavrn.Node.Tests.Servers;

/// <summary>
/// Looks at every query about Servers. Many Servers share the same tables, so a query that forgets to name its Server
/// would show or change the data of others. And without an index, a large Server would slow down all of them.
/// </summary>
public sealed partial class ServerSqlTests : IAsyncLifetime
{
    /// <summary>These are meant to look at all Servers, each for a reason.</summary>
    private static readonly string[] s_acrossServers =
    [
        // The Servers of one account.
        "MemberStore.CountJoinedSql",
        "MemberStore.ListServersSql",
        "MemberStore.ForgetAccountSql",

        // An invitation is found by its secret code, and says itself to which Server it belongs.
        "JoinStore.FindInviteSql",

        // The daily clean-up.
        "JoinStore.RemoveOldInvitesSql",
        "JoinStore.RemoveOldApplicationsSql",
        "TimeOutStore.RemoveOldSql",

        // What one account has written everywhere, when it is deleted.
        "MessageStore.ListServersOfSql",
        "RemovalStore.ListOfAuthorEverywhereSql",
        "RemovalStore.ForgetMarksEverywhereSql",
        "ReportStore.RemoveOfReporterSql",

        // Only for Node Admins.
        "PublicReportStore.AddSql",
        "PublicReportStore.ListForNodeSql",
        "PublicReportStore.FindForNodeSql",
        "PublicReportStore.RemoveForNodeSql",

        // The counter of all messages, and the time at which each of its numbers was given out.
        "MessageStore.ReadNewestSql",
        "MessageStore.FindNextTimeSql",

        // The limit counts what one account has saved everywhere.
        "SavedStore.CountSql",

        // The Node looks for what is due, and acts for its author afterwards like for everyone who asks.
        "ScheduledStore.FindDueSql",
        "ScheduledStore.SetErrorSql",
        "ScheduledStore.PostponeSql",

        // The disk and its clean-up belong to the whole Node.
        "UploadStore.IsWaitingSql",
        "UploadStore.CountMissingBytesSql",
        "UploadStore.HasOldSql",
        "UploadStore.RemoveOldSql",

        // The Servers that use an item of another one.
        "ItemStore.ListUsersSql",

        // The values that count for all Servers.
        "SettingStore.ReadRuleSql",
        "SettingStore.SetRuleSql",
    ];

    private readonly TestAccounts _test = new();

    private static CancellationToken TestEnd => TestContext.Current.CancellationToken;

    public static TheoryData<string, string> EveryQuery()
    {
        var data = new TheoryData<string, string>();
        IEnumerable<Type> types = typeof(NodeHost).Assembly.GetTypes()
            .Where(type => type.Namespace is string name
                && (name.StartsWith(typeof(ServerStore).Namespace!, StringComparison.Ordinal)
                    || name == typeof(ActionLogStore).Namespace
                    || name == typeof(MessageStore).Namespace
                    || name == typeof(ReportStore).Namespace
                    || name == typeof(UploadStore).Namespace
                    || name == typeof(ItemStore).Namespace
                    || name == typeof(SavedStore).Namespace
                    || name == typeof(ProfileStore).Namespace
                    || name == typeof(AccountSections).Namespace));
        foreach (Type type in types)
        {
            const BindingFlags Constants =
                BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (FieldInfo field in type.GetFields(Constants))
            {
                if (field.IsLiteral && field.Name.EndsWith("Sql", StringComparison.Ordinal))
                {
                    data.Add($"{type.Name}.{field.Name}", (string)field.GetRawConstantValue()!);
                }
            }
        }

        return data;
    }

    public async ValueTask InitializeAsync()
    {
        await _test.OpenAsync(TestEnd);
    }

    public ValueTask DisposeAsync()
    {
        return _test.DisposeAsync();
    }

    [Fact]
    public void Queries_AreFound()
    {
        Assert.True(EveryQuery().Count > 80);
    }

    [Theory]
    [MemberData(nameof(EveryQuery))]
    public void Query_NamesItsServer(string name, string sql)
    {
        if (name.StartsWith("AccountSections.", StringComparison.Ordinal))
        {
            // An export contains one person's data of all Servers.
            Assert.Contains("= $account", sql, StringComparison.Ordinal);
            return;
        }

        // The table of the Servers itself has other ways to find one, and is checked by the tests of each request.
        if (!TablesOfServers().IsMatch(sql) || name.StartsWith("ServerStore.", StringComparison.Ordinal))
        {
            return;
        }

        Assert.NotEqual(s_acrossServers.Contains(name), sql.Contains("$server", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(EveryQuery))]
    public async Task Query_UsesAnIndex(string name, string sql)
    {
        // The clean-up visits every Server once a day, and only Node Admins see the short list of those who may create
        // Servers. The counters are tiny tables. Of the lists of what is to be deleted, only the first rows are read.
        // An export is rare enough to read the log once.
        if (name is "ServerStore.ListNumbersSql" or "ServerCreation.ListCreatorsSql"
            or "MessageStore.ReadNewestSql" or "RemovalStore.FindNextSql" or "RemovalStore.HasRemovedTitlesSql"
            or "RemovalStore.ForgetTitlesSql" or "AccountSections.LogEntriesSql")
        {
            return;
        }

        string plan = await _test.ExplainAsync(sql, TestEnd);

        // Adding single rows and reading counters needs no table to be searched. Results of a part of the query were
        // found with an index before, and the search itself is one.
        Assert.DoesNotMatch(TableScan(), plan);

        // These contain all messages of a Server, or all with files. SQLite takes them to be short, and would prefer
        // them even to the index of the words. Exports and the removal of a Server do need all of them.
        if (name.StartsWith("MessageReader.", StringComparison.Ordinal)
            && !name.StartsWith("MessageReader.Browse", StringComparison.Ordinal))
        {
            Assert.DoesNotContain("messages_by_server", plan, StringComparison.Ordinal);
            Assert.DoesNotContain("messages_with_files", plan, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("SearchSql")]
    [InlineData("SearchTitlesSql")]
    public async Task Search_BeginsWithTheWords(string name)
    {
        string sql = (string)EveryQuery().Single(one => one.Data.Item1 == "MessageReader." + name).Data.Item2;

        string plan = await _test.ExplainAsync(sql, TestEnd);

        Assert.Matches("^SCAN (message|title)_search VIRTUAL TABLE", plan);
    }

    [GeneratedRegex(
        @"\b(roles|groups|role_levels|group_levels|server_members|group_members|categories|channels|channel_levels"
            + @"|server_invites|server_applications|server_bans|server_time_outs|server_limits|server_settings"
            + @"|messages|threads|reactions|mentions|polls|poll_options|poll_votes|read_markers|reports"
            + @"|uploads|attachments|repository_items|foreign_items|forum_tags|post_tags|channel_thumbnails"
            + @"|category_levels|notification_settings|saved_messages|scheduled_messages|forwards|server_icons)\b")]
    private static partial Regex TablesOfServers();

    // The last two indexes only contain the few rows that the query needs.
    [GeneratedRegex(@"SCAN (?!CONSTANT ROW|\(subquery|places\b|\w+ VIRTUAL TABLE INDEX"
        + @"|files USING INDEX unused_files|uploads USING INDEX unfinished_uploads)")]
    private static partial Regex TableScan();
}
