namespace Tavrn.Node.Backups;

/// <summary>What was deleted. The numbers are stored, and also used in the schema change that notes them.</summary>
internal enum DeletionKind
{
    /// <summary>A single message. The item is its number.</summary>
    Message = 1,

    /// <summary>A channel with its messages and threads. The item is the channel.</summary>
    Channel = 2,

    /// <summary>The item is the thread.</summary>
    Thread = 3,

    /// <summary>
    /// The messages of an account on one Server, or on all if there is no Server. The item is the newest message that
    /// belongs to it.
    /// </summary>
    MessagesOfAuthor = 4,

    /// <summary>A Server came into the archive at that time, or back if there is none. Flag: by a Node Admin.</summary>
    Server = 5,

    /// <summary>The Server belongs to this account from then on.</summary>
    NewOwner = 6,

    /// <summary>
    /// An account came into the archive at that time, or back if there is none. Flag: together with its messages.
    /// </summary>
    Account = 7,

    /// <summary>An account that was never approved.</summary>
    RefusedAccount = 8,

    /// <summary>A sticker, GIF or custom emoji.</summary>
    Item = 9,

    /// <summary>The item is the thumbnail of a channel. The channel can have another one by now.</summary>
    Thumbnail = 10,

    /// <summary>The profile picture of an account. The account can have another one by now.</summary>
    ProfilePicture = 11,

    /// <summary>The icon of a Server, which can have another one by now.</summary>
    ServerIcon = 12,
}
