using Microsoft.Data.Sqlite;
using Tavrn.Node.Accounts;
using Tavrn.Node.Events;
using Tavrn.Node.Files;
using Tavrn.Node.Servers;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Repositories;

/// <summary>What members do with the stickers, GIFs and custom emojis of a Server.</summary>
internal static class ItemActions
{
    // Apps load all of them to offer a choice.
    private const int MostPerKind = 500;
    private const int ItemsPerPage = 200;

    /// <summary>Turns a finished upload into an item.</summary>
    public static Reply Add(ServerContext context, AddItemRequest request)
    {
        context.Require(Permission.Repositories, PermissionLevels.RepositoriesAdd);
        UploadRow upload = UploadActions.FindOwn(context, request.UploadId);
        ServerContext.Require(upload.IsForItem, ErrorCode.InvalidRequest);
        ServerContext.Require(upload.FileNumber is not null, ErrorCode.UploadIncomplete);
        string? name = upload.ItemKind == ItemKind.Emoji
            ? EmojiReference.IsNameAllowed(request.Name) ? request.Name : null
            : EnteredText.TidyName(request.Name, ItemRules.LongestName);
        ServerContext.Require(name is not null, ErrorCode.InvalidText);
        ServerContext.Require(
            !ItemStore.IsNameTaken(context.Connection, context.Server, upload.ItemKind, name!),
            ErrorCode.NameTaken);
        ServerContext.Require(
            ItemStore.Count(context.Connection, context.Server, upload.ItemKind) < MostPerKind,
            ErrorCode.TooMany);

        ItemStore.Add(context.Connection, context.Server, upload.Id, name!, context.Now);
        context.Announce(EventKind.ItemChanged, upload.Id);
        return new Reply { CreatedId = (ulong)upload.Id };
    }

    /// <summary>Deletes an item of this Server. Everyone can do that with the own ones.</summary>
    public static Reply Remove(ServerContext context, RemoveItemRequest request)
    {
        RepositoryItem? item = ItemStore.Find(context.Connection, context.Server, (long)request.ItemId);
        ServerContext.Require(item is { IsForeign: false }, ErrorCode.NotFound);
        var addedBy = new AccountId((long)item!.AddedById);
        if (addedBy != context.Account)
        {
            context.Require(Permission.Repositories, PermissionLevels.RepositoriesManage);
            context.Log(LoggedAction.ItemRemoved, addedBy, item.Name);
        }

        Remove(context.Connection, context.Server, (long)item.ItemId);
        return new Reply();
    }

    public static Reply List(ServerContext context, ListItemsRequest request)
    {
        ServerContext.Require(ItemRules.Find(request.Kind) is not null, ErrorCode.InvalidRequest);
        long after = (long)request.AfterItemId;
        List<RepositoryItem> items = request.IsForeign
            ? ItemStore.ListForeign(
                context.Connection,
                context.Server,
                request.Kind,
                withHidden: context.Access.Can(
                    Permission.Repositories,
                    PermissionLevels.RepositoriesManage,
                    context.Time),
                after,
                ItemsPerPage + 1)
            : ItemStore.List(context.Connection, context.Server, request.Kind, after, ItemsPerPage + 1);
        var list = new ItemList { HasMore = items.Count > ItemsPerPage };
        list.Items.AddRange(items.Take(ItemsPerPage));
        return new Reply { ItemList = list };
    }

    /// <summary>Hides an item of another Server on this one, or shows it again.</summary>
    public static Reply Hide(ServerContext context, HideForeignItemRequest request)
    {
        context.Require(Permission.Repositories, PermissionLevels.RepositoriesManage);
        RepositoryItem? item = ItemStore.Find(context.Connection, context.Server, (long)request.ItemId);
        ServerContext.Require(item is { IsForeign: true }, ErrorCode.NotFound);
        if (item!.IsHidden != request.IsHidden)
        {
            ItemStore.SetHidden(context.Connection, context.Server, (long)item.ItemId, request.IsHidden);
            context.Log(
                request.IsHidden ? LoggedAction.ForeignItemHidden : LoggedAction.ForeignItemShown,
                subject: item.Name);
            context.Announce(EventKind.ItemChanged, (long)item.ItemId);
        }

        return new Reply();
    }

    /// <summary>
    /// Returns an item that the member may use in a message here: one of this Server, one that was used here before, or
    /// one of another Server on which the person is a member as well.
    /// </summary>
    /// <returns>Nothing if there is no such item, or if it is hidden here.</returns>
    public static RepositoryItem? FindForUse(ServerContext context, long id)
    {
        RepositoryItem? known = ItemStore.Find(context.Connection, context.Server, id);
        if (known is not null)
        {
            return known.IsHidden ? null : known;
        }

        return ItemStore.FindElsewhere(context.Connection, context.Server, context.Account, id);
    }

    /// <summary>
    /// Notes the use of an item. From then on, everyone here can see one that comes from another Server.
    /// </summary>
    public static void NoteUse(ServerContext context, RepositoryItem item)
    {
        long id = (long)item.ItemId;
        if (item.IsForeign && ItemStore.Find(context.Connection, context.Server, id) is null)
        {
            ItemStore.AddForeign(context.Connection, context.Server, id);
            context.Announce(EventKind.ItemChanged, id);
        }
    }

    /// <summary>Deletes what someone has added, on one Server or on all.</summary>
    public static void RemoveAllOf(SqliteConnection connection, AccountId account, ServerNumber? server)
    {
        foreach ((ServerNumber itemServer, long item) in ItemStore.ListOf(connection, account, server))
        {
            Remove(connection, itemServer, item);
        }
    }

    private static void Remove(SqliteConnection connection, ServerNumber server, long item)
    {
        List<ServerNumber> users = ItemStore.ListUsers(connection, item);
        ItemStore.Remove(connection, server, item);
        EventLog.AddForServer(connection, EventKind.ItemChanged, server, item);
        foreach (ServerNumber user in users)
        {
            EventLog.AddForServer(connection, EventKind.ItemChanged, user, item);
        }
    }
}
