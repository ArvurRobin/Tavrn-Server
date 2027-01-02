using Microsoft.Data.Sqlite;
using Tavrn.Node.Accounts;
using Tavrn.Node.Backups;
using Tavrn.Node.Chat;
using Tavrn.Node.Profiles;
using Tavrn.Node.Repositories;
using Tavrn.Node.Servers;
using Tavrn.Node.Servers.Access;

namespace Tavrn.Node.Restore;

/// <summary>Deletes again in a restored database what people had deleted after the backup.</summary>
internal sealed class RepeatedDeletions
{
    private readonly SqliteConnection _connection;
    private readonly Permissions _permissions;
    private readonly long _now;

    public RepeatedDeletions(SqliteConnection connection, Permissions permissions, DateTimeOffset now)
    {
        _connection = connection;
        _permissions = permissions;
        _now = now.ToUnixTimeMilliseconds();
    }

    /// <summary>
    /// Repeats the entries in their order. What the backup does not contain is skipped, because it is already gone.
    /// </summary>
    /// <returns>Accounts that stay, because a Server of the backup still belongs to them.</returns>
    public IReadOnlyList<AccountId> Apply(IEnumerable<Deletion> deletions)
    {
        var kept = new HashSet<AccountId>();
        foreach (Deletion deletion in deletions)
        {
            if (deletion.Server is long server && ServerStore.Read(_connection, new ServerNumber(server)) is null)
            {
                continue;
            }

            if (deletion.Kind is DeletionKind.Account)
            {
                Apply(deletion, new AccountId(deletion.Account!.Value), kept);
            }
            else
            {
                Apply(deletion);
            }
        }

        return [.. kept];
    }

    private void Apply(Deletion deletion, AccountId account, HashSet<AccountId> kept)
    {
        kept.Remove(account);
        if (deletion.HappenedAt is not long deletedAt)
        {
            AccountDeletionStore.Restore(_connection, account, _now);
        }
        else if (Memberships.OwnsServer(_connection, account))
        {
            // In 30 days, the Server would be deleted together with the account.
            kept.Add(account);
        }
        else
        {
            AccountDeletionStore.Archive(_connection, account, deletion.Flag, deletedAt);
        }
    }

    private void Apply(Deletion deletion)
    {
        var server = new ServerNumber(deletion.Server ?? 0);
        long item = deletion.Item ?? 0;
        switch (deletion.Kind)
        {
            case DeletionKind.Message:
                MessageStore.Clear(_connection, server, item);
                break;
            case DeletionKind.Channel:
                ChannelStore.Remove(_connection, server, item);
                MessageRemovals.AddChannel(_connection, server, item);
                break;
            case DeletionKind.Thread:
                ThreadStore.Remove(_connection, server, item);
                MessageRemovals.AddThread(_connection, server, item);
                break;
            case DeletionKind.MessagesOfAuthor:
                RemoveMessagesOf(new AccountId(deletion.Account!.Value), deletion.Server, item);
                break;
            case DeletionKind.Server:
                SetServerDeleted(server, deletion);
                break;
            case DeletionKind.NewOwner:
                SetOwner(server, new AccountId(deletion.Account!.Value));
                break;
            case DeletionKind.Item:
                ItemStore.Remove(_connection, server, item);
                break;
            case DeletionKind.Thumbnail:
                ThumbnailStore.Remove(_connection, server, item);
                break;
            case DeletionKind.ProfilePicture:
                ProfileStore.RemovePicture(_connection, new AccountId(deletion.Account!.Value), item);
                break;
            case DeletionKind.ServerIcon:
                IconStore.Remove(_connection, server, item);
                break;
            case DeletionKind.RefusedAccount:
                AccountStore.RemoveWaiting(_connection, new AccountId(deletion.Account!.Value));
                break;
        }
    }

    private void RemoveMessagesOf(AccountId account, long? server, long lastMessage)
    {
        if (AccountStore.Exists(_connection, account))
        {
            MessageRemovals.AddAuthor(
                _connection,
                account,
                server is long number ? new ServerNumber(number) : null,
                lastMessage);
        }
    }

    private void SetServerDeleted(ServerNumber server, Deletion deletion)
    {
        if (deletion.HappenedAt is long deletedAt)
        {
            ServerStore.Archive(_connection, server, deletion.Flag, deletedAt);
        }
        else
        {
            ServerStore.Restore(_connection, server);
        }
    }

    private void SetOwner(ServerNumber server, AccountId owner)
    {
        // Someone who joined after the backup is not known in it.
        if (MemberStore.IsMember(_connection, server, owner))
        {
            ServerActions.SetOwner(_connection, _permissions, server, owner);
        }
    }
}
