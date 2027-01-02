using Tavrn.Node.Servers;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Chat;

/// <summary>Lets members wait between two messages, if the channel wants that.</summary>
internal static class SlowModeRule
{
    /// <summary>Ends the request with an error if the member has to wait.</summary>
    /// <param name="context">Who wants to send something.</param>
    /// <param name="place">The channel or post. A forum itself stands for its new posts.</param>
    public static void Require(ServerContext context, Place place)
    {
        if (ReadPause(context, place) == TimeSpan.Zero)
        {
            return;
        }

        TimeSpan wait = context.Services.SlowMode.GetWait(context.Account, place, context.Time);
        if (wait > TimeSpan.Zero)
        {
            throw new RefusedException(ErrorCode.TryAgain, wait);
        }
    }

    /// <summary>Counts something that was sent. Comes last, because what was refused must not count.</summary>
    public static void Note(ServerContext context, Place place)
    {
        TimeSpan pause = ReadPause(context, place);
        if (pause > TimeSpan.Zero)
        {
            context.Services.SlowMode.Note(context.Account, place, pause, context.Time);
        }
    }

    private static TimeSpan ReadPause(ServerContext context, Place place)
    {
        long seconds = ChannelStore.ReadSlowMode(context.Connection, context.Server, place.Channel);
        bool mustWait = seconds > 0
            && !context.Access.CanInChannel(
                place.Channel,
                Permission.ModerateMessages,
                PermissionLevels.ModerateMessagesDelete,
                context.Time);
        return mustWait ? TimeSpan.FromSeconds(seconds) : TimeSpan.Zero;
    }
}
