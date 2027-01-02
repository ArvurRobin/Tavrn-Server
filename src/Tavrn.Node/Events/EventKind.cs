namespace Tavrn.Node.Events;

/// <summary>What has changed. The numbers are stored in the database, so they never change.</summary>
internal enum EventKind
{
    /// <summary>The name or the role of an account.</summary>
    AccountChanged = 1,

    /// <summary>An account was logged in or out on a device.</summary>
    SessionsChanged = 2,

    /// <summary>The Server itself, or whether someone is still a member of it.</summary>
    ServerChanged = 3,

    /// <summary>The channels of a Server, or what members may do there.</summary>
    AccessChanged = 4,

    /// <summary>The roles or groups of a Server.</summary>
    RolesChanged = 5,

    /// <summary>A member of a Server. The item is the account.</summary>
    MemberChanged = 6,

    /// <summary>Someone has applied for a Server, or an application was answered.</summary>
    ApplicationsChanged = 7,

    /// <summary>An application was refused. Only the person who has applied learns about it.</summary>
    ApplicationRefused = 8,

    /// <summary>A message is new, or something about it has changed. The item is the message.</summary>
    MessageChanged = 9,

    /// <summary>
    /// What someone has done with a message, such as a reaction. Only the same person learns about it.
    /// </summary>
    OwnMarksChanged = 10,

    /// <summary>A thread is new, has another name or is gone. The item is the thread.</summary>
    ThreadChanged = 11,

    /// <summary>All messages of someone have disappeared or come back. The item is the account.</summary>
    MessagesOfAccountChanged = 12,

    /// <summary>There is a new report, or one was decided.</summary>
    ReportsChanged = 13,

    /// <summary>The notices of an account.</summary>
    NoticesChanged = 14,

    /// <summary>A sticker, GIF or custom emoji is new, hidden or gone. The item is its ID.</summary>
    ItemChanged = 15,

    /// <summary>The messages that someone wants to send later. Only the same person learns about it.</summary>
    ScheduledMessagesChanged = 16,
}
