using Microsoft.AspNetCore.SignalR;
using OkParty.Api.Identity;

namespace OkParty.Api.Rooms;

public sealed class RoomHub(IRoomRepository rooms, GuestIdentityService identities) : Hub
{
    public async Task JoinRoom(string roomCode)
    {
        var http = Context.GetHttpContext();
        if (http is null) throw new HubException("hub.identity_required");

        var identity = await identities.ResolveAsync(http, Context.ConnectionAborted);
        if (identity is null) throw new HubException("hub.identity_required");

        var room = await rooms.GetByCodeAsync(roomCode, Context.ConnectionAborted);
        if (room is null) throw new HubException("room.not_found");
        if (room.Members.All(member => member.IdentityId != identity.Id))
            throw new HubException("room.membership_required");

        // The server derives the group key from the room record; clients cannot choose arbitrary groups.
        var member = room.Members.Single(x => x.IdentityId == identity.Id);
        await Groups.AddToGroupAsync(Context.ConnectionId, $"room:{room.Id}", Context.ConnectionAborted);
        await Groups.AddToGroupAsync(Context.ConnectionId, $"member:{member.MemberId}", Context.ConnectionAborted);
    }
}
