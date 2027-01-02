namespace Tavrn.Node.Exports;

/// <summary>
/// Everything that belongs to a Server and that its Admins may take along. Who adds a table of a Server adds it here as
/// well, unless it is about the people: what they do elsewhere, their logins and the list of members stay on the Node.
/// Names only appear beside what someone has written.
/// </summary>
/// <remarks>Large numbers are written as text, because many programs would round them.</remarks>
internal static class ServerSections
{
    private const string ServerSql = """
        SELECT 0, 0, name AS address, display_name AS name, description, rules,
            join_mode AS joinMode, is_listed AS isListed,
            created_at AS createdAt, (SELECT CAST(icon_id AS TEXT) FROM server_icons
                WHERE server_icons.server_number = servers.server_number) AS iconId
        FROM servers WHERE server_number = $server
        """;

    private const string SettingsSql = """
        SELECT 0, 0, setting, value FROM server_settings WHERE server_number = $server
        """;

    private const string RolesSql = """
        SELECT 0, 0, CAST(role_id AS TEXT) AS roleId,
            -- The built-in roles have no name of their own, see RoleKind in role.proto.
            CASE kind WHEN 2 THEN 'Admin' WHEN 3 THEN 'User' ELSE name END AS name, rank, color
        FROM roles WHERE server_number = $server ORDER BY rank
        """;

    private const string GroupsSql = """
        SELECT 0, 0, CAST(group_id AS TEXT) AS groupId, name FROM groups WHERE server_number = $server
        """;

    private const string RolePermissionsSql = """
        SELECT 0, 0, CAST(role_id AS TEXT) AS roleId, permission, level FROM role_levels WHERE server_number = $server
        """;

    private const string GroupPermissionsSql = """
        SELECT 0, 0, CAST(group_id AS TEXT) AS groupId, permission, level FROM group_levels
        WHERE server_number = $server
        """;

    private const string CategoriesSql = """
        SELECT 0, 0, CAST(category_id AS TEXT) AS categoryId, name, position
        FROM categories WHERE server_number = $server ORDER BY position
        """;

    private const string ChannelsSql = """
        SELECT 0, 0, CAST(channel_id AS TEXT) AS channelId,
            CASE kind WHEN 2 THEN 'Voice' WHEN 3 THEN 'Forum' ELSE 'Text' END AS kind,
            name, topic, CAST(category_id AS TEXT) AS categoryId, position,
            (SELECT CAST(thumbnail_id AS TEXT) FROM channel_thumbnails
                WHERE channel_thumbnails.server_number = channels.server_number
                    AND channel_thumbnails.channel_id = channels.channel_id) AS thumbnailId,
            slow_mode_seconds AS slowModeSeconds
        FROM channels WHERE server_number = $server ORDER BY position
        """;

    private const string ForumTagsSql = """
        SELECT 0, 0, CAST(tag_id AS TEXT) AS tagId, CAST(channel_id AS TEXT) AS channelId, name, position
        FROM forum_tags WHERE server_number = $server ORDER BY channel_id, position
        """;

    // The kinds are those of RuleTargetKind.cs. Rules for a single person are left out, because they would show who the
    // members are.
    private const string ChannelPermissionsSql = """
        SELECT 0, 0, CAST(channel_id AS TEXT) AS channelId,
            CASE target_kind WHEN 1 THEN CAST(target_id AS TEXT) END AS roleId,
            CASE target_kind WHEN 2 THEN CAST(target_id AS TEXT) END AS groupId,
            permission, level
        FROM channel_levels WHERE server_number = $server AND target_kind <> 3
        """;

    private const string CategoryPermissionsSql = """
        SELECT 0, 0, CAST(category_id AS TEXT) AS categoryId,
            CASE target_kind WHEN 1 THEN CAST(target_id AS TEXT) END AS roleId,
            CASE target_kind WHEN 2 THEN CAST(target_id AS TEXT) END AS groupId,
            permission, level
        FROM category_levels WHERE server_number = $server AND target_kind <> 3
        """;

    // Each thread is a post of a forum. Its title goes when the messages of its author go.
    private const string ThreadsSql = """
        SELECT server_number, thread_id, CAST(thread_id AS TEXT) AS threadId,
            CAST(channel_id AS TEXT) AS channelId, message_id AS messageId,
            CASE WHEN deletes_messages = 1 THEN '' ELSE name END AS name, is_pinned AS isPinned,
            closed_by <> 0 AS isClosed, source_message_id AS createdFromMessageId,
            (SELECT group_concat(CAST(tag_id AS TEXT), ' ') FROM post_tags
                WHERE post_tags.server_number = threads.server_number
                    AND post_tags.thread_id = threads.thread_id) AS tagIds
        FROM threads JOIN accounts ON account_id = created_by
        WHERE server_number = $server AND thread_id > $item ORDER BY thread_id LIMIT $most
        """;

    // Not what someone has deleted, or wants to be deleted together with the account.
    // Messages of a deleted channel or thread can still be there for a while.
    private const string IsShown = """
        is_deleted = 0 AND deletes_messages = 0
            AND EXISTS (SELECT 1 FROM channels WHERE channels.server_number = messages.server_number
                AND channels.channel_id = messages.channel_id)
            AND (messages.thread_id = 0 OR EXISTS (SELECT 1 FROM threads
                WHERE threads.server_number = messages.server_number AND threads.thread_id = messages.thread_id))
        """;

