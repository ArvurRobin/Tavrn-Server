using System.Buffers.Binary;
using Microsoft.Data.Sqlite;
using Tavrn.Hosting.Storage;
using Tavrn.Node.Accounts;
using Tavrn.Node.Events;
using Tavrn.Node.Personal;
using Tavrn.Node.Servers.Access;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;
using Content = Tavrn.Protocol.Messages.Request.ContentOneofCase;

namespace Tavrn.Node.Servers;

/// <summary>
/// The only way to the Servers. For everything except for what visitors can do, it finds the Server and checks that the
/// account is a member, before anything else happens. Whoever is none gets the same answer as for a Server that does
/// not exist.
/// </summary>
internal sealed class ServerRequests
{
    private readonly Database _database;
    private readonly ServerServices _services;
    private readonly TimeProvider _time;
    private readonly VisitorRequests _visitors;
    private readonly PersonalRequests _personal;

    public ServerRequests(Database database, ServerServices services, TimeProvider time)
    {
        _database = database;
        _services = services;
        _time = time;
        _visitors = new VisitorRequests(database, services.Permissions, time);
        _personal = new PersonalRequests(database, services.Permissions);
    }

    /// <summary>Answers a request about Servers.</summary>
    /// <returns>The reply, or nothing if the request is not about Servers.</returns>
    public async Task<Reply?> TryAnswerAsync(AccountId account, Request request, CancellationToken cancellationToken)
    {
        try
        {
            return await _visitors.TryAnswerAsync(account, request, cancellationToken)
                ?? await _personal.TryAnswerAsync(account, request, cancellationToken)
                ?? await TryAnswerMemberAsync(account, request, cancellationToken);
        }
        catch (RefusedException refusal)
        {
            return refusal.ToReply();
        }
    }

    /// <summary>
    /// Reads something for a web request, after the same checks as for every other request of a member.
    /// </summary>
    /// <param name="account">Who asks.</param>
    /// <param name="server">On which Server.</param>
    /// <param name="read">Checks what the member may do, and reads what it needs.</param>
    /// <param name="cancellationToken">Gives up waiting.</param>
    /// <exception cref="RefusedException">The member may not do that, or is none.</exception>
    public Task<T> ReadAsync<T>(
        AccountId account,
        ServerId server,
        Func<ServerContext, T> read,
        CancellationToken cancellationToken)
    {
        return _database.ReadAsync(
            connection => read(CreateContext(connection, account, server, worksSuspended: false, worksDeleted: false)),
            cancellationToken).AsTask();
    }

    /// <summary>
    /// Changes something for a member who is not asking at the moment, after the same checks as if it were so.
    /// </summary>
    /// <param name="account">For whom.</param>
    /// <param name="server">On which Server.</param>
    /// <param name="change">Checks what the member may do, and makes the change.</param>
    /// <param name="cancellationToken">Gives up waiting.</param>
    /// <exception cref="RefusedException">The member may not do that, or is none. Nothing was changed.</exception>
    public Task<T> ChangeAsync<T>(
        AccountId account,
        ServerId server,
        Func<ServerContext, T> change,
        CancellationToken cancellationToken)
    {
        return _database.WriteAsync(
            FindSource(server.ToByteArray()),
            connection => change(
                CreateContext(connection, account, server, worksSuspended: false, worksDeleted: false)),
            cancellationToken).AsTask();
    }

    /// <summary>Returns which Server a request is about, or nothing if it does not say so correctly.</summary>
    public static ServerId? ReadServerId(Request request)
    {
        return ServerId.TryRead(request.ServerId.Span, out ServerId id) ? id : null;
    }

