using Google.Protobuf;
using Microsoft.Data.Sqlite;
using Tavrn.Node.Accounts;
using Tavrn.Node.Events;
using Tavrn.Node.Servers;
using Tavrn.Node.Servers.Access;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Gateway;

/// <summary>
/// Turns entries of the event log into messages for apps. The log only says what has changed, so each message contains
/// how it is now. People who may see different things get different messages.
/// </summary>
internal sealed class EventMessages
{
    private readonly Permissions _permissions;
    private readonly ServerEvents _serverEvents;

    public EventMessages(Permissions permissions, TimeProvider time)
    {
        _permissions = permissions;
        _serverEvents = new ServerEvents(permissions, time);
    }

    /// <summary>Creates the finished messages for some events.</summary>
    /// <param name="connection">Any connection.</param>
    /// <param name="events">The events in their order.</param>
    /// <param name="audience">Who is connected. Nobody else gets a message.</param>
    /// <returns>
    /// What is to be sent, in the order of the events. An event is missing if there is nothing left to tell, for
    /// example because the account no longer exists.
    /// </returns>
    public List<EventDelivery> Create(
        SqliteConnection connection,
        List<StoredEvent> events,
        IReadOnlySet<AccountId> audience)
    {
        var deliveries = new List<EventDelivery>(events.Count);
        foreach (StoredEvent stored in SkipRepeated(events))
        {
            if (stored.Server is not null)
            {
                AddServerEvent(connection, stored, audience, deliveries);
            }
            else if (audience.Contains(stored.Account!.Value)
                && DescribeAccountEvent(connection, stored) is Event change)
            {
                deliveries.Add(new EventDelivery(Finish(change, stored), [stored.Account.Value]));
            }
        }

        return deliveries;
    }

    public static Account Describe(AccountIdentity account)
    {
        return new Account
        {
            AccountId = (ulong)account.Id.Value,
            Username = account.Username,
            IsNodeAdmin = account.IsNodeAdmin,
            HidesOnlineStatus = account.HidesOnlineStatus,
            About = account.About,
            PictureId = (ulong)account.Picture,
        };
    }

    /// <summary>Leaves out each event that comes again later, because the later message says the same.</summary>
    private static List<StoredEvent> SkipRepeated(List<StoredEvent> events)
    {
        var later = new HashSet<StoredEvent>(events.Count);
        var kept = new List<StoredEvent>(events.Count);
        for (int i = events.Count - 1; i >= 0; i--)
        {
            // Everything except for the number.
            if (later.Add(events[i] with { Id = 0 }))
            {
                kept.Add(events[i]);
            }
        }

        kept.Reverse();
        return kept;
    }

    private static Event? DescribeAccountEvent(SqliteConnection connection, StoredEvent stored)
    {
        switch (stored.Kind)
        {
            case EventKind.AccountChanged:
                AccountIdentity? account = AccountStore.FindIdentity(connection, stored.Account!.Value);
                return account is null ? null : new Event { AccountChanged = Describe(account) };

            case EventKind.SessionsChanged:
                return new Event { SessionsChanged = new SessionsChanged() };

            case EventKind.NoticesChanged:
                return new Event { NoticesChanged = new NoticesChanged() };

            default:
                throw new InvalidOperationException($"No message exists for the event {stored.Kind}.");
        }
    }

    private static byte[] Finish(Event change, StoredEvent stored)
    {
        change.EventId = (ulong)stored.Id;
        return new NodeMessage { Event = change }.ToByteArray();
    }

    private void AddServerEvent(
        SqliteConnection connection,
        StoredEvent stored,
        IReadOnlySet<AccountId> audience,
        List<EventDelivery> deliveries)
    {
        ServerRow? server = ServerStore.Read(connection, stored.Server!.Value);
        if (server is null)
        {
            return;
        }

        if (ChatEvents.Describes(stored.Kind))
        {
            AddChatEvent(connection, stored, server, audience, deliveries);
            return;
        }

        var id = ByteString.CopyFrom(server.Id.ToByteArray());

        // Created once for everyone who sees the same. Nothing stands for those who see nothing.
        var recipients = new Dictionary<object, List<AccountId>?>();
        foreach (AccountId account in FindRecipients(connection, stored, audience))
        {
            MemberAccess? access = _permissions.Find(connection, server.Number, account);
            object variant = _serverEvents.ChooseVariant(connection, stored.Kind, server.Number, account, access);
            if (!recipients.TryGetValue(variant, out List<AccountId>? sameVariant))
            {
                if (_serverEvents.Describe(connection, stored, server, account, access) is Event change)
                {
                    change.ServerId = id;
                    sameVariant = [];
                    deliveries.Add(new EventDelivery(Finish(change, stored), sameVariant));
                }

                recipients.Add(variant, sameVariant);
            }

            sameVariant?.Add(account);
        }
    }

    private void AddChatEvent(
        SqliteConnection connection,
        StoredEvent stored,
        ServerRow server,
        IReadOnlySet<AccountId> audience,
        List<EventDelivery> deliveries)
    {
        // Nobody can open the Server while it is closed. When it opens again, apps load everything anew.
        if (audience.Count == 0
            || server.IsSuspended
            || server.IsDeleted
            || ChatEvents.Describe(connection, server.Number, stored) is not (Event change, var isVisible))
        {
            return;
        }

        var recipients = new List<AccountId>();
        foreach (AccountId account in FindRecipients(connection, stored, audience))
        {
            if (_permissions.Find(connection, server.Number, account) is MemberAccess access && isVisible(access))
            {
                recipients.Add(account);
            }
        }

        if (recipients.Count > 0)
        {
            change.ServerId = ByteString.CopyFrom(server.Id.ToByteArray());
            deliveries.Add(new EventDelivery(Finish(change, stored), recipients));
        }
    }

    private IEnumerable<AccountId> FindRecipients(
        SqliteConnection connection,
        StoredEvent stored,
        IReadOnlySet<AccountId> audience)
    {
        if (stored.Account is AccountId single)
        {
            return audience.Contains(single) ? [single] : [];
        }

        // An app that catches up is alone, and was already found through its membership.
        return audience.Count <= 1
            ? audience
            : _permissions.ListMembers(connection, stored.Server!.Value).Where(audience.Contains);
    }
}
