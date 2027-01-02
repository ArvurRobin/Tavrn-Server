using Microsoft.Data.Sqlite;
using Tavrn.Node.Accounts;
using Tavrn.Node.Events;
using Tavrn.Node.Personal;
using Tavrn.Node.Servers;
using Tavrn.Node.Servers.Access;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Gateway;

/// <summary>
/// Describes events about a Server, its roles and its members. Some people may see more than others, so there can be
/// several variants of the same event.
/// </summary>
internal sealed class ServerEvents
{
    private readonly Permissions _permissions;
    private readonly TimeProvider _time;

    public ServerEvents(Permissions permissions, TimeProvider time)
    {
        _permissions = permissions;
        _time = time;
    }

    /// <summary>Names what makes the message of this account different from the messages of others.</summary>
    public object ChooseVariant(
        SqliteConnection connection,
        EventKind kind,
        ServerNumber server,
        AccountId account,
        MemberAccess? access)
    {
        if (access is null)
        {
            return account;
        }

        return kind switch
        {
            // Contains what someone wants to be notified about, which most people never change.
            EventKind.ServerChanged when NotificationStore.HasAny(connection, server, account) => account,
            EventKind.ServerChanged => (access.IsAdmin, access.IsOwner),
            EventKind.AccessChanged when access.IsTimedOut(_time.GetUtcNow()) => account,
            EventKind.AccessChanged => (access.Profile, access.Role.Id),
            EventKind.RolesChanged => ServerMessages.SeesRoleLevels(access),
            EventKind.ApplicationsChanged => CanApprove(access),
            EventKind.MemberChanged => true,
            _ => account,
        };
    }

    /// <summary>
    /// Describes an event for one member, which is right for everyone with the same variant. Returns nothing if there
    /// is nothing to tell.
    /// </summary>
    public Event? Describe(
        SqliteConnection connection,
        StoredEvent stored,
        ServerRow server,
        AccountId account,
        MemberAccess? access)
    {
        if (stored.Kind == EventKind.ServerChanged)
        {
            return DescribeChange(connection, server, account, access);
        }

        if (stored.Kind == EventKind.ApplicationRefused)
        {
            return new Event { ApplicationRefused = new ApplicationRefused() };
        }

        // Nobody can open the Server while it is closed. When it opens again, apps load everything anew.
        if (access is null || server.IsSuspended || server.IsDeleted)
        {
            return null;
        }

        switch (stored.Kind)
        {
            case EventKind.AccessChanged:
                ServerAccess described = ServerMessages.DescribeAccess(connection, server.Number, access, GetNow());
                return new Event { AccessChanged = described };

            case EventKind.RolesChanged:
                RoleList roles = ServerMessages.DescribeRoles(
                    connection,
                    server.Number,
                    _permissions.GetLayout(connection, server.Number),
                    ServerMessages.SeesRoleLevels(access));
                return new Event { RolesChanged = roles };

            case EventKind.MemberChanged:
                return DescribeMember(connection, server.Number, new AccountId(stored.Item!.Value));

            case EventKind.ApplicationsChanged:
                return CanApprove(access) ? new Event { ApplicationsChanged = new ApplicationsChanged() } : null;

            default:
                throw new InvalidOperationException($"No message exists for the event {stored.Kind}.");
        }
    }

    private static Event DescribeChange(
        SqliteConnection connection,
        ServerRow server,
        AccountId account,
        MemberAccess? access)
    {
        bool isGone = access is null
            || (server.IsDeleted && (server.IsDeletedByNodeAdmin || !access.IsOwner));
        return isGone
            ? new Event
            {
                ServerRemoved = new ServerRemoved
                {
                    BanReason = BanStore.Find(connection, server.Number, account) ?? "",
                },
            }
            : new Event { ServerChanged = ServerMessages.DescribeJoined(connection, server, access!) };
    }

    private Event DescribeMember(SqliteConnection connection, ServerNumber server, AccountId account)
    {
        Member? member = MemberStore.Find(connection, server, account, GetNow());
        return member is null
            ? new Event { MemberRemoved = new MemberRemoved { AccountId = (ulong)account.Value } }
            : new Event { MemberChanged = member };
    }

    private static bool CanApprove(MemberAccess access)
    {
        return access.Profile.GetLevel(Permission.AddingMembers) >= PermissionLevels.AddingMembersApprove;
    }

    private long GetNow()
    {
        return _time.GetUtcNow().ToUnixTimeMilliseconds();
    }
}
