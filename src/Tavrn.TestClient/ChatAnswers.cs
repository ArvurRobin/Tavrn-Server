using Tavrn.Protocol.Messages;
using Thread = Tavrn.Protocol.Messages.Thread;

namespace Tavrn.TestClient;

/// <summary>Writes messages, and everything that belongs to them, in a way that people can read.</summary>
internal static class ChatAnswers
{
    public static void Show(Reply reply)
    {
        switch (reply.ContentCase)
        {
            case Reply.ContentOneofCase.CreatedId:
                Console.WriteLine($"Done, number {reply.CreatedId}.");
                break;

            case Reply.ContentOneofCase.MessagePage:
                Answers.ShowAll(reply.MessagePage.Messages, Describe);
                foreach (Thread thread in reply.MessagePage.Threads)
                {
                    Console.WriteLine($"In {Describe(thread)}");
                }

                break;

            case Reply.ContentOneofCase.AccountList:
                Answers.ShowAll(reply.AccountList.AccountIds, one => $"Account {one}");
                break;

            case Reply.ContentOneofCase.PostList:
                Answers.ShowAll(reply.PostList.Posts, Describe);
                break;

            case Reply.ContentOneofCase.Post:
                Console.WriteLine(Describe(reply.Post));
                break;

            case Reply.ContentOneofCase.UnreadList:
                Answers.ShowAll(
                    reply.UnreadList.Places,
                    one => $"Channel {one.ChannelId}, thread {one.ThreadId}: up to #{one.NewestMessageId}, "
                        + $"{one.Mentions} mentions");
                break;

            case Reply.ContentOneofCase.ReportList:
                Answers.ShowAll(
                    reply.ReportList.Reports,
                    one => $"Report {one.ReportId} ({one.Reason}) about {Describe(one.Message)}");
                break;

            case Reply.ContentOneofCase.NoticeList:
                Answers.ShowAll(
                    reply.NoticeList.Notices,
                    one => $"Notice {one.NoticeId}: {one.Kind} in {one.Place}: {one.Text}");
                break;

            case Reply.ContentOneofCase.ItemList:
                Answers.ShowAll(reply.ItemList.Items, Describe);
                break;

            case Reply.ContentOneofCase.Profile:
                string picture = reply.Profile.PictureId == 0 ? "" : $" (picture {reply.Profile.PictureId})";
                Console.WriteLine($"{reply.Profile.Username}{picture}: {reply.Profile.About}");
                break;

            case Reply.ContentOneofCase.FoundMessageList:
                Answers.ShowAll(reply.FoundMessageList.Messages, one => Describe(one.Message));
                break;

            case Reply.ContentOneofCase.ScheduledMessageList:
                Answers.ShowAll(reply.ScheduledMessageList.Messages, Describe);
                break;

            default:
                Answers.Show(reply);
                break;
        }
    }

    public static string Describe(Message message)
    {
        if (message.IsDeleted)
        {
            return $"#{message.MessageId} (deleted)";
        }

        var time = DateTimeOffset.FromUnixTimeMilliseconds((long)message.SentAtMs);
        string author = message.AuthorName == "" ? "Deleted user" : message.AuthorName;
        string reply = message.ReplyToId == 0 ? "" : $" (reply to #{message.ReplyToId})";
        string forwarded = message.Forwarded is null ? "" : " (forwarded)";
        string edited = message.EditedAtMs == 0 ? "" : " (edited)";
        string pinned = message.IsPinned ? " (pinned)" : "";
        string posts = string.Concat(message.CreatedPosts.Select(one => $" (post {one.ThreadId})"));
        string reactions = string.Concat(message.Reactions.Select(one => $" {one.Emoji}{one.Count}"));
        string poll = message.Poll is null
            ? ""
            : (message.Poll.ShowsVoters ? " (everyone sees who votes for what)" : "")
                + string.Concat(message.Poll.Options.Select((one, i) => $"\n    {i}: {one.Text} ({one.Votes})"));
        string files = string.Concat(
            message.Attachments.Select(one => $"\n    file {one.FileId}: {one.Name} ({one.Size} bytes)"));
        string item = message.Item is null
            ? ""
            : message.Item.Item is null ? " [deleted sticker]" : $" [{Describe(message.Item.Item)}]";
        return $"#{message.MessageId} {time.LocalDateTime:g} {author}{reply}{forwarded}: {message.Text}"
            + $"{edited}{pinned}{item}{posts}{reactions}{poll}{files}";
    }

    public static string Describe(RepositoryItem item)
    {
        string origin = item.IsForeign ? ", from another Server" : "";
        string hidden = item.IsHidden ? ", hidden" : "";
        return $"{item.Kind} {item.ItemId} \"{item.Name}\"{origin}{hidden}";
    }

    private static string DescribeTags(Thread post)
    {
        return post.TagIds.Count == 0 ? "" : $" (tags {string.Join(", ", post.TagIds)})";
    }

    public static string Describe(Thread thread)
    {
        string pinned = thread.IsPinned ? " (pinned)" : "";
        string closed = thread.ClosedBy == ClosedBy.Nobody ? "" : " (closed)";
        return $"Post {thread.ThreadId} \"{thread.Name}\"{DescribeTags(thread)}{pinned}{closed}"
            + $", {thread.ReplyCount} replies";
    }

    private static string Describe(ScheduledMessage message)
    {
        var time = DateTimeOffset.FromUnixTimeMilliseconds((long)message.SendAtMs);
        string error = message.Error == ErrorCode.Unspecified ? "" : $" (not sent: {message.Error})";
        return $"{message.ScheduledId} at {time.LocalDateTime:g}: {message.Message.Text}{error}";
    }

    private static string Describe(Post post)
    {
        string source = post.SourceMessage is null ? "" : $"\n  created from {Describe(post.SourceMessage)}";
        return $"{Describe(post.Thread)}{source}\n  {Describe(post.FirstMessage)}";
    }
}
