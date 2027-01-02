using Microsoft.Data.Sqlite;
using Tavrn.Node.Accounts;
using Tavrn.Node.Events;
using Tavrn.Node.Files;
using Tavrn.Node.Servers.Access;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Servers;

/// <summary>What members do with the Server itself: load it, change it, delete it and hand it over.</summary>
internal static class ServerActions
{
    private const int LogPage = 50;

    /// <summary>Checks the name, the display name and how people join, and tidies them.</summary>
    /// <param name="name">Follows the rules for usernames, because both are part of addresses.</param>
    /// <param name="displayName">Is returned without spaces around it.</param>
    /// <param name="isListed">Whether everyone can find the Server.</param>
    /// <param name="joinMode">How people get in.</param>
    public static string CheckIdentity(string name, string displayName, bool isListed, JoinMode joinMode)
    {
        ServerContext.Require(Username.IsAllowed(name), ErrorCode.InvalidText);
        string? tidyName = EnteredText.TidyName(displayName, EnteredText.LongestDisplayName);
        ServerContext.Require(tidyName is not null, ErrorCode.InvalidText);

        // Nobody could find a hidden Server to join it openly or to apply.
        bool canJoin = joinMode == JoinMode.Invite
            || (isListed && joinMode is JoinMode.Open or JoinMode.Application);
        ServerContext.Require(canJoin, ErrorCode.InvalidRequest);
        return tidyName!;
    }

    /// <summary>Returns everything that an app shows of a Server, except for its members.</summary>
    public static Reply Load(ServerContext context)
    {
        var loaded = new LoadedServer
        {
            Server = ServerMessages.DescribeJoined(context.Connection, context.Row, context.Access),
        };
        if (!context.Row.IsSuspended && !context.Row.IsDeleted)
        {
            loaded.Rules = ServerStore.ReadRules(context.Connection, context.Server);
            loaded.Access = ServerMessages.DescribeAccess(
                context.Connection,
                context.Server,
                context.Access,
                context.Now);
            loaded.Roles = ServerMessages.DescribeRoles(
                context.Connection,
                context.Server,
                context.Permissions.GetLayout(context.Connection, context.Server),
                ServerMessages.SeesRoleLevels(context.Access));
        }

        return new Reply { LoadedServer = loaded };
    }

    public static Reply Change(ServerContext context, ChangeServerRequest request)
    {
        context.Require(Permission.ServerSettings, PermissionLevels.ServerSettingsChange);
        request.DisplayName = CheckIdentity(
            request.Name,
            request.DisplayName,
            request.IsListed,
            request.JoinMode);
        string? rules = EnteredText.TidyText(request.Rules, EnteredText.LongestRules);
        string? description = EnteredText.TidyText(request.Description, ProfileRules.LongestDescription);
        ServerContext.Require(rules is not null && description is not null, ErrorCode.InvalidText);
        ServerContext.Require(
            !ServerStore.IsNameTaken(context.Connection, context.Server, request.Name),
            ErrorCode.NameTaken);

        request.Rules = rules;
        request.Description = description;
        ServerStore.Change(context.Connection, context.Server, request);
        context.Log(LoggedAction.ServerChanged, subject: request.Name);
        context.Announce(EventKind.ServerChanged);
        return new Reply();
    }

    /// <summary>Gives the Server another icon, or takes it away.</summary>
    public static Reply SetIcon(ServerContext context, SetServerIconRequest request)
    {
        context.Require(Permission.ServerSettings, PermissionLevels.ServerSettingsChange);
        UploadRow? upload = request.UploadId == 0 ? null : UploadActions.FindOwn(context, request.UploadId);
        ServerContext.Require(upload is null or { IsForIcon: true }, ErrorCode.InvalidRequest);
        ServerContext.Require(upload is null or { FileNumber: not null }, ErrorCode.UploadIncomplete);
        IconStore.RemoveAll(context.Connection, context.Server);
        if (upload is not null)
        {
            IconStore.Add(context.Connection, context.Server, upload.Id);
        }

        context.Log(LoggedAction.ServerChanged, subject: context.Row.Name);
        context.Announce(EventKind.ServerChanged);
        return new Reply();
    }

