using Google.Protobuf;
using Tavrn.Client;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;

namespace Tavrn.TestClient;

/// <summary>Carries out what is about the user alone: the profile, notifications and personal lists.</summary>
internal sealed class PersonalCommands
{
    public const string Help = """
        about [text]                 Changes what others read in your profile.
        profile <user>               Shows the profile of a member.
        mute <channel>, unmute <channel>
        notify <channel> everything|mentions|nothing|normal
                                     The word "server" stands for the whole Server in these three.
        mentions                     Shows where you were mentioned, on all Servers.
        save-message <number>, forget-message <number>, saved
        later <minutes> <text>       Sends a message later.
        scheduled, cancel-scheduled <number>
        """;

    private readonly NodeClient _client;
    private readonly JoinedServers _servers;
    private readonly ChatCommands _chat;
    private readonly ServerCommands _names;

    /// <param name="client">The connection to the Node.</param>
    /// <param name="servers">Knows the chosen Server.</param>
    /// <param name="chat">Knows the chosen channel.</param>
    /// <param name="names">Finds the channels and members that belong to a name.</param>
    public PersonalCommands(NodeClient client, JoinedServers servers, ChatCommands chat, ServerCommands names)
    {
        _client = client;
        _servers = servers;
        _chat = chat;
        _names = names;
    }

    /// <returns>False if there is no such command.</returns>
    /// <exception cref="UnknownNameException">The user has named something that does not exist.</exception>
    public async Task<bool> TryRunAsync(string[] words, CancellationToken stop)
    {
        Request? request = CreateListRequest(words) ?? await CreateRequestAsync(words, stop);
        if (request is null)
        {
            return false;
        }

        // The mentions and the saved messages of all Servers come together.
        bool isEverywhere = request.ListMentions is not null || request.ListSavedMessages is not null;
        request.ServerId = isEverywhere ? ByteString.Empty : _servers.Chosen ?? ByteString.Empty;
        ChatAnswers.Show(await _client.ChangeAsync(request, stop));
        return true;
    }

    private Request? CreateListRequest(string[] words)
    {
        return words switch
        {
            ["about", .. string[] text] =>
                new Request { ChangeAbout = new ChangeAboutRequest { About = string.Join(' ', text) } },
            ["mentions"] => new Request { ListMentions = new ListMentionsRequest() },
            ["saved"] => new Request { ListSavedMessages = new ListSavedMessagesRequest() },
            ["save-message" or "forget-message", string number] => new Request
            {
                SaveMessage = new SaveMessageRequest
                {
                    MessageId = ChatCommands.ParseNumber(number),
                    IsSaved = words[0] == "save-message",
                },
            },
            ["later", string minutes, .. string[] text] => Schedule(minutes, string.Join(' ', text)),
            ["scheduled"] => new Request { ListScheduledMessages = new ListScheduledMessagesRequest() },
            ["cancel-scheduled", string number] => new Request
            {
                CancelScheduledMessage = new CancelScheduledMessageRequest
                {
                    ScheduledId = ChatCommands.ParseNumber(number),
                },
            },
            _ => null,
        };
    }

    private async Task<Request?> CreateRequestAsync(string[] words, CancellationToken stop)
    {
        switch (words)
        {
            case ["profile", string user]:
                var load = new LoadProfileRequest { AccountId = await _names.FindMemberAsync(user, stop) };
                return new Request { LoadProfile = load };

            case ["mute" or "unmute", string channel]:
                ulong until = words[0] == "mute" ? (ulong)NotificationRules.Forever : 0;
                return await NotifyAsync(channel, NotificationLevel.Unspecified, until, stop);

            case ["notify", string channel, string level]:
                NotificationLevel parsed = level == "normal"
                    ? NotificationLevel.Unspecified
                    : Enum.TryParse(level, ignoreCase: true, out NotificationLevel known)
                        ? known
                        : throw new UnknownNameException($"There is no level \"{level}\".");
                return await NotifyAsync(channel, parsed, until: 0, stop);

            default:
                return null;
        }
    }

    private Request Schedule(string minutes, string text)
    {
        DateTimeOffset time = TimeProvider.System.GetUtcNow().AddMinutes(ChatCommands.ParseNumber(minutes));
        var schedule = new ScheduleMessageRequest
        {
            Message = _chat.Send(text).SendMessage,
            SendAtMs = (ulong)time.ToUnixTimeMilliseconds(),
        };
        return new Request { ScheduleMessage = schedule };
    }

    private async Task<Request> NotifyAsync(
        string channel,
        NotificationLevel level,
        ulong until,
        CancellationToken stop)
    {
        var setting = new NotificationSetting
        {
            ChannelId = channel == "server" ? 0 : await _names.FindChannelAsync(channel, stop),
            Level = level,
            MutedUntilMs = until,
        };
        return new Request { SetNotifications = new SetNotificationsRequest { Setting = setting } };
    }
}
