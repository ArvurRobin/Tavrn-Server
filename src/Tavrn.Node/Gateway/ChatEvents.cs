using Microsoft.Data.Sqlite;
using Tavrn.Node.Chat;
using Tavrn.Node.Events;
using Tavrn.Node.Reports;
using Tavrn.Node.Repositories;
using Tavrn.Node.Servers;
using Tavrn.Node.Servers.Access;
using Tavrn.Protocol.Messages;
using Thread = Tavrn.Protocol.Messages.Thread;

namespace Tavrn.Node.Gateway;

/// <summary>
/// Describes events about messages and what is in them. Everyone who may see such an event gets exactly the same, so it
/// is only described once, however many people are connected.
/// </summary>
internal static class ChatEvents
{
    /// <summary>Tells whether this class describes the event.</summary>
    public static bool Describes(EventKind kind)
    {
        return kind is (>= EventKind.MessageChanged and <= EventKind.ReportsChanged)
            or EventKind.ItemChanged
            or EventKind.ScheduledMessagesChanged;
    }

    /// <summary>Describes an event.</summary>
    /// <param name="connection">Any connection.</param>
    /// <param name="server">Where it happened.</param>
    /// <param name="stored">The event.</param>
    /// <returns>
    /// The event and the check who may see it, or nothing if there is nothing left to tell, for example because the
    /// channel was deleted.
    /// </returns>
    public static (Event Change, Predicate<MemberAccess> IsVisible)? Describe(
        SqliteConnection connection,
        ServerNumber server,
        StoredEvent stored)
    {
        long item = stored.Item ?? 0;
        switch (stored.Kind)
        {
            case EventKind.MessageChanged:
                return DescribeMessage(connection, server, item);

            case EventKind.ThreadChanged:
                return DescribeThread(connection, server, item);

            case EventKind.OwnMarksChanged:
                OwnMarks marks = ReactionStore.ReadOwn(connection, server, item, stored.Account!.Value);
                return (new Event { OwnMarksChanged = marks }, _ => true);

            case EventKind.MessagesOfAccountChanged:
                var changed = new MessagesOfAccountChanged { AccountId = (ulong)item };
                return (new Event { MessagesOfAccountChanged = changed }, _ => true);

            case EventKind.ReportsChanged:
                return (new Event { ReportsChanged = new ReportsChanged() }, ReportActions.CanDecideSomewhere);

            case EventKind.ItemChanged:
                return (DescribeItem(connection, server, item), _ => true);

            case EventKind.ScheduledMessagesChanged:
                return (new Event { ScheduledMessagesChanged = new ScheduledMessagesChanged() }, _ => true);

            default:
                throw new InvalidOperationException($"No message exists for the event {stored.Kind}.");
        }
    }

    private static (Event Change, Predicate<MemberAccess> IsVisible)? DescribeMessage(
        SqliteConnection connection,
        ServerNumber server,
        long id)
    {
        Message? message = MessageReader.Find(connection, server, id);
        if (message is null)
        {
            return null;
        }

        long channel = (long)message.ChannelId;
        return (new Event { MessageChanged = message }, access => access.CanRead(channel));
    }

    private static Event DescribeItem(SqliteConnection connection, ServerNumber server, long id)
    {
        RepositoryItem? item = ItemStore.Find(connection, server, id);
        return item is null
            ? new Event { ItemRemoved = new ItemRemoved { ItemId = (ulong)id } }
            : new Event { ItemChanged = item };
    }

    private static (Event Change, Predicate<MemberAccess> IsVisible)? DescribeThread(
        SqliteConnection connection,
        ServerNumber server,
        long id)
    {
        Thread? thread = ThreadStore.Describe(connection, server, id);
        if (thread is null)
        {
            // Nobody knows any more in which channel it was. Its random number alone says nothing to the others.
            return (new Event { ThreadRemoved = new ThreadRemoved { ThreadId = (ulong)id } }, _ => true);
        }

        long channel = (long)thread.ChannelId;
        return (new Event { ThreadChanged = thread }, access => access.CanRead(channel));
    }
}
