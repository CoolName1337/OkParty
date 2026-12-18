using Microsoft.AspNetCore.SignalR;

namespace OkParty.Api.Rooms;

public sealed class RoomHub : Hub
{
    // Membership authorization is not yet backed by an authenticated identity.
    // Do not expose member-group joins until member claims can be verified.
    public Task JoinRoom(string roomId) =>
        Groups.AddToGroupAsync(Context.ConnectionId, $"room:{roomId}");
}
