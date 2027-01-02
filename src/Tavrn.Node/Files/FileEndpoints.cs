using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using Tavrn.Node.Accounts;
using Tavrn.Node.Exports;
using Tavrn.Node.Login;
using Tavrn.Node.Profiles;
using Tavrn.Node.Servers;
using Tavrn.Node.Web;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Files;

/// <summary>The part of the REST API that carries the content of files, see file.proto.</summary>
internal static class FileEndpoints
{
    public static void MapFiles(this WebApplication application)
    {
        ApiGate gate = application.Services.GetRequiredService<ApiGate>();
        UploadReceiver uploads = application.Services.GetRequiredService<UploadReceiver>();
        FileDownloads downloads = application.Services.GetRequiredService<FileDownloads>();

        const string FilePath = "/files/{server}/{file}";
        application.MapPatch(FilePath, gate.ForUsers((context, session) => AnswerAsync(
            context,
            (server, file) => ReceiveAsync(context, session, uploads, server, file))));
        application.MapMethods(FilePath, [HttpMethods.Head], gate.ForUsers((context, session) => AnswerAsync(
            context,
            async (server, file) =>
            {
                long offset = await uploads.ReadOffsetAsync(session.Account, server, file, context.RequestAborted);
                SetOffset(context, offset);
            })));
        application.MapGet(FilePath, gate.ForUsers((context, session) => AnswerAsync(
            context,
            (server, file) => downloads.SendFileAsync(context, session.Account, server, file))));
        ServerExport export = application.Services.GetRequiredService<ServerExport>();
        application.MapPost("/api/servers/{server}/export", gate.ForUsers((context, session) => AnswerAsync(
            context,
            () => export.AnswerAsync(context, session.Account, ReadServer(context)))));
        application.MapGet("/files/{server}/items/{file}", gate.ForUsers((context, session) => AnswerAsync(
            context,
            (server, item) => downloads.SendItemAsync(context, session.Account, server, item))));
        application.MapGet("/files/{server}/thumbnails/{file}", gate.ForUsers((context, session) => AnswerAsync(
            context,
            (server, thumbnail) => downloads.SendThumbnailAsync(context, session.Account, server, thumbnail))));
        application.MapGet("/files/{server}/icons/{file}", gate.ForUsers((context, session) => AnswerAsync(
            context,
            (server, icon) => downloads.SendIconAsync(
                context,
                session.Account,
                server,
                icon,
                context.Request.Headers[FileRules.InviteHeader].ToString()))));
        application.MapGet("/files/{server}/pictures/{file}", gate.ForUsers((context, session) => AnswerAsync(
            context,
            (server, picture) => downloads.SendPictureAsync(context, session.Account, server, picture))));
        MapOwnPicture(application, gate, downloads);
    }

    private static void MapOwnPicture(WebApplication application, ApiGate gate, FileDownloads downloads)
    {
        ProfilePictures pictures = application.Services.GetRequiredService<ProfilePictures>();
        application.MapGet(FileRules.OwnPicturePath, gate.ForUsers((context, session) => AnswerAsync(
            context,
            () => downloads.SendOwnPictureAsync(context, session.Account))));
        application.MapPut(FileRules.OwnPicturePath, gate.ForUsers((context, session) => AnswerAsync(
            context,
            async () =>
            {
                LimitLength(context, ItemRules.SmallPicture.LargestBytes);
                await pictures.SetAsync(session.Account, context.Request.Body, context.RequestAborted);
                context.Response.StatusCode = StatusCodes.Status204NoContent;
            })));
        application.MapDelete(FileRules.OwnPicturePath, gate.ForUsers((context, session) => AnswerAsync(
            context,
            async () =>
            {
                await pictures.RemoveAsync(session.Account, context.RequestAborted);
                context.Response.StatusCode = StatusCodes.Status204NoContent;
            })));
    }

