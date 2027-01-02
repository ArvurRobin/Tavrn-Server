using Tavrn.Node.Chat;
using Tavrn.Node.Events;
using Tavrn.Node.Servers;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Personal;

/// <summary>Puts messages on the personal list of a member. Nobody else learns about it.</summary>
internal static class SavedActions
{
    // The list is for finding something again, not for keeping copies of whole channels.
    private const int MostPerAccount = 500;

    public static Reply Save(ServerContext context, SaveMessageRequest request)
    {
        long message = (long)request.MessageId;
        if (Change(context, request, message))
        {
            EventLog.AddForMember(
                context.Connection,
                EventKind.OwnMarksChanged,
                context.Server,
                context.Account,
                message);
        }

        return new Reply();
    }

    /// <returns>False if nothing has changed.</returns>
    private static bool Change(ServerContext context, SaveMessageRequest request, long message)
    {
        if (!request.IsSaved)
        {
            // Also works for messages that the member can no longer read.
            return SavedStore.Remove(context.Connection, context.Server, context.Account, message);
        }

        MessageActions.FindReadable(context, request.MessageId);
        if (!SavedStore.Add(context.Connection, context.Server, context.Account, message))
        {
            return false;
        }

        ServerContext.Require(
            SavedStore.Count(context.Connection, context.Account) <= MostPerAccount,
            ErrorCode.TooMany);
        return true;
    }
}
