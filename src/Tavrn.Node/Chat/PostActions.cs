using Google.Protobuf.Collections;
using Tavrn.Node.Events;
using Tavrn.Node.Reports;
using Tavrn.Node.Servers;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;
using Thread = Tavrn.Protocol.Messages.Thread;

namespace Tavrn.Node.Chat;

/// <summary>
/// What members do with the posts of forums. Each post is a thread, so answers, new titles and deleting work through
/// <see cref="MessageActions"/> and <see cref="ThreadActions"/>.
/// </summary>
internal static class PostActions
{
    private const int MostTagsPerPost = 5;

    // Smaller than a page of messages, because each post also brings its first message.
    private const int PostsPerPage = 25;

    /// <summary>Saves a new post together with its first message.</summary>
    public static Reply Create(ServerContext context, CreatePostRequest request)
    {
        long forum = (long)request.ChannelId;
        RequireForum(context, forum);
        context.RequireInChannel(forum, Permission.ThreadsAndPolls, PermissionLevels.ThreadsAndPollsCreate);
        var wholeForum = new Place(forum, Thread: 0);
        SlowModeRule.Require(context, wholeForum);
        string title = ThreadActions.CheckName(request.Title);
        List<ulong> tags = CheckTags(context, forum, request.TagIds);
        long? source = CheckSource(context, forum, request.SourceMessageId);

        // The post comes first, because no message can be in a thread that does not exist. If the message is refused,
        // nothing of this is saved.
        var post = new ThreadRow(RandomId.Create(), forum, Message: 0, title, context.Account, source);
        ThreadStore.Add(context.Connection, context.Server, post);
        PostStore.SetTags(context.Connection, context.Server, post.Id, tags);
        context.Announce(EventKind.ThreadChanged, post.Id);
        long message = MessageActions.Add(
            context,
            new Place(forum, post.Id),
            ReadFirstMessage(request),
            canBeEmpty: source is not null);
        PostStore.SetFirstMessage(context.Connection, context.Server, post.Id, message);

        // Like in other channels, whoever writes has seen what was there before.
        ReadMarkerStore.Set(
            context.Connection,
            context.Server,
            context.Account,
            wholeForum,
            message);
        SlowModeRule.Note(context, wholeForum);
        if (source is long marked)
        {
            context.Announce(EventKind.MessageChanged, marked);
        }

        return new Reply { CreatedId = (ulong)post.Id };
    }

    public static Reply SetTags(ServerContext context, SetPostTagsRequest request)
    {
        ThreadRow post = ThreadActions.FindReadable(context, request.ThreadId);
        ThreadActions.RequireChange(context, post);
        List<ulong> tags = CheckTags(context, post.Channel, request.TagIds);
        PostStore.SetTags(context.Connection, context.Server, post.Id, tags);
        if (post.Creator != context.Account)
        {
            context.Log(LoggedAction.PostTagsChanged, post.Creator, post.Name);
        }

        context.Announce(EventKind.ThreadChanged, post.Id);
        return new Reply();
    }

    /// <summary>Keeps a post at the top of the forum, or lets it go.</summary>
    public static Reply Pin(ServerContext context, PinPostRequest request)
    {
        ThreadRow post = ThreadActions.FindReadable(context, request.ThreadId);
        context.RequireInChannel(
            post.Channel,
            Permission.ModerateMessages,
            PermissionLevels.ModerateMessagesPin);
        if (post.IsPinned == request.IsPinned)
        {
            return new Reply();
        }

        if (request.IsPinned)
        {
            MessageActions.RequireRoomForPin(
                context,
                PostStore.CountPins(context.Connection, context.Server, post.Channel));
        }

        PostStore.SetPin(context.Connection, context.Server, post.Id, request.IsPinned);
        context.Announce(EventKind.ThreadChanged, post.Id);
        return new Reply();
    }

    /// <summary>
    /// Closes a post, or opens it again. What a moderator has closed, its author cannot open.
    /// </summary>
    public static Reply Close(ServerContext context, ClosePostRequest request)
    {
        ThreadRow post = ThreadActions.FindReadable(context, request.ThreadId);
        bool isOwn = post.Creator == context.Account;
        ThreadActions.RequireChange(context, post);
        if (post.ClosedBy == ClosedBy.Moderator)
        {
            context.RequireInChannel(
                post.Channel,
                Permission.ModerateMessages,
                PermissionLevels.ModerateMessagesDelete);
        }

        // A moderator who closes an own post again must not hand it back to its author.
        bool isByAuthor = isOwn && post.ClosedBy != ClosedBy.Moderator;
        ClosedBy whoCloses = isByAuthor ? ClosedBy.Author : ClosedBy.Moderator;
        ClosedBy closedBy = request.IsClosed ? whoCloses : ClosedBy.Nobody;
        if (closedBy == post.ClosedBy)
        {
            return new Reply();
        }

        PostStore.SetClosedBy(context.Connection, context.Server, post.Id, closedBy);
        if (!isOwn)
        {
            context.Log(
                request.IsClosed ? LoggedAction.PostClosed : LoggedAction.PostOpenedAgain,
                post.Creator,
                post.Name);
        }

        context.Announce(EventKind.ThreadChanged, post.Id);
        return new Reply();
    }