    /// <summary>Answers a refusal with its reason.</summary>
    private static async Task RefuseAsync(HttpContext context, RefusedException refusal)
    {
        context.Response.StatusCode = refusal.Error switch
        {
            ErrorCode.NotFound => StatusCodes.Status404NotFound,
            ErrorCode.NotAllowed or ErrorCode.ServerSuspended => StatusCodes.Status403Forbidden,
            ErrorCode.FileTooLarge => StatusCodes.Status413PayloadTooLarge,
            ErrorCode.WrongFileType => StatusCodes.Status415UnsupportedMediaType,
            ErrorCode.TryAgain or ErrorCode.TooManyTries => StatusCodes.Status429TooManyRequests,
            ErrorCode.StorageFull or ErrorCode.NodeFull => StatusCodes.Status507InsufficientStorage,
            _ => StatusCodes.Status400BadRequest,
        };
        if (refusal.Wait > TimeSpan.Zero)
        {
            context.Response.Headers.RetryAfter =
                Math.Ceiling(refusal.Wait.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        }

        await JsonExchange.AnswerAsync(
            context,
            new FileRefusal((int)refusal.Error),
            FileFormat.Default.FileRefusal);
    }

    /// <summary>Reads the address, and answers refusals. What is no ID looks like a file that does not exist.</summary>
    private static Task AnswerAsync(HttpContext context, Func<ServerId, ulong, Task> answer)
    {
        return AnswerAsync(context, () => answer(ReadServer(context), ReadFile(context)));
    }

    private static ServerId ReadServer(HttpContext context)
    {
        bool isId = ServerId.TryParse(context.Request.RouteValues["server"] as string, out ServerId server);
        ServerContext.Require(isId, ErrorCode.NotFound);
        return server;
    }

    private static ulong ReadFile(HttpContext context)
    {
        bool isId = ulong.TryParse(
            context.Request.RouteValues["file"] as string,
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out ulong file);
        ServerContext.Require(isId, ErrorCode.NotFound);
        return file;
    }

    private static async Task AnswerAsync(HttpContext context, Func<Task> answer)
    {
        try
        {
            await answer();
        }
        catch (RefusedException refusal)
        {
            await RefuseAsync(context, refusal);
        }
    }

    private static async Task ReceiveAsync(
        HttpContext context,
        Session session,
        UploadReceiver uploads,
        ServerId server,
        ulong upload)
    {
        bool hasOffset = long.TryParse(
            context.Request.Headers[FileRules.OffsetHeader],
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out long offset);
        ServerContext.Require(hasOffset, ErrorCode.InvalidRequest);
        try
        {
            ReceivedPart received = await uploads.ReceiveAsync(
                session.Account,
                server,
                upload,
                offset,
                length => LimitLength(context, length),
                context.Request.Body,
                context.RequestAborted);
            SetOffset(context, received.Offset);
            context.Response.StatusCode = received.IsConflict
                ? StatusCodes.Status409Conflict
                : StatusCodes.Status204NoContent;
        }
        catch (Exception error) when (error is ConnectionResetException or OperationCanceledException)
        {
            // The app is gone, or has continued on another connection. What has arrived is kept.
            context.Abort();
        }
    }

    /// <summary>The web server refuses everything that is longer than what was announced.</summary>
    private static void LimitLength(HttpContext context, long length)
    {
        ServerContext.Require(context.Request.ContentLength is null or <= 0 || context.Request.ContentLength <= length,
            ErrorCode.FileTooLarge);
        context.Features.GetRequiredFeature<IHttpMaxRequestBodySizeFeature>().MaxRequestBodySize = length;
    }

    private static void SetOffset(HttpContext context, long offset)
    {
        context.Response.Headers.CacheControl = CacheControlHeaderValue.NoStoreString;
        context.Response.Headers[FileRules.OffsetHeader] = offset.ToString(CultureInfo.InvariantCulture);
    }
}
