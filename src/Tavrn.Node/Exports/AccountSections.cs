namespace Tavrn.Node.Exports;

/// <summary>
/// Everything that the Node stores about a person. Whoever adds a table with such data adds it here as well. Secrets
/// such as the protected password are left out, because they would only help a thief.
/// </summary>
internal static class AccountSections
{
    private const string AccountSql = """
        SELECT 0, 0, account_id AS accountId, username, email, created_at AS createdAt, last_used_at AS lastUsedAt,
            about, is_node_admin AS isNodeAdmin, hides_online_status AS isOnlineStatusHidden,
            suspended_at AS suspendedAt, suspension_reason AS suspensionReason
        FROM accounts WHERE account_id = $account
        """;

    private const string FormerUsernamesSql = """
        SELECT 0, 0, username, expires_at AS releasedAt FROM reserved_usernames WHERE account_id = $account
        """;

    private const string DevicesSql = """
        SELECT 0, 0, device_name AS name, created_at AS loggedInAt, last_used_at AS lastUsedAt
        FROM sessions WHERE account_id = $account
        """;

    private const string ServersSql = """
        SELECT 0, 0, servers.name AS address, display_name AS name, owner_id = $account AS isOwner,
            -- The built-in roles have no name of their own, see RoleKind in role.proto.
            CASE roles.kind WHEN 2 THEN 'Admin' WHEN 3 THEN 'User' ELSE roles.name END AS role,
            (SELECT group_concat(groups.name, ', ') FROM group_members JOIN groups USING (server_number, group_id)
                WHERE group_members.server_number = members.server_number AND account_id = $account) AS groups
        FROM server_members AS members JOIN servers USING (server_number) JOIN roles USING (server_number, role_id)
        WHERE account_id = $account
        """;

    private const string ApplicationsSql = """
        SELECT 0, 0, display_name AS server, message AS text, server_applications.created_at AS sentAt
        FROM server_applications JOIN servers USING (server_number) WHERE account_id = $account
        """;

    private const string InvitesSql = """
        SELECT 0, 0, display_name AS server, expires_at AS expiresAt, uses_left AS usesLeft
        FROM server_invites JOIN servers USING (server_number) WHERE created_by = $account
        """;

    private const string BansSql = """
        SELECT 0, 0, display_name AS server, reason, banned_at AS bannedAt
        FROM server_bans JOIN servers USING (server_number) WHERE account_id = $account
        """;

    private const string TimeOutsSql = """
        SELECT 0, 0, display_name AS server, reason, ends_at AS endsAt
        FROM server_time_outs JOIN servers USING (server_number) WHERE account_id = $account
        """;

    private const string MessagesSql = """
        SELECT messages.server_number, messages.message_id, messages.message_id AS messageId,
            display_name AS server, channels.name AS channel, threads.name AS thread,
            sent_at AS sentAt, edited_at AS editedAt, text, reply_to_id AS answersMessageId,
            forwarded_at AS originalSentAt, CAST(item_id AS TEXT) AS itemId,
            (SELECT group_concat(poll_options.text, char(10)) FROM poll_options
                WHERE poll_options.message_id = messages.message_id) AS pollOptions
        FROM messages JOIN servers USING (server_number)
            LEFT JOIN channels USING (server_number, channel_id)
            LEFT JOIN threads ON threads.server_number = messages.server_number
                AND threads.thread_id = messages.thread_id
        WHERE author_id = $account AND (messages.server_number, messages.message_id) > ($server, $item)
        ORDER BY messages.server_number, messages.message_id LIMIT $most
        """;

    private const string ReactionsSql = """
        SELECT server_number, message_id, message_id AS messageId, display_name AS server,
            group_concat(emoji, ' ') AS emojis
        FROM reactions JOIN servers USING (server_number)
        WHERE account_id = $account AND (server_number, message_id) > ($server, $item)
        GROUP BY server_number, message_id ORDER BY server_number, message_id LIMIT $most
        """;

    private const string VotesSql = """
        SELECT poll_votes.server_number, poll_votes.message_id, poll_votes.message_id AS messageId,
            display_name AS server, group_concat(poll_options.text, char(10)) AS options,
            shows_voters AS isVisibleToOthers
        FROM poll_votes JOIN servers USING (server_number) JOIN polls USING (message_id)
            JOIN poll_options USING (message_id, option_number)
        WHERE account_id = $account AND (poll_votes.server_number, poll_votes.message_id) > ($server, $item)
        GROUP BY poll_votes.server_number, poll_votes.message_id
        ORDER BY poll_votes.server_number, poll_votes.message_id LIMIT $most
        """;

    private const string ThreadsSql = """
        SELECT 0, 0, display_name AS server, threads.name, source_message_id AS createdFromMessageId
        FROM threads JOIN servers USING (server_number) WHERE created_by = $account
        """;

    private const string ReadMarkersSql = """
        SELECT 0, 0, display_name AS server, channels.name AS channel, threads.name AS thread,
            read_markers.message_id AS lastReadMessageId
        FROM server_members JOIN read_markers USING (server_number, account_id) JOIN servers USING (server_number)
            LEFT JOIN channels USING (server_number, channel_id)
            LEFT JOIN threads ON threads.server_number = read_markers.server_number
                AND threads.thread_id = read_markers.thread_id
        WHERE account_id = $account
        """;

