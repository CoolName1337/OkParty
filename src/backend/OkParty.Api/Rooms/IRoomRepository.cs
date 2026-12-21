using OkParty.Domain.Rooms;

namespace OkParty.Api.Rooms;

public interface IRoomRepository
{
    Task AddAsync(Room room, CancellationToken cancellationToken);
    Task SaveAsync(Room room, CancellationToken cancellationToken);
    Task DeleteAsync(Room room, CancellationToken cancellationToken);
    Task<Room?> GetByIdAsync(string roomId, CancellationToken cancellationToken);
    Task<Room?> GetByCodeAsync(string code, CancellationToken cancellationToken);
}
