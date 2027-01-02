using Tavrn.Hosting.Storage;
using Tavrn.Node.Accounts;
using Tavrn.Node.Servers;
using Tavrn.Node.Servers.Access;
using Tavrn.Protocol;
using Tavrn.Protocol.Formatting;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Chat;

/// <summary>
/// Finds the mentions in the text of a message, and remembers them so that unread ones can be counted. How they are
/// written is described in message.proto.
/// </summary>
internal static class Mentions
{
    // Mentioning many people one by one would be a way around the permission to mention everyone.
    private const int MostPerMessage = 20;

    private const string AddSql = """
        INSERT INTO mentions (message_id, target_kind, target_id, server_number, channel_id, thread_id)
        VALUES ($message, $kind, $target, $server, $channel, $thread)
        """;

    private const string RemoveSql = "DELETE FROM mentions WHERE message_id = $message AND server_number = $server";

    /// <summary>Finds who is mentioned. What does not exist on the Server is a normal part of the text.</summary>
    /// <exception cref="RefusedException">The member may not mention them, or there are too many.</exception>
    public static IReadOnlyCollection<Mention> Find(ServerContext context, long channel, string text)
    {
        List<TextPart.Mention> written = [.. FormattedText.FindMentions(text)];
        if (written.Count == 0)
        {
            return [];
        }

        ServerLayout layout = context.Permissions.GetLayout(context.Connection, context.Server);
        var found = new HashSet<Mention>();
        foreach (TextPart.Mention part in written)
        {
            Mention mention = Read(part);
            if (Exists(context, layout, mention) && found.Add(mention))
            {
                context.RequireInChannel(
                    channel,
                    Permission.Mentions,
                    mention.Kind == MentionKind.Account
                        ? PermissionLevels.MentionsPeople
                        : PermissionLevels.MentionsEveryone);
                ServerContext.Require(found.Count <= MostPerMessage, ErrorCode.TooMany);
            }
        }

        return found;
    }

    /// <summary>Remembers who is mentioned in a message, instead of those before.</summary>
    public static void Set(
        ServerContext context,
        long message,
        Place place,
        IReadOnlyCollection<Mention> mentions,
        bool isNew)
    {
        if (!isNew)
        {
            context.Connection.Run(RemoveSql, ("$message", message), ("$server", context.Server.Value));
        }

        foreach (Mention mention in mentions)
        {
            context.Connection.Run(
                AddSql,
                ("$message", message),
                ("$kind", (long)mention.Kind),
                ("$target", mention.Target),
                ("$server", context.Server.Value),
                ("$channel", place.Channel),
                ("$thread", place.Thread));
            if (place.Thread != 0 && mention.Kind == MentionKind.Account)
            {
                // Someone who has never opened the thread would otherwise not learn about it.
                var account = new AccountId(mention.Target);
                ReadMarkerStore.Begin(context.Connection, context.Server, account, place, message);
            }
        }
    }

    private static Mention Read(TextPart.Mention part)
    {
        MentionKind kind = part.Target switch
        {
            MentionTarget.Role => MentionKind.Role,
            MentionTarget.Group => MentionKind.Group,
            MentionTarget.Everyone => MentionKind.Everyone,
            _ => MentionKind.Account,
        };
        return new Mention(kind, (long)part.Id);
    }

    private static bool Exists(ServerContext context, ServerLayout layout, Mention mention)
    {
        return mention.Kind switch
        {
            MentionKind.Account =>
                MemberStore.IsMember(context.Connection, context.Server, new AccountId(mention.Target)),
            MentionKind.Role => layout.FindRole(mention.Target) is not null,
            MentionKind.Group => layout.FindGroup(mention.Target) is not null,
            _ => true,
        };
    }
}
