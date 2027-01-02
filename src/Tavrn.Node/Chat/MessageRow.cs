using Tavrn.Node.Accounts;

namespace Tavrn.Node.Chat;

/// <summary>What has to be known about a message before someone may do something with it.</summary>
/// <param name="Id">Rises with each message of the Node.</param>
/// <param name="Place">Where it is.</param>
/// <param name="Author">Who has written it.</param>
/// <param name="Text">What it says.</param>
/// <param name="IsPinned">Whether it is pinned.</param>
/// <param name="NeedsText">False if it also has files, a sticker or a GIF.</param>
/// <param name="SentAt">In milliseconds since 1970, UTC.</param>
/// <param name="ForwardedAt">When the original was sent, or nothing if this is none.</param>
/// <param name="Item">Its sticker or GIF, or nothing.</param>
internal sealed record MessageRow(
    long Id,
    Place Place,
    AccountId Author,
    string Text,
    bool IsPinned,
    bool NeedsText,
    long SentAt,
    long? ForwardedAt,
    long? Item);
