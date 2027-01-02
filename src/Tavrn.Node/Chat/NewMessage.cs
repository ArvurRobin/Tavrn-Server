using Tavrn.Node.Accounts;

namespace Tavrn.Node.Chat;

/// <summary>A message that is about to be saved.</summary>
/// <param name="Place">Where it goes.</param>
/// <param name="Author">Who sends it.</param>
/// <param name="Text">Already checked.</param>
/// <param name="ReplyTo">The message that it replies to, or nothing.</param>
/// <param name="SentAt">In milliseconds since 1970, UTC.</param>
/// <param name="AttachmentCount">How many files it has. They are saved after the message.</param>
/// <param name="Item">Its sticker or GIF, or nothing.</param>
/// <param name="ForwardedAt">When the original was sent, or nothing if this is none.</param>
internal sealed record NewMessage(
    Place Place,
    AccountId Author,
    string Text,
    long? ReplyTo,
    long SentAt,
    int AttachmentCount = 0,
    long? Item = null,
    long? ForwardedAt = null);
