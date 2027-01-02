using Microsoft.Data.Sqlite;
using Tavrn.Hosting.Security;
using Tavrn.Node.Accounts;
using Tavrn.Node.Chat;
using Tavrn.Node.Events;
using Tavrn.Node.Repositories;
using Tavrn.Node.Servers.Access;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Servers;

/// <summary>How people find a Server, get in and leave again.</summary>
internal static class Joining
{
    /// <summary>Limits what has to be sent when an app connects.</summary>
    public const int MostJoined = 100;

    private const int ServersPerPage = 50;

    /// <summary>Lists the Servers that everyone on the Node can find.</summary>
    public static Reply List(SqliteConnection connection, AccountId account, ListServersRequest request)
    {
        // One more than shown, which tells whether there are more.
        List<(ServerRow Server, int Members)> found =
            ServerStore.ListListed(connection, request.AfterName, ServersPerPage + 1);
        IEnumerable<ListedServer> listed = found.Take(ServersPerPage)
            .Select(entry => DescribeListed(connection, account, entry.Server, (uint)entry.Members));
        return new Reply
        {
            ServerList = new ServerList { Servers = { listed }, HasMore = found.Count > ServersPerPage },
        };
    }

    /// <summary>Shows a Server to someone who may want to join it.</summary>
    /// <param name="connection">Any connection.</param>
    /// <param name="account">Who wants to see it.</param>
    /// <param name="id">The ID of a listed Server.</param>
    /// <param name="inviteCode">The code of an invitation, which counts instead of the ID. Can be empty.</param>
    /// <param name="now">In milliseconds since 1970, UTC.</param>
    public static Reply Preview(
        SqliteConnection connection,
        AccountId account,
        ServerId? id,
        string inviteCode,
        long now)
    {
        (ServerRow server, _) = FindEntrance(connection, id, inviteCode, now);
        var preview = new ServerPreview
        {
            Server = DescribeListed(connection, account, server, MemberStore.Count(connection, server.Number)),
            Rules = ServerStore.ReadRules(connection, server.Number),
            BanReason = BanStore.Find(connection, server.Number, account) ?? "",
        };
        return new Reply { ServerPreview = preview };
    }

    /// <summary>Lets someone in, or stores an application if someone on the Server has to decide.</summary>
    /// <returns>Which Server it is, and whether the person still has to wait.</returns>
    /// <exception cref="RefusedException">The person cannot join.</exception>
    public static (ServerRow Server, bool IsWaiting) Join(
        SqliteConnection connection,
        Permissions permissions,
        AccountId account,
        ServerId? id,
        JoinServerRequest request,
        long now)
    {
        (ServerRow server, FoundInvite? invite) = FindEntrance(connection, id, request.InviteCode, now);
        ServerContext.Require(
            BanStore.Find(connection, server.Number, account) is null,
            ErrorCode.Banned);
        ServerContext.Require(
            !MemberStore.IsMember(connection, server.Number, account),
            ErrorCode.AlreadyMember);
        ServerContext.Require(
            request.AcceptsRules || ServerStore.ReadRules(connection, server.Number) == "",
            ErrorCode.RulesNotAccepted);
        ServerContext.Require(MemberStore.CountJoined(connection, account) < MostJoined, ErrorCode.TooMany);

        if (invite is null && server.JoinMode != JoinMode.Open)
        {
            ApplicationActions.Apply(connection, server, account, request.Message, now);
            return (server, IsWaiting: true);
        }

        if (invite is not null)
        {
            JoinStore.UseInvite(connection, server.Number, invite.Invite);
        }

        AddMember(connection, permissions, server.Number, account);
        return (server, IsWaiting: false);
    }

    public static Reply Leave(ServerContext context, LeaveServerRequest request)
    {
        ServerContext.Require(!context.Access.IsOwner, ErrorCode.IsOwner);
        if (request.DeletesMessages)
        {
            MessageRemovals.AddAuthor(context.Connection, context.Account, context.Server);
            ItemActions.RemoveAllOf(context.Connection, context.Account, context.Server);
        }

        RemoveMember(context.Connection, context.Permissions, context.Server, context.Account);
        return new Reply();
    }

    /// <summary>Makes someone a member, however it came to that.</summary>
    public static void AddMember(
        SqliteConnection connection,
        Permissions permissions,
        ServerNumber server,
        AccountId account)
    {
        bool hadApplied = JoinStore.RemoveApplication(connection, server, account);
        MemberStore.Add(connection, server, account, permissions.GetLayout(connection, server).UserRole.Id);
        ReadMarkerStore.Start(connection, server, account);
        permissions.MarkChanged(connection, server);
        EventLog.AddForMember(connection, EventKind.ServerChanged, server, account);
        EventLog.AddForServer(connection, EventKind.MemberChanged, server, account.Value);
        if (hadApplied)
        {
            EventLog.AddForServer(connection, EventKind.ApplicationsChanged, server);
        }
    }

    /// <summary>Removes a member, however it came to that.</summary>
    public static void RemoveMember(
        SqliteConnection connection,
        Permissions permissions,
        ServerNumber server,
        AccountId account)
    {
        MemberStore.Remove(connection, server, account);
        permissions.MarkChanged(connection, server);
        EventLog.AddForServer(connection, EventKind.MemberChanged, server, account.Value);
        EventLog.AddForMember(connection, EventKind.ServerChanged, server, account);
    }

    /// <summary>Finds the Server that someone wants to join, by an invitation or by its public ID.</summary>
    /// <exception cref="RefusedException">
    /// There is no such Server, or this person must not learn about it. Both look the same.
    /// </exception>
    private static (ServerRow Server, FoundInvite? Invite) FindEntrance(
        SqliteConnection connection,
        ServerId? id,
        string inviteCode,
        long now)
    {
        FoundInvite? invite = OneTimeCode.TryRead(inviteCode, out OneTimeCode? code)
            ? JoinStore.FindInvite(connection, code.Hash(), now)
            : null;
        ServerContext.Require(inviteCode == "" || invite is not null, ErrorCode.NotFound);

        ServerRow? server = invite is not null
            ? ServerStore.Read(connection, invite.Server)
            : id is ServerId known ? ServerStore.Find(connection, known) : null;
        bool isVisible = server is not null
            && !server.IsDeleted
            && !server.IsSuspended
            && (invite is not null || server.IsListed);
        ServerContext.Require(isVisible, ErrorCode.NotFound);
        return (server!, invite);
    }

    /// <summary>
    /// Finds a Server whose icon someone wants to see: the person is a member, can find it on the Node, or has an
    /// invitation.
    /// </summary>
    /// <exception cref="RefusedException">There is no such Server, or this person must not learn about it.</exception>
    public static ServerNumber FindForIcon(
        SqliteConnection connection,
        AccountId account,
        ServerId id,
        string inviteCode,
        long now)
    {
        ServerRow? known = ServerStore.Find(connection, id);
        if (known is { IsDeleted: false } && MemberStore.IsMember(connection, known.Number, account))
        {
            return known.Number;
        }

        (ServerRow server, _) = FindEntrance(connection, id, inviteCode, now);
        ServerContext.Require(server.Id == id, ErrorCode.NotFound);
        return server.Number;
    }

    private static ListedServer DescribeListed(
        SqliteConnection connection,
        AccountId account,
        ServerRow server,
        uint members)
    {
        return new ListedServer
        {
            Server = ServerMessages.Describe(server),
            MemberCount = members,
            IsMember = MemberStore.IsMember(connection, server.Number, account),
            HasApplied = JoinStore.HasApplied(connection, server.Number, account),
        };
    }
}
