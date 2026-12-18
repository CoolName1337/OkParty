using Microsoft.AspNetCore.SignalR;

namespace OkParty.Api.Rooms;

public sealed class RoomHub : Hub
{
    public Task JoinRoom(string roomId) =>
        Groups.AddToGroupAsync(Context.ConnectionId, $"room:{roomId}");

    public Task JoinMember(string memberId) =>
        Groups.AddToGroupAsync(Context.ConnectionId, $"member:{memberId}");
}
