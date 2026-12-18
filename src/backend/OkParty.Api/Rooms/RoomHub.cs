using Microsoft.AspNetCore.SignalR;
using OkParty.Domain.Rooms;

namespace OkParty.Api.Rooms;

/// <summary>Realtime transport only; the room repository/runtime remains authoritative.</summary>
public sealed class RoomHub(IRoomRepository rooms) : Hub
{
    public async Task Subscribe(string roomCode, string memberId)
    {
        var room = await rooms.GetByCodeAsync(roomCode, Context.ConnectionAborted);
        if (room is null || room.Status == RoomStatus.Closed || room.Members.All(x => x.MemberId != memberId))
            throw new HubException("Room membership was not found.");
        await Groups.AddToGroupAsync(Context.ConnectionId, $"room:{room.Id}");
    }
}
