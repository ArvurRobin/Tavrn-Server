-- Profiles. They belong to the account, so they are the same on all Servers of the Node.
ALTER TABLE accounts ADD COLUMN about TEXT NOT NULL DEFAULT '';

CREATE TABLE profile_pictures (
    picture_id INTEGER NOT NULL PRIMARY KEY,
    account_id INTEGER NOT NULL UNIQUE REFERENCES accounts (account_id) ON DELETE CASCADE,
    file_number INTEGER NOT NULL REFERENCES files (file_number),
    media_type INTEGER NOT NULL
) STRICT;

CREATE INDEX pictures_by_file ON profile_pictures (file_number);

CREATE TRIGGER pictures_use_files AFTER INSERT ON profile_pictures
BEGIN
    UPDATE files SET use_count = use_count + 1 WHERE file_number = new.file_number;
END;

CREATE TRIGGER pictures_give_back AFTER DELETE ON profile_pictures
BEGIN
    UPDATE files SET use_count = use_count - 1 WHERE file_number = old.file_number;
END;

-- For restored backups, see change 16.
CREATE TRIGGER deleted_pictures_are_noted AFTER DELETE ON profile_pictures
BEGIN
    INSERT INTO deletions (kind, account_id, item_id) VALUES (11, old.account_id, old.picture_id);
END;

-- How a Server looks to people who do not know it yet.
ALTER TABLE servers ADD COLUMN description TEXT NOT NULL DEFAULT '';

-- At most one each. An upload for one has neither a channel nor a kind of item: its item_kind is -1.
CREATE TABLE server_icons (
    icon_id INTEGER NOT NULL PRIMARY KEY,
    server_number INTEGER NOT NULL UNIQUE REFERENCES servers (server_number) ON DELETE CASCADE,
    size INTEGER NOT NULL,
    file_number INTEGER NOT NULL REFERENCES files (file_number),
    media_type INTEGER NOT NULL
) STRICT;

CREATE INDEX icons_by_file ON server_icons (file_number);

CREATE TRIGGER icons_take_storage AFTER INSERT ON server_icons
BEGIN
    UPDATE servers SET stored_bytes = stored_bytes + new.size WHERE server_number = new.server_number;
    UPDATE files SET use_count = use_count + 1 WHERE file_number = new.file_number;
END;

CREATE TRIGGER icons_give_back AFTER DELETE ON server_icons
BEGIN
    UPDATE servers SET stored_bytes = stored_bytes - old.size WHERE server_number = old.server_number;
    UPDATE files SET use_count = use_count - 1 WHERE file_number = old.file_number;
END;

CREATE TRIGGER deleted_icons_are_noted AFTER DELETE ON server_icons
WHEN EXISTS (SELECT 1 FROM servers WHERE server_number = old.server_number)
BEGIN
    INSERT INTO deletions (kind, server_number, item_id) VALUES (12, old.server_number, old.icon_id);
END;

-- In which colour the names of the members are shown, with 8 bits each for red, green and blue. 0 is the normal one.
ALTER TABLE roles ADD COLUMN color INTEGER NOT NULL DEFAULT 0;

-- How long members have to wait between two messages.
ALTER TABLE channels ADD COLUMN slow_mode_seconds INTEGER NOT NULL DEFAULT 0;

-- The same as channel_levels, for all channels of a category. What a channel says itself counts more.
CREATE TABLE category_levels (
    server_number INTEGER NOT NULL,
    category_id INTEGER NOT NULL,
    -- See RuleTarget.cs.
    target_kind INTEGER NOT NULL,
    target_id INTEGER NOT NULL,
    permission INTEGER NOT NULL,
    level INTEGER NOT NULL,
    PRIMARY KEY (server_number, category_id, target_kind, target_id, permission),
    FOREIGN KEY (server_number, category_id) REFERENCES categories (server_number, category_id) ON DELETE CASCADE
) STRICT, WITHOUT ROWID;

