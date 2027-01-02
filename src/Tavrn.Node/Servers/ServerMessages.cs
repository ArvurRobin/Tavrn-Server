using Google.Protobuf;
using Microsoft.Data.Sqlite;
using Tavrn.Node.Accounts;
using Tavrn.Node.Personal;
using Tavrn.Node.Servers.Access;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Servers;

/// <summary>Describes a Server for an app, and leaves out what the person must not see.</summary>
internal static class ServerMessages
{
    /// <summary>How long a deleted Server can be restored.</summary>
    public static readonly TimeSpan ArchiveTime = TimeSpan.FromDays(30);

    public static Server Describe(ServerRow server)
    {
        return new Server
        {
            ServerId = ByteString.CopyFrom(server.Id.ToByteArray()),
            Name = server.Name,
            DisplayName = server.DisplayName,
            IsListed = server.IsListed,
            JoinMode = server.JoinMode,
            OwnerId = (ulong)server.Owner.Value,
            Description = server.Description,
            IconId = (ulong)server.Icon,
        };
    }

    /// <summary>Describes a Server for one of its members.</summary>
    public static JoinedServer DescribeJoined(SqliteConnection connection, ServerRow server, MemberAccess access)
    {
        bool canBeRestored = server.IsDeleted && !server.IsDeletedByNodeAdmin && access.IsOwner;
        return new JoinedServer
        {
            Server = Describe(server),
            IsSuspended = server.IsSuspended,
            SuspensionReason = access.IsAdmin ? server.SuspensionReason ?? "" : "",
            RestorableUntilMs = canBeRestored
                ? (ulong)(server.DeletedAt!.Value + (long)ArchiveTime.TotalMilliseconds)
                : 0,
            LongestMessage = SettingStore.Read(connection, server.Number, ServerSetting.MessageCharacters).Value,
            Notifications = { NotificationStore.List(connection, server.Number, access.Account) },
        };
    }

    /// <summary>Lists the Servers of an account as it sees them.</summary>
    public static List<JoinedServer> DescribeAllJoined(
        SqliteConnection connection,
        Permissions permissions,
        AccountId account)
    {
        return
        [
            .. ServerStore.ListJoined(connection, account)
                .Where(server => !server.IsDeletedByNodeAdmin)
                .Select(server => DescribeJoined(
                    connection,
                    server,
                    permissions.Find(connection, server.Number, account)!)),
        ];
    }

    /// <summary>Describes the channels that a member sees, and what the member may do.</summary>
    /// <param name="connection">Any connection.</param>
    /// <param name="server">Which Server.</param>
    /// <param name="access">What the member may do.</param>
    /// <param name="now">In milliseconds since 1970, UTC.</param>
    public static ServerAccess DescribeAccess(
        SqliteConnection connection,
        ServerNumber server,
        MemberAccess access,
        long now)
    {
        AccessProfile profile = access.Profile;
        List<Channel> channels = ChannelStore.List(connection, server);
        channels.RemoveAll(channel => !access.CanSee((long)channel.ChannelId));
        foreach (Channel channel in channels)
        {
            channel.Levels.AddRange(Levels.Describe(profile.GetChannelLevels((long)channel.ChannelId)));
            if (channel.Kind == ChannelKind.Forum)
            {
                channel.Tags.AddRange(ForumTagStore.List(connection, server, (long)channel.ChannelId));
            }
        }

        // A heading without channels would show that there are hidden ones. Whoever arranges channels needs to see all.
        List<Category> categories = ChannelStore.ListCategories(connection, server);
        if (profile.GetLevel(Permission.Channels) < PermissionLevels.ChannelsEdit)
        {
            categories.RemoveAll(category => channels.TrueForAll(channel => channel.CategoryId != category.CategoryId));
        }

        // Admins cannot be in a time-out, also if they were before they became Admin.
        TimeOut? timeOut = access.IsAdmin ? null : TimeOutStore.Find(connection, server, access.Account, now);
        return new ServerAccess
        {
            RoleId = (ulong)access.Role.Id,
            Levels = { Levels.Describe(profile.ServerLevels) },
            Categories = { categories },
            Channels = { channels },
            TimedOutUntilMs = (ulong)(timeOut?.EndsAt ?? 0),
            TimeOutReason = timeOut?.Reason ?? "",
        };
    }

    /// <summary>Describes all roles and groups. Their levels are only for members who may assign them.</summary>
    public static RoleList DescribeRoles(
        SqliteConnection connection,
        ServerNumber server,
        ServerLayout layout,
        bool showsLevels)
    {
        List<Role> roles = RoleStore.ListRoles(connection, server);
        List<Group> groups = RoleStore.ListGroups(connection, server);
        if (showsLevels)
        {
            roles.ForEach(role => role.Levels.AddRange(
                Levels.Describe(layout.FindRole((long)role.RoleId)!.Levels)));
            groups.ForEach(group => group.Levels.AddRange(
                Levels.Describe(layout.FindGroup((long)group.GroupId))));
        }

        return new RoleList { Roles = { roles }, Groups = { groups } };
    }

    /// <summary>Tells whether the member may see what each role allows.</summary>
    public static bool SeesRoleLevels(MemberAccess access)
    {
        return access.Profile.GetLevel(Permission.RolesAndGroups) >= PermissionLevels.RolesAndGroupsAssign;
    }
}