    /// <summary>Ends the request with an error if a post takes no more answers.</summary>
    public static void RequireOpen(ServerContext context, long thread)
    {
        ThreadRow? post = ThreadStore.Find(context.Connection, context.Server, thread);
        ServerContext.Require(post?.ClosedBy == ClosedBy.Nobody, ErrorCode.PostClosed);
    }

    /// <summary>Returns a single post, for example the one that the mark of a message names.</summary>
    public static Reply Load(ServerContext context, LoadPostRequest request)
    {
        ThreadRow row = ThreadActions.FindReadable(context, request.ThreadId);
        Thread thread = ThreadStore.Describe(context.Connection, context.Server, row.Id)!;
        return new Reply { Post = Describe(context, [thread])[0] };
    }

    public static Reply List(ServerContext context, ListPostsRequest request)
    {
        long forum = (long)request.ChannelId;
        RequireForum(context, forum);
        var query = new PostQuery(
            forum,
            CheckTags(context, forum, request.TagIds),
            IsNewestFirst: request.Order == PostOrder.Newest,
            MessageActions.ReadLimit(request.BeforeMessageId),
            BeforeIsPinned: request.BeforeIsPinned || request.BeforeMessageId == 0);

        // One more than shown, which tells whether there are more.
        List<Thread> threads = ThreadStore.ListPosts(context.Connection, context.Server, query, PostsPerPage + 1);
        var list = new PostList { HasMore = threads.Count > PostsPerPage };
        list.Posts.AddRange(Describe(context, [.. threads.Take(PostsPerPage)]));
        return new Reply { PostList = list };
    }

    /// <summary>
    /// Checks whether the member may delete a post: as its author until someone has answered, or as a moderator.
    /// </summary>
    /// <returns>The reason, which is empty for an own post.</returns>
    public static string CheckDeletion(ServerContext context, ThreadRow post, string entered)
    {
        if (post.Creator == context.Account && !PostStore.HasAnswers(context.Connection, context.Server, post))
        {
            return "";
        }

        string reason = ThreadActions.CheckModeration(context, post, entered);
        if (post.Creator != context.Account)
        {
            // Like for a single message, because the post is one.
            string forum = MessageActions.FindChannelName(context, post.Channel);
            Notices.Add(
                context.Connection,
                post.Creator,
                new NewNotice(NoticeKind.MessageDeleted, context.Server, forum, reason),
                context.Now);
        }

        return reason;
    }

    /// <summary>
    /// Adds the messages that belong to posts. Not everyone who can read a forum can also read the channel of a message
    /// from which a post was created, so that one is only for those who can.
    /// </summary>
    private static List<Post> Describe(ServerContext context, List<Thread> threads)
    {
        IEnumerable<ulong> sources = threads
            .Where(thread => thread.SourceMessageId != 0 && context.Access.CanRead((long)thread.SourceChannelId))
            .Select(thread => thread.SourceMessageId);
        Dictionary<ulong, Message> messages = MessageReader.ReadAll(
            context.Connection,
            context.Server,
            context.Account,
            threads.Select(thread => thread.MessageId).Concat(sources));
        return
        [
            .. threads.Select(thread => new Post
            {
                Thread = thread,
                FirstMessage = messages.GetValueOrDefault(thread.MessageId),
                SourceMessage = messages.GetValueOrDefault(thread.SourceMessageId),
            }),
        ];
    }

    /// <summary>Checks the message from which a post is created.</summary>
    /// <returns>Its number, or nothing if the post is created without one.</returns>
    private static long? CheckSource(ServerContext context, long forum, ulong entered)
    {
        if (entered == 0)
        {
            return null;
        }

        // Only for other channels. In a forum, people answer instead.
        MessageRow source = MessageActions.FindReadable(context, entered);
        ServerContext.Require(source.Place.Thread == 0, ErrorCode.InvalidRequest);
        ServerContext.Require(
            !PostStore.HasOneFrom(context.Connection, context.Server, forum, source.Id),
            ErrorCode.TooMany);
        return source.Id;
    }

    private static void RequireForum(ServerContext context, long channel)
    {
        context.RequireReadable(channel);
        ServerContext.Require(context.Access.IsForum(channel), ErrorCode.InvalidRequest);
    }

    private static List<ulong> CheckTags(ServerContext context, long forum, RepeatedField<ulong> entered)
    {
        if (entered.Count == 0)
        {
            return [];
        }

        ServerContext.Require(entered.Count <= MostTagsPerPost, ErrorCode.TooMany);
        List<ulong> tags = [.. entered.Distinct()];
        List<ForumTag> known = ForumTagStore.List(context.Connection, context.Server, forum);
        ServerContext.Require(tags.TrueForAll(tag => known.Exists(one => one.TagId == tag)), ErrorCode.NotFound);
        return tags;
    }

    private static SendMessageRequest ReadFirstMessage(CreatePostRequest request)
    {
        return new SendMessageRequest
        {
            Text = request.Text,
            Poll = request.Poll,
            UploadIds = { request.UploadIds },
            ItemId = request.ItemId,
        };
    }
}
