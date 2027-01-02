using Tavrn.Hosting.Storage;
using Tavrn.Node.Accounts;
using Tavrn.Node.Profiles;
using Tavrn.Node.Servers;
using Tavrn.Node.Servers.Access;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;
using Content = Tavrn.Protocol.Messages.Request.ContentOneofCase;

namespace Tavrn.Node.Personal;

/// <summary>Answers what people ask about themselves, independently of a single Server.</summary>
internal sealed class PersonalRequests
{
    private readonly Database _database;
    private readonly Permissions _permissions;

    public PersonalRequests(Database database, Permissions permissions)
    {
        _database = database;
        _permissions = permissions;
    }

    /// <returns>The reply, or nothing if the request is another one.</returns>
    /// <exception cref="RefusedException">The request is not possible.</exception>
    public async Task<Reply?> TryAnswerAsync(AccountId account, Request request, CancellationToken cancellationToken)
    {
        return request.ContentCase switch
        {
            // Nothing has to remember the action ID, because the same text twice does no harm.
            Content.ChangeAbout => await _database.WriteAsync(
                connection => ProfileActions.ChangeAbout(connection, account, request.ChangeAbout),
                cancellationToken),
            Content.ListMentions => await _database.ReadAsync(
                connection => FoundMessages.ListMentions(
                    connection,
                    _permissions,
                    account,
                    ReadServer(request),
                    request.ListMentions),
                cancellationToken),
            Content.ListSavedMessages => await _database.ReadAsync(
                connection => FoundMessages.ListSaved(
                    connection,
                    _permissions,
                    account,
                    ReadServer(request),
                    request.ListSavedMessages),
                cancellationToken),
            _ => null,
        };
    }

    /// <returns>Nothing if the request is about all Servers.</returns>
    private static ServerId? ReadServer(Request request)
    {
        ServerId? server = ServerRequests.ReadServerId(request);
        ServerContext.Require(server is not null || request.ServerId.IsEmpty, ErrorCode.InvalidRequest);
        return server;
    }
}
