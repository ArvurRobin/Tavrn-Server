using Google.Protobuf;
using Microsoft.Data.Sqlite;
using Tavrn.Node.Accounts;
using Tavrn.Node.Chat;
using Tavrn.Node.Servers;
using Tavrn.Node.Servers.Access;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;
using Thread = Tavrn.Protocol.Messages.Thread;

namespace Tavrn.Node.Personal;

/// <summary>
/// Lists messages from all Servers of a person in one place. Each Server is asked for its own newest messages, and only
/// in the channels that the person can read there at the moment.
/// </summary>
internal static class FoundMessages
{
    private const int MessagesPerPage = 25;

    /// <summary>Returns the numbers of the newest messages on one Server, at most as many as asked for.</summary>
    private delegate IEnumerable<long> Finder(ServerRow server, MemberAccess access, string channels, int most);

    /// <summary>Lists where someone is mentioned.</summary>
    /// <param name="connection">Any connection.</param>
    /// <param name="permissions">What the person may read.</param>
    /// <param name="account">Who asks.</param>
    /// <param name="server">Only this Server, or nothing for all.</param>
    /// <param name="request">What else is wanted.</param>
    public static Reply ListMentions(
        SqliteConnection connection,
        Permissions permissions,
        AccountId account,
        ServerId? server,
        ListMentionsRequest request)
    {
        long before = MessageActions.ReadLimit(request.BeforeMessageId);
        return List(connection, permissions, account, server, Find);

        IEnumerable<long> Find(ServerRow one, MemberAccess access, string channels, int most)
        {
            // A message can mention someone in several ways.
            return ListTargets(connection, one.Number, access, request.OnlyByName)
                .SelectMany(target => MentionStore.List(
                    connection,
                    one.Number,
                    account,
                    target,
                    channels,
                    before,
                    most))
                .Distinct();
        }
    }

    /// <summary>Lists what someone has saved.</summary>
    /// <param name="connection">Any connection.</param>
    /// <param name="permissions">What the person may read.</param>
    /// <param name="account">Who asks.</param>
    /// <param name="server">Only this Server, or nothing for all.</param>
    /// <param name="request">Where to continue.</param>
    public static Reply ListSaved(
        SqliteConnection connection,
        Permissions permissions,
        AccountId account,
        ServerId? server,
        ListSavedMessagesRequest request)
    {
        long before = MessageActions.ReadLimit(request.BeforeMessageId);
        return List(
            connection,
            permissions,
            account,
            server,
            (one, _, channels, most) => SavedStore.List(connection, one.Number, account, channels, before, most));
    }

    private static List<Mention> ListTargets(
        SqliteConnection connection,
        ServerNumber server,
        MemberAccess access,
        bool onlyByName)
    {
        var targets = new List<Mention> { new(MentionKind.Account, access.Account.Value) };
        if (!onlyByName)
        {
            targets.Add(new Mention(MentionKind.Role, access.Role.Id));
            targets.Add(new Mention(MentionKind.Everyone, 0));
            targets.AddRange(LayoutStore.ReadGroupsOf(connection, server, access.Account)
                .Select(group => new Mention(MentionKind.Group, group)));
        }

        return targets;
    }

    private static Reply List(
        SqliteConnection connection,
        Permissions permissions,
        AccountId account,
        ServerId? only,
        Finder find)
    {
        List<ServerRow> servers = ServerStore.ListJoined(connection, account);
        servers.RemoveAll(one => one.IsDeleted || one.IsSuspended || (only is ServerId id && one.Id != id));
        ServerContext.Require(only is null || servers.Count > 0, ErrorCode.NotFound);

        // One more than shown, which tells whether there are more.
        var found = new List<(ServerRow Server, long Message)>();
        foreach (ServerRow server in servers)
        {
            MemberAccess access = permissions.Find(connection, server.Number, account)!;
            found.AddRange(find(server, access, SearchActions.ListReadable(access), MessagesPerPage + 1)
                .Select(message => (server, message)));
        }

        List<(ServerRow Server, long Message)> newest =
        [
            .. found.OrderByDescending(one => one.Message).Take(MessagesPerPage),
        ];
        var list = new FoundMessageList { HasMore = found.Count > MessagesPerPage };
        Fill(connection, account, newest, list);
        return new Reply { FoundMessageList = list };
    }

    private static void Fill(
        SqliteConnection connection,
        AccountId account,
        List<(ServerRow Server, long Message)> found,
        FoundMessageList list)
    {
        var messages = new List<FoundMessage>(found.Count);
        foreach (IGrouping<ServerRow, long> ofServer in found.GroupBy(one => one.Server, one => one.Message))
        {
            ServerRow server = ofServer.Key;
            Dictionary<ulong, Message> read = MessageReader.ReadAll(
                connection,
                server.Number,
                account,
                ofServer.Select(message => (ulong)message));
            var id = ByteString.CopyFrom(server.Id.ToByteArray());
            messages.AddRange(read.Values.Select(message => new FoundMessage { ServerId = id, Message = message }));
            list.Threads.AddRange(read.Values
                .Select(message => message.ThreadId)
                .Where(thread => thread != 0)
                .Distinct()
                .Select(thread => ThreadStore.Describe(connection, server.Number, (long)thread))
                .OfType<Thread>());
        }

        list.Messages.AddRange(messages.OrderByDescending(message => message.Message.MessageId));
    }
}