CREATE INDEX category_levels_by_target ON category_levels (server_number, target_kind, target_id);

-- What someone wants to be notified about. Only contains what differs from "everything".
CREATE TABLE notification_settings (
    server_number INTEGER NOT NULL,
    account_id INTEGER NOT NULL,
    -- 0 stands for the Server itself.
    channel_id INTEGER NOT NULL,
    -- See NotificationLevel in personal.proto.
    level INTEGER NOT NULL,
    -- In milliseconds since 1970, UTC, or 0.
    muted_until INTEGER NOT NULL,
    PRIMARY KEY (server_number, account_id, channel_id),
    FOREIGN KEY (server_number, account_id) REFERENCES server_members (server_number, account_id) ON DELETE CASCADE
) STRICT, WITHOUT ROWID;

CREATE INDEX notification_settings_by_channel ON notification_settings (server_number, channel_id);

CREATE TRIGGER deleted_channels_need_no_notifications AFTER DELETE ON channels
BEGIN
    DELETE FROM notification_settings WHERE server_number = old.server_number AND channel_id = old.channel_id;
END;

-- Lists the messages that mention someone, the newest first.
CREATE INDEX mentions_by_target ON mentions (server_number, target_kind, target_id, message_id);

-- The messages that someone wants to find again. Whoever leaves the Server loses them, because nobody could show them
-- any more.
CREATE TABLE saved_messages (
    account_id INTEGER NOT NULL,
    message_id INTEGER NOT NULL REFERENCES messages (message_id) ON DELETE CASCADE,
    server_number INTEGER NOT NULL,
    PRIMARY KEY (account_id, message_id),
    FOREIGN KEY (server_number, account_id) REFERENCES server_members (server_number, account_id) ON DELETE CASCADE
) STRICT, WITHOUT ROWID;

CREATE INDEX saved_by_message ON saved_messages (message_id);
CREATE INDEX saved_by_server ON saved_messages (server_number, account_id);

CREATE TRIGGER deleted_messages_are_not_saved AFTER UPDATE OF is_deleted ON messages WHEN new.is_deleted = 1
BEGIN
    DELETE FROM saved_messages WHERE message_id = new.message_id;
END;

-- When the original of a forwarded message was sent. Empty for all others.
ALTER TABLE messages ADD COLUMN forwarded_at INTEGER;

-- Where the original is, if it is on the same Server.
CREATE TABLE forwards (
    message_id INTEGER NOT NULL PRIMARY KEY REFERENCES messages (message_id) ON DELETE CASCADE,
    server_number INTEGER NOT NULL,
    source_message_id INTEGER NOT NULL,
    source_channel_id INTEGER NOT NULL,
    source_thread_id INTEGER NOT NULL
) STRICT;

-- For a search without words: everything on a Server, and everything with a file, the newest first.
CREATE INDEX messages_by_server ON messages (server_number);
CREATE INDEX messages_with_files ON messages (server_number) WHERE attachment_count > 0;

-- With words, the search index itself knows which messages have files. Otherwise, a search for a frequent word would have
-- to look at every message that contains it. See change 14 for how the index works.
DROP TRIGGER messages_are_searchable;
DROP TRIGGER old_texts_leave_search;
DROP TRIGGER new_texts_are_searchable;
DROP TRIGGER deleted_messages_leave_search;
DROP VIEW message_search_content;

INSERT INTO message_search (message_search, rowid, text, place)
SELECT 'delete', message_id, text, 's' || server_number || ' c' || channel_id FROM messages
WHERE attachment_count > 0 AND text <> '';

CREATE VIEW message_search_content AS
SELECT message_id, text,
    's' || server_number || ' c' || channel_id || iif(attachment_count > 0, ' file', '') AS place
FROM messages WHERE text <> '';

INSERT INTO message_search (rowid, text, place)
SELECT message_id, text, place FROM message_search_content
WHERE message_id IN (SELECT message_id FROM messages WHERE attachment_count > 0);