    /// <summary>Moves the Server into the archive. Everyone except for the Owner loses it at once.</summary>
    public static Reply Delete(ServerContext context)
    {
        ServerContext.Require(context.Access.IsOwner, ErrorCode.NotAllowed);
        ServerStore.Archive(context.Connection, context.Server, isByNodeAdmin: false, context.Now);
        context.Log(LoggedAction.ServerDeleted);
        context.Announce(EventKind.ServerChanged);
        return new Reply();
    }

    /// <summary>Brings the Server back from the archive.</summary>
    public static Reply Restore(ServerContext context)
    {
        ServerContext.Require(context.Row.IsDeleted, ErrorCode.InvalidRequest);
        ServerContext.Require(!context.Row.IsExpired(context.Time), ErrorCode.NotFound);
        ServerContext.Require(
            ServerCreation.HasRoom(context.Connection, context.Account),
            ErrorCode.TooMany);
        ServerStore.Restore(context.Connection, context.Server);
        context.Log(LoggedAction.ServerRestored);
        context.Announce(EventKind.ServerChanged);
        return new Reply();
    }

    public static Reply HandOver(ServerContext context, HandOverServerRequest request)
    {
        ServerContext.Require(context.Access.IsOwner, ErrorCode.NotAllowed);
        var newOwner = new AccountId((long)request.NewOwnerId);
        ServerContext.Require(newOwner != context.Account, ErrorCode.InvalidRequest);
        ServerContext.Require(
            MemberStore.Find(context.Connection, context.Server, newOwner, context.Now) is not null,
            ErrorCode.NotFound);

        SetOwner(context.Connection, context.Permissions, context.Server, newOwner);
        context.Log(LoggedAction.ServerHandedOver, newOwner);
        return new Reply();
    }

    /// <summary>
    /// Makes a member the Owner. The Owner is always an Admin as well. The former one stays an Admin.
    /// </summary>
    public static void SetOwner(
        SqliteConnection connection,
        Permissions permissions,
        ServerNumber server,
        AccountId newOwner)
    {
        long adminRole = permissions.GetLayout(connection, server).AdminRole.Id;
        ServerStore.SetOwner(connection, server, newOwner);
        MemberStore.SetRole(connection, server, newOwner, adminRole);
        permissions.MarkChanged(connection, server);
        EventLog.AddForServer(connection, EventKind.ServerChanged, server);
        EventLog.AddForServer(connection, EventKind.MemberChanged, server, newOwner.Value);
        EventLog.AddForMember(connection, EventKind.AccessChanged, server, newOwner);
    }

    public static Reply ReadSettings(ServerContext context)
    {
        context.Require(Permission.ServerSettings, PermissionLevels.ServerSettingsView);
        IEnumerable<SettingValue> settings = SettingRules.All
            .Select(setting => SettingStore.Read(context.Connection, context.Server, setting));
        var list = new SettingList
        {
            Settings = { settings },
            StoredBytes = (ulong)FileStore.ReadStoredBytes(context.Connection, context.Server),
        };
        return new Reply { SettingList = list };
    }

    public static Reply ChangeSetting(ServerContext context, ChangeSettingRequest request)
    {
        context.Require(Permission.ServerSettings, PermissionLevels.ServerSettingsChange);
        ServerContext.Require(SettingRules.IsKnown(request.Setting), ErrorCode.InvalidRequest);
        SettingValue current = SettingStore.Read(context.Connection, context.Server, request.Setting);
        long? value = request.HasValue ? request.Value : null;
        ServerContext.Require(
            value is null || (value >= current.Lowest && value <= current.Highest),
            ErrorCode.OutsideLimits);

        SettingStore.SetValue(context.Connection, context.Server, request.Setting, value);
        uint newValue = SettingStore.Read(context.Connection, context.Server, request.Setting).Value;
        context.Log(LoggedAction.ServerSettingChanged, subject: $"{request.Setting}: {newValue}");
        if (request.Setting == ServerSetting.MessageCharacters)
        {
            // Apps show it to everyone who writes.
            context.Announce(EventKind.ServerChanged);
        }

        return new Reply();
    }

    public static Reply ReadLog(ServerContext context, ReadActionLogRequest request)
    {
        context.Require(Permission.ActionLog, PermissionLevels.ActionLogView);
        return new Reply
        {
            ActionLog = ActionLogs.ActionLogStore.Read(
                context.Connection,
                context.Server,
                (long)request.BeforeEntryId,
                LogPage),
        };
    }
}
