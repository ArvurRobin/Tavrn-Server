using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Files;

/// <summary>
/// What uploads are for that are neither a file of a message nor an item. The numbers are stored in the place of the
/// kind of item, and never appear outside of the Node.
/// </summary>
internal static class UploadPurpose
{
    /// <summary>The picture of a channel.</summary>
    public const ItemKind Thumbnail = ItemKind.Unspecified;

    /// <summary>The picture of the Server.</summary>
    public const ItemKind Icon = (ItemKind)(-1);
}
