namespace OkParty.Api.Rooms;

public interface IRoomLock
{
    Task<IAsyncDisposable> AcquireAsync(string roomId, CancellationToken cancellationToken);
}