    private const string ReportsSql = """
        SELECT 0, 0, display_name AS server, message_id AS messageId, reason, reported_at AS reportedAt
        FROM reports JOIN servers USING (server_number) WHERE reporter_id = $account
        """;

    private const string NoticesSql = """
        SELECT 0, 0, display_name AS server, place AS channel, text, notices.created_at AS sentAt
        FROM notices LEFT JOIN servers USING (server_number) WHERE account_id = $account
        """;

    // Reads the whole log once. Exports are too rare for two more indexes.
    private const string LogEntriesSql = """
        SELECT 0, entry_id, happened_at AS happenedAt, display_name AS server, action,
            actor_id = $account AS isDoneByYou, subject, reason
        FROM action_log LEFT JOIN servers USING (server_number)
        WHERE entry_id > $item AND (actor_id = $account OR account_id = $account)
        ORDER BY entry_id LIMIT $most
        """;

    private const string AttachmentsSql = """
        SELECT attachments.server_number, file_id, CAST(file_id AS TEXT) AS fileId, message_id AS messageId,
            display_name AS server, attachments.name, size
        FROM messages JOIN attachments USING (message_id)
            JOIN servers ON servers.server_number = attachments.server_number
        WHERE author_id = $account AND (attachments.server_number, file_id) > ($server, $item)
        ORDER BY attachments.server_number, file_id LIMIT $most
        """;

    // See NotificationLevel in personal.proto.
    private const string NotificationsSql = """
        SELECT 0, 0, display_name AS server, channels.name AS channel,
            CASE level WHEN 1 THEN 'Everything' WHEN 2 THEN 'Mentions' WHEN 3 THEN 'Nothing' END AS level,
            NULLIF(muted_until, 0) AS mutedUntil
        FROM server_members JOIN notification_settings USING (server_number, account_id)
            JOIN servers USING (server_number) LEFT JOIN channels USING (server_number, channel_id)
        WHERE account_id = $account
        """;

    // Only the numbers, because someone else has written the messages.
    private const string SavedSql = """
        SELECT 0, 0, display_name AS server, message_id AS messageId
        FROM saved_messages JOIN servers USING (server_number) WHERE account_id = $account
        """;

    private const string ScheduledSql = """
        SELECT 0, 0, display_name AS server, send_at AS sendAt, text, error <> 0 AS hasFailed
        FROM server_members JOIN scheduled_messages USING (server_number, account_id)
            JOIN servers USING (server_number)
        WHERE account_id = $account
        """;

    // Not sent yet. They are deleted a day after the upload, or after the time of their scheduled message.
    private const string UploadsSql = """
        SELECT 0, 0, CAST(upload_id AS TEXT) AS fileId, display_name AS server, uploads.name, size,
            started_at AS startedAt
        FROM uploads JOIN servers USING (server_number) WHERE account_id = $account
        """;

    private const string ItemsSql = """
        SELECT server_number, item_id, CAST(item_id AS TEXT) AS itemId, display_name AS server,
            CASE kind WHEN 1 THEN 'Sticker' WHEN 2 THEN 'Gif' ELSE 'Emoji' END AS kind, repository_items.name,
            added_at AS addedAt
        FROM repository_items JOIN servers USING (server_number)
        WHERE added_by = $account AND (server_number, item_id) > ($server, $item)
        ORDER BY server_number, item_id LIMIT $most
        """;

    /// <summary>The content of everything above that has a file.</summary>
    public const string FilesSql = """
        SELECT server, id, CAST(id AS TEXT), name, hash, media_type FROM (
            SELECT attachments.server_number AS server, file_id AS id, name, file_number, media_type
            FROM messages JOIN attachments USING (message_id) WHERE author_id = $account
            UNION ALL
            SELECT server_number, upload_id, name, file_number, media_type
            FROM uploads WHERE account_id = $account AND file_number IS NOT NULL
            UNION ALL
            SELECT server_number, item_id, name, file_number, media_type
            FROM repository_items WHERE added_by = $account
            UNION ALL
            SELECT 0, picture_id, 'picture', file_number, media_type
            FROM profile_pictures WHERE account_id = $account)
            JOIN files USING (file_number)
        WHERE (server, id) > ($server, $item) ORDER BY server, id LIMIT $most
        """;

    public static readonly IReadOnlyList<ExportSection> All =
    [
        new("account", AccountSql),
        new("formerUsernames", FormerUsernamesSql),
        new("devices", DevicesSql),
        new("servers", ServersSql),
        new("applications", ApplicationsSql),
        new("invitesToServers", InvitesSql),
        new("bans", BansSql),
        new("timeOuts", TimeOutsSql),
        new("messages", MessagesSql, IsLong: true),
        new("attachments", AttachmentsSql, IsLong: true),
        new("waitingUploads", UploadsSql),
        new("addedItems", ItemsSql, IsLong: true),
        new("reactions", ReactionsSql, IsLong: true),
        new("votes", VotesSql, IsLong: true),
        new("threads", ThreadsSql),
        new("readMarkers", ReadMarkersSql),
        new("notifications", NotificationsSql),
        new("savedMessages", SavedSql),
        new("scheduledMessages", ScheduledSql),
        new("openReports", ReportsSql),
        new("notices", NoticesSql),
        new("logEntries", LogEntriesSql, IsLong: true),
    ];
}