CREATE TRIGGER messages_are_searchable AFTER INSERT ON messages WHEN new.text <> ''
BEGIN
    INSERT INTO message_search (rowid, text, place) VALUES (new.message_id, new.text,
        's' || new.server_number || ' c' || new.channel_id || iif(new.attachment_count > 0, ' file', ''));
END;

CREATE TRIGGER old_texts_leave_search AFTER UPDATE OF text ON messages WHEN old.text <> ''
BEGIN
    INSERT INTO message_search (message_search, rowid, text, place) VALUES ('delete', old.message_id, old.text,
        's' || old.server_number || ' c' || old.channel_id || iif(old.attachment_count > 0, ' file', ''));
END;

CREATE TRIGGER new_texts_are_searchable AFTER UPDATE OF text ON messages WHEN new.text <> ''
BEGIN
    INSERT INTO message_search (rowid, text, place) VALUES (new.message_id, new.text,
        's' || new.server_number || ' c' || new.channel_id || iif(new.attachment_count > 0, ' file', ''));
END;

CREATE TRIGGER deleted_messages_leave_search AFTER DELETE ON messages WHEN old.text <> ''
BEGIN
    INSERT INTO message_search (message_search, rowid, text, place) VALUES ('delete', old.message_id, old.text,
        's' || old.server_number || ' c' || old.channel_id || iif(old.attachment_count > 0, ' file', ''));
END;

-- Messages that the Node sends later. The content is a SendMessageRequest without its text, see message.proto. Its
-- uploads stay, because their time begins when the message is sent.
CREATE TABLE scheduled_messages (
    scheduled_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    server_number INTEGER NOT NULL,
    account_id INTEGER NOT NULL,
    send_at INTEGER NOT NULL,
    text TEXT NOT NULL,
    content BLOB NOT NULL,
    -- Why it could not be sent, see ErrorCode in error_code.proto. 0 while it waits.
    error INTEGER NOT NULL DEFAULT 0,
    -- Whether the Node was restored from a backup, so that it cannot know whether the message was cancelled
    -- or already sent.
    is_held INTEGER NOT NULL DEFAULT 0 CHECK (is_held IN (0, 1)),
    FOREIGN KEY (server_number, account_id) REFERENCES server_members (server_number, account_id) ON DELETE CASCADE
) STRICT;

CREATE INDEX scheduled_by_time ON scheduled_messages (send_at) WHERE error = 0 AND is_held = 0;
CREATE INDEX scheduled_by_author ON scheduled_messages (server_number, account_id, send_at);

-- How many messages a post has, without the first one and without deleted ones.
ALTER TABLE threads ADD COLUMN reply_count INTEGER NOT NULL DEFAULT 0;

UPDATE threads SET reply_count = (
    SELECT COUNT(*) FROM messages
    WHERE messages.server_number = threads.server_number AND messages.channel_id = threads.channel_id
        AND messages.thread_id = threads.thread_id AND messages.message_id <> threads.message_id
        AND messages.is_deleted = 0);

-- The first message comes while the thread does not know it yet.
DROP TRIGGER messages_move_threads;
CREATE TRIGGER messages_move_threads AFTER INSERT ON messages WHEN new.thread_id <> 0
BEGIN
    UPDATE threads SET last_message_id = new.message_id, reply_count = reply_count + (message_id <> 0)
    WHERE server_number = new.server_number AND thread_id = new.thread_id;
END;

CREATE TRIGGER deleted_messages_are_no_replies AFTER UPDATE OF is_deleted ON messages
WHEN new.thread_id <> 0 AND old.is_deleted = 0 AND new.is_deleted = 1
BEGIN
    UPDATE threads SET reply_count = reply_count - 1
    WHERE server_number = new.server_number AND thread_id = new.thread_id AND message_id <> new.message_id;
END;