    private async Task<Reply?> TryAnswerMemberAsync(
        AccountId account,
        Request request,
        CancellationToken cancellationToken)
    {
        if (ServerRoutes.Find(request.ContentCase) is not ServerRoute route)
        {
            return null;
        }

        if (!route.IsChange)
        {
            return await _database.ReadAsync(
                connection => route.Answer(CreateContext(connection, account, request, route), request),
                cancellationToken);
        }

        if (route.IsRepeatable)
        {
            return await _database.WriteAsync(
                FindSource(request.ServerId.Span),
                connection => route.Answer(CreateContext(connection, account, request, route), request),
                cancellationToken);
        }

        ServerContext.Require(ActionId.TryRead(request.ActionId, out ActionId? action), ErrorCode.InvalidRequest);
        CountMessage(account, request.ContentCase);
        return await _database.WriteAsync(
            FindSource(request.ServerId.Span),
            connection => Change(connection, account, request, route, action!.Value),
            cancellationToken);
    }

    /// <summary>
    /// Counts a message for the limit of its author. This happens before the request waits for the database, so that
    /// nobody can fill the queue.
    /// </summary>
    private void CountMessage(AccountId account, Content content)
    {
        bool isMessage = content is Content.SendMessage
            or Content.EditMessage
            or Content.CreatePost
            or Content.ForwardMessage
            or Content.ScheduleMessage;
        if (!isMessage)
        {
            return;
        }

        TimeSpan wait = _services.Limits.Count(account);
        if (wait > TimeSpan.Zero)
        {
            throw new RefusedException(ErrorCode.TryAgain, wait);
        }
    }

    /// <summary>
    /// Returns a number for the Server, so that the database takes the changes of each Server in turn. A part of its
    /// random ID is enough: if two Servers ever had the same number, they would only share their turn.
    /// </summary>
    private static long FindSource(ReadOnlySpan<byte> id)
    {
        return id.Length < sizeof(long) ? 0 : BinaryPrimitives.ReadInt64LittleEndian(id);
    }

    private Reply Change(
        SqliteConnection connection,
        AccountId account,
        Request request,
        ServerRoute route,
        ActionId action)
    {
        long? repeated = HandledActions.Find(connection, account, action);
        if (repeated is long outcome && !route.AnswersRepeats)
        {
            // Done before, but the answer got lost. Checking again would be wrong: whoever has left a Server is no
            // longer a member when the same request comes again.
            return outcome == 0 ? new Reply() : new Reply { CreatedId = (ulong)outcome };
        }

        ServerContext context = CreateContext(connection, account, request, route);
        Reply reply = route.Answer(context, request);
        if (repeated is null)
        {
            HandledActions.Add(connection, account, action, FindCreated(reply), context.Time);
        }

        return reply;
    }

    private static long FindCreated(Reply reply)
    {
        return reply.ContentCase switch
        {
            Reply.ContentOneofCase.CreatedId => (long)reply.CreatedId,
            Reply.ContentOneofCase.CreatedInvite => (long)reply.CreatedInvite.InviteId,
            _ => 0,
        };
    }

    private ServerContext CreateContext(
        SqliteConnection connection,
        AccountId account,
        Request request,
        ServerRoute route)
    {
        return CreateContext(connection, account, ReadServerId(request), route.WorksSuspended, route.WorksDeleted);
    }

    private ServerContext CreateContext(
        SqliteConnection connection,
        AccountId account,
        ServerId? serverId,
        bool worksSuspended,
        bool worksDeleted)
    {
        ServerRow? server = serverId is ServerId id ? ServerStore.Find(connection, id) : null;
        MemberAccess? access = server is null ? null : _services.Permissions.Find(connection, server.Number, account);
        ServerContext.Require(access is not null, ErrorCode.NotFound);

        // For everyone except its Owner, a deleted Server no longer exists.
        bool isInReach = !server!.IsDeleted
            || (worksDeleted && access!.IsOwner && !server.IsDeletedByNodeAdmin);
        ServerContext.Require(isInReach, ErrorCode.NotFound);
        ServerContext.Require(!server.IsSuspended || worksSuspended, ErrorCode.ServerSuspended);
        return new ServerContext(connection, server, access!, _services, _time.GetUtcNow());
    }
}
