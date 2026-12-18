namespace OkParty.Api.Games;

/// <summary>Executes due game transitions independently of connected clients.</summary>
public sealed class GameTimerWorker(
    IGameTimerQueue timers,
    GameCommandService commands,
    ILogger<GameTimerWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var dueRooms = await timers.GetDueRoomIdsAsync(DateTimeOffset.UtcNow, 50, stoppingToken);
                foreach (var roomId in dueRooms)
                {
                    stoppingToken.ThrowIfCancellationRequested();
                    try
                    {
                        await commands.ProcessDueTimerAsync(roomId, stoppingToken);
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "Failed to process due game timer for room {RoomId}.", roomId);
                    }
                }

                await Task.Delay(dueRooms.Count == 0
                    ? TimeSpan.FromMilliseconds(500)
                    : TimeSpan.FromMilliseconds(100), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Game timer polling failed.");
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }
        }
    }
}
