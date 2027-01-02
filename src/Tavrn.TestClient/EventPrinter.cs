using Tavrn.Client;
using Tavrn.Protocol.Messages;

namespace Tavrn.TestClient;

/// <summary>Shows in the console what happens on the Node.</summary>
internal sealed class EventPrinter : INodeListener
{
    private readonly JoinedServers _servers;

    /// <param name="servers">Is kept up to date.</param>
    public EventPrinter(JoinedServers servers)
    {
        _servers = servers;
    }

    public Task OnConnectedAsync(NodeHello hello)
    {
        string continuation = hello.IsResumed ? "Missed events follow." : "Starting from the current state.";
        Console.WriteLine($"Connected to \"{hello.NodeName}\" as {Describe(hello.Account)}. {continuation}");
        _servers.Set(hello.Servers);
        return Task.CompletedTask;
    }

    public Task OnEventAsync(Event change)
    {
        string text = change.ContentCase switch
        {
            Event.ContentOneofCase.AccountChanged => $"The account is now {Describe(change.AccountChanged)}.",
            Event.ContentOneofCase.SessionsChanged => "A device was logged in or out.",
            Event.ContentOneofCase.NoticesChanged => "There is a new notice, or one is gone.",
            >= Event.ContentOneofCase.MessageChanged when !change.ServerId.IsEmpty => DescribeChat(change),
            _ when !change.ServerId.IsEmpty => DescribeOnServer(change),
            _ => "Something this version does not know.",
        };
        Console.WriteLine($"Event {change.EventId}: {text}");
        return Task.CompletedTask;
    }

    public Task OnSignalAsync(NodeSignal signal)
    {
        string? text = signal.ContentCase switch
        {
            NodeSignal.ContentOneofCase.Typing => $"{signal.Typing.AccountId} is typing.",
            NodeSignal.ContentOneofCase.PresenceChanged => Describe(signal.PresenceChanged),
            NodeSignal.ContentOneofCase.ReadMarkerMoved =>
                $"Read up to #{signal.ReadMarkerMoved.Marker.MessageId} on another device.",
            _ => null,
        };
        if (text is not null)
        {
            Console.WriteLine(text);
        }

        return Task.CompletedTask;
    }

    public Task OnDisconnectedAsync()
    {
        Console.WriteLine("The connection is lost. Connecting again.");
        return Task.CompletedTask;
    }

    private string DescribeOnServer(Event change)
    {
        if (change.ServerChanged is JoinedServer server)
        {
            _servers.Add(server.Server);
        }

        string name = _servers.FindName(change.ServerId);
        return change.ContentCase switch
        {
            Event.ContentOneofCase.ServerChanged => $"The Server {name} is new or has changed.",
            Event.ContentOneofCase.ServerRemoved =>
                $"You are no longer on {_servers.Remove(change.ServerId)}. {change.ServerRemoved.BanReason}".TrimEnd(),
            Event.ContentOneofCase.AccessChanged =>
                $"Your channels on {name}: {string.Join(", ", change.AccessChanged.Channels.Select(one => one.Name))}.",
            Event.ContentOneofCase.RolesChanged => $"The roles or groups on {name} have changed.",
            Event.ContentOneofCase.MemberChanged =>
                $"{change.MemberChanged.Username} is now on {name}, or has another role or group.",
            Event.ContentOneofCase.MemberRemoved => $"{change.MemberRemoved.AccountId} is no longer on {name}.",
            Event.ContentOneofCase.ApplicationsChanged => $"The applications for {name} have changed.",
            Event.ContentOneofCase.ApplicationRefused => "Your application for a Server was refused.",
            _ => "Something this version does not know.",
        };
    }

    private string DescribeChat(Event change)
    {
        string name = _servers.FindName(change.ServerId);
        return change.ContentCase switch
        {
            Event.ContentOneofCase.MessageChanged => $"{name}: {ChatAnswers.Describe(change.MessageChanged)}",
            Event.ContentOneofCase.OwnMarksChanged =>
                Describe(change.OwnMarksChanged),
            Event.ContentOneofCase.MessagesOfAccountChanged =>
                $"The messages of {change.MessagesOfAccountChanged.AccountId} on {name} are gone or back.",
            Event.ContentOneofCase.ThreadChanged => $"{name}: {ChatAnswers.Describe(change.ThreadChanged)}",
            Event.ContentOneofCase.ThreadRemoved => $"Post {change.ThreadRemoved.ThreadId} on {name} is gone.",
            Event.ContentOneofCase.ReportsChanged => $"The reports on {name} have changed.",
            Event.ContentOneofCase.ItemChanged => $"{name}: {ChatAnswers.Describe(change.ItemChanged)}",
            Event.ContentOneofCase.ItemRemoved => $"{name}: item {change.ItemRemoved.ItemId} is gone.",
            Event.ContentOneofCase.ScheduledMessagesChanged => $"Your scheduled messages on {name} have changed.",
            _ => "Something this version does not know.",
        };
    }

    private static string Describe(OwnMarks marks)
    {
        string votes = marks.Votes.Count == 0 ? "" : $" Your votes: {string.Join(", ", marks.Votes)}";
        string saved = marks.IsSaved ? " (saved)" : "";
        return $"Your reactions to #{marks.MessageId}: {string.Concat(marks.Reactions)}{votes}{saved}";
    }

    private static string Describe(PresenceChanged presence)
    {
        return $"Online: {string.Join(", ", presence.OnlineIds)} Offline: {string.Join(", ", presence.OfflineIds)}";
    }

    private static string Describe(Account account)
    {
        return account.IsNodeAdmin ? $"{account.Username} (Node Admin)" : account.Username;
    }
}
