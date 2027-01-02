using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Personal;

/// <summary>A message that the Node sends later.</summary>
/// <param name="Id">Rises with each one of the Node.</param>
/// <param name="Message">What is going to be sent, and where.</param>
/// <param name="SendAt">In milliseconds since 1970, UTC.</param>
/// <param name="Error">Why it was not sent, or Unspecified.</param>
/// <param name="IsHeld">Whether the Node does not dare to send it any more, see personal.proto.</param>
internal sealed record ScheduledRow(
    long Id,
    SendMessageRequest Message,
    long SendAt,
    ErrorCode Error = ErrorCode.Unspecified,
    bool IsHeld = false);
