using Tavrn.Node.Files;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Chat;

/// <summary>The content of a message that its author may send.</summary>
/// <param name="Text">Without spaces around it. Can be empty.</param>
/// <param name="Uploads">Its files, which are complete.</param>
/// <param name="Item">Its sticker or GIF, or nothing.</param>
/// <param name="Poll">Its poll, or nothing.</param>
/// <param name="Mentions">Who is mentioned in the text.</param>
/// <param name="ReplyTo">The message that it replies to, or nothing.</param>
internal sealed record CheckedMessage(
    string Text,
    IReadOnlyList<UploadRow> Uploads,
    long? Item,
    Poll? Poll,
    IReadOnlyCollection<Mention> Mentions,
    long? ReplyTo);