    private const string MessagesSql = $"""
        SELECT server_number, message_id, message_id AS messageId, CAST(channel_id AS TEXT) AS channelId,
            CAST(NULLIF(thread_id, 0) AS TEXT) AS threadId, author_id AS authorId,
            CASE WHEN deleted_at IS NULL THEN username END AS author,
            sent_at AS sentAt, edited_at AS editedAt, pinned_at AS pinnedAt, text, reply_to_id AS answersMessageId,
            forwarded_at AS originalSentAt,
            CAST(item_id AS TEXT) AS itemId
        FROM messages JOIN accounts ON account_id = author_id
        WHERE server_number = $server AND message_id > $item AND {IsShown}
        ORDER BY message_id LIMIT $most
        """;

    private const string AttachmentsSql = $"""
        SELECT attachments.server_number, file_id, CAST(file_id AS TEXT) AS fileId, message_id AS messageId,
            attachments.name, size
        FROM attachments JOIN messages USING (message_id) JOIN accounts ON account_id = author_id
        WHERE attachments.server_number = $server AND file_id > $item AND {IsShown} ORDER BY file_id LIMIT $most
        """;

    // Only how many, like in the app.
    private const string ReactionsSql = $"""
        SELECT messages.server_number, message_id, message_id AS messageId,
            (SELECT group_concat(emoji || ' ' || count, char(10)) FROM (
                SELECT emoji, COUNT(*) AS count FROM reactions
                WHERE reactions.message_id = messages.message_id GROUP BY emoji)) AS reactions
        FROM messages JOIN accounts ON account_id = author_id
        WHERE messages.server_number = $server AND message_id > $item AND {IsShown}
            AND EXISTS (SELECT 1 FROM reactions WHERE reactions.message_id = messages.message_id)
        ORDER BY message_id LIMIT $most
        """;

    private const string PollsSql = $"""
        SELECT polls.server_number, message_id, message_id AS messageId, allows_several AS isMultipleChoice,
            ends_at AS endsAt, shows_voters AS showsVoters,
            (SELECT group_concat(text || ' ' || votes, char(10)) FROM (
                SELECT text, (SELECT COUNT(*) FROM poll_votes
                    WHERE poll_votes.message_id = poll_options.message_id
                        AND poll_votes.option_number = poll_options.option_number) AS votes
                FROM poll_options WHERE poll_options.message_id = polls.message_id
                ORDER BY option_number)) AS optionsWithVotes
        FROM polls JOIN messages USING (message_id) JOIN accounts ON account_id = author_id
        WHERE polls.server_number = $server AND message_id > $item AND {IsShown} ORDER BY message_id LIMIT $most
        """;

    private const string ItemsSql = """
        SELECT server_number, item_id, CAST(item_id AS TEXT) AS itemId,
            CASE kind WHEN 1 THEN 'Sticker' WHEN 2 THEN 'Gif' ELSE 'Emoji' END AS kind, name, added_at AS addedAt
        FROM repository_items WHERE server_number = $server AND item_id > $item ORDER BY item_id LIMIT $most
        """;

    public const string FilesSql = $"""
        SELECT * FROM (
            SELECT attachments.server_number, file_id AS id, CAST(file_id AS TEXT), attachments.name, hash, media_type
            FROM attachments JOIN files USING (file_number) JOIN messages USING (message_id)
                JOIN accounts ON account_id = author_id
            WHERE attachments.server_number = $server AND file_id > $item AND {IsShown}
            UNION ALL
            SELECT server_number, item_id, CAST(item_id AS TEXT), name, hash, media_type
            FROM repository_items JOIN files USING (file_number)
            WHERE server_number = $server AND item_id > $item
            UNION ALL
            SELECT server_number, thumbnail_id, CAST(thumbnail_id AS TEXT), 'thumbnail', hash, media_type
            FROM channel_thumbnails JOIN files USING (file_number)
            WHERE server_number = $server AND thumbnail_id > $item
            UNION ALL
            SELECT server_number, icon_id, CAST(icon_id AS TEXT), 'icon', hash, media_type
            FROM server_icons JOIN files USING (file_number)
            WHERE server_number = $server AND icon_id > $item)
        ORDER BY id LIMIT $most
        """;

    public static readonly IReadOnlyList<ExportSection> All =
    [
        new("server", ServerSql),
        new("settings", SettingsSql),
        new("roles", RolesSql),
        new("rolePermissions", RolePermissionsSql),
        new("groups", GroupsSql),
        new("groupPermissions", GroupPermissionsSql),
        new("categories", CategoriesSql),
        new("channels", ChannelsSql),
        new("forumTags", ForumTagsSql),
        new("channelPermissions", ChannelPermissionsSql),
        new("categoryPermissions", CategoryPermissionsSql),
        new("threads", ThreadsSql, IsLong: true),
        new("messages", MessagesSql, IsLong: true),
        new("attachments", AttachmentsSql, IsLong: true),
        new("reactions", ReactionsSql, IsLong: true),
        new("polls", PollsSql, IsLong: true),
        new("items", ItemsSql, IsLong: true),
    ];
}
