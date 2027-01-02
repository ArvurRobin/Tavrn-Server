using System.Globalization;
using Tavrn.Node.Servers;
using Tavrn.Node.Servers.Access;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Chat;

/// <summary>Searches the messages of one Server, in the channels that the member can read.</summary>
internal static class SearchActions
{
    private const int ResultsPerPage = 25;

    public static Reply Search(ServerContext context, SearchMessagesRequest request)
    {
        long channel = (long)request.ChannelId;
        if (channel != 0)
        {
            context.RequireReadable(channel);
        }

        bool hasFilter = request.AuthorId != 0
            || request.SentFromMs != 0
            || request.SentBeforeMs != 0
            || request.HasFile;
        string? words = null;
        if (!hasFilter || !string.IsNullOrWhiteSpace(request.Words))
        {
            words = SearchWords.CreateQuery(request.Words, context.Server, channel, request.HasFile);
            ServerContext.Require(words is not null, ErrorCode.InvalidText);
        }

        var query = new SearchQuery(
            words,
            channel == 0 ? ListReadable(context.Access) : $"[{channel}]",
            (long)request.AuthorId,
            request.SentFromMs == 0 ? 0 : FindFirstSince(context, request.SentFromMs),
            Math.Min(
                MessageActions.ReadLimit(request.BeforeMessageId),
                request.SentBeforeMs == 0 ? long.MaxValue : FindFirstSince(context, request.SentBeforeMs)),
            request.HasFile);
        MessagePage page = MessageReader.Search(
            context.Connection,
            context.Server,
            context.Account,
            query,
            ResultsPerPage);
        return new Reply { MessagePage = page };
    }

    /// <summary>
    /// Returns the channels that someone can read as a JSON list of numbers, because SQLite takes no lists as values.
    /// </summary>
    public static string ListReadable(MemberAccess access)
    {
        IEnumerable<string> channels = access.Profile.Channels.ToArray()
            .Where(access.CanRead)
            .Select(channel => channel.ToString(CultureInfo.InvariantCulture));
        return $"[{string.Join(',', channels)}]";
    }

    private static long FindFirstSince(ServerContext context, ulong time)
    {
        return MessageStore.FindFirstSince(context.Connection, (long)Math.Min(time, long.MaxValue));
    }
}
