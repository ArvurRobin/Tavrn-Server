using Tavrn.Node.Events;
using Tavrn.Node.Servers;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Personal;

/// <summary>
/// Keeps what members want to be notified about, so that it is the same on all of their devices. The apps follow it
/// themselves, see <see cref="NotificationRules"/>.
/// </summary>
internal static class NotificationActions
{
    public static Reply Set(ServerContext context, SetNotificationsRequest request)
    {
        NotificationSetting? setting = request.Setting;
        ServerContext.Require(
            setting is not null
                && Enum.IsDefined(setting.Level)
                && setting.MutedUntilMs <= NotificationRules.Forever,
            ErrorCode.InvalidRequest);
        ServerContext.Require(
            setting!.ChannelId == 0 || context.Access.CanSee((long)setting.ChannelId),
            ErrorCode.NotFound);

        bool isNormal = (setting.Level == NotificationLevel.Unspecified
                || (setting.ChannelId == 0 && setting.Level == NotificationLevel.Everything))
            && setting.MutedUntilMs <= (ulong)context.Now;
        NotificationSetting? stored = NotificationStore.List(context.Connection, context.Server, context.Account)
            .Find(one => one.ChannelId == setting.ChannelId);
        if (isNormal ? stored is null : setting.Equals(stored))
        {
            return new Reply();
        }

        if (isNormal)
        {
            NotificationStore.Remove(context.Connection, context.Server, context.Account, setting.ChannelId);
        }
        else
        {
            NotificationStore.Set(context.Connection, context.Server, context.Account, setting);
        }

        // The other devices get it together with the rest of the Server.
        EventLog.AddForMember(context.Connection, EventKind.ServerChanged, context.Server, context.Account);
        return new Reply();
    }
}
