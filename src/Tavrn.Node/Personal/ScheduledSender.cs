using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Tavrn.Hosting.Storage;
using Tavrn.Node.Events;
using Tavrn.Node.Servers;
using Tavrn.Protocol.Messages;

namespace Tavrn.Node.Personal;

/// <summary>
/// Sends scheduled messages when their time has come. What was due while the Node was off is sent as soon as it runs
/// again.
/// </summary>
internal sealed class ScheduledSender : BackgroundService
{
    // Nobody chooses a time to the second, and looking costs next to nothing.
    private static readonly TimeSpan s_pause = TimeSpan.FromSeconds(5);

    private readonly Database _database;
    private readonly ServerRequests _servers;
    private readonly NodeDoor _door;
    private readonly TimeProvider _time;

    public ScheduledSender(Database database, ServerRequests servers, NodeDoor door, TimeProvider time)
    {
        _database = database;
        _servers = servers;
        _door = door;
        _time = time;
    }

    /// <summary>Sends everything that is due at the moment.</summary>
    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        long now = _time.GetUtcNow().ToUnixTimeMilliseconds();

        // Each round sends the message, notes an error or moves it to a later time, so this comes to an end.
        while (await _database.ReadAsync(
            connection => ScheduledStore.FindDue(connection, now),
            cancellationToken) is DueMessage due)
        {
            await SendAsync(due, now, cancellationToken);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await _door.WhenOpenAsync(stoppingToken);
        using var timer = new PeriodicTimer(s_pause, _time);
        do
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (SqliteException)
            {
                // For example a full disk. What is left is still in the list.
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task SendAsync(DueMessage due, long now, CancellationToken cancellationToken)
    {
        try
        {
            ServerContext.Require(due.IsAuthorActive, ErrorCode.NotAllowed);
            await _servers.ChangeAsync(
                due.Author,
                due.Server,
                context => ScheduleActions.Send(context, due.Id),
                cancellationToken);
        }
        catch (RefusedException refusal) when (refusal.Error == ErrorCode.TryAgain)
        {
            // Too many messages at once, or slow mode. Others can go first.
            long later = now + (long)Math.Max(refusal.Wait.TotalMilliseconds, 1);
            await _database.WriteAsync(
                connection =>
                {
                    ScheduledStore.Postpone(connection, due.Id, later);
                    return true;
                },
                cancellationToken);
        }
        catch (RefusedException refusal)
        {
            await _database.WriteAsync(
                connection => NoteError(connection, due, refusal.Error),
                cancellationToken);
        }
    }

    private static bool NoteError(SqliteConnection connection, DueMessage due, ErrorCode error)
    {
        if (ScheduledStore.SetError(connection, due.Id, error) is not ServerNumber server)
        {
            return false;
        }

        EventLog.AddForMember(connection, EventKind.ScheduledMessagesChanged, server, due.Author);
        return true;
    }
}
