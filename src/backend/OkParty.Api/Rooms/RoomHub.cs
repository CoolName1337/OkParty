using Microsoft.AspNetCore.SignalR;
using OkParty.Api.Identity;

namespace OkParty.Api.Rooms;

public sealed class RoomHub(
    IRoomRepository rooms, GuestIdentityService identities, IRoomLock roomLock,
    IEmptyRoomCleanupQueue cleanup, ILogger<RoomHub> logger) : Hub
{
    private const string RoomIdItem = "okparty.room-id";
    private const string MemberIdItem = "okparty.member-id";

    public async Task JoinRoom(string roomCode)
    {
        var http = Context.GetHttpContext();
        if (http is null) throw new HubException("hub.identity_required");
        var identity = await identities.ResolveAsync(http, Context.ConnectionAborted);
        if (identity is null) throw new HubException("hub.identity_required");

        var initial = await rooms.GetByCodeAsync(roomCode, Context.ConnectionAborted);
        if (initial is null) throw new HubException("room.not_found");
        if (Context.Items.TryGetValue(RoomIdItem, out var joinedRoom)
            && joinedRoom is string existingRoomId && existingRoomId != initial.Id)
            throw new HubException("hub.connection_already_joined_another_room");

        await using var lease = await roomLock.AcquireAsync(initial.Id, Context.ConnectionAborted);
        var room = await rooms.GetByIdAsync(initial.Id, Context.ConnectionAborted);
        if (room is null) throw new HubException("room.not_found");
        var member = room.Members.SingleOrDefault(candidate => candidate.IdentityId == identity.Id);
        if (member is null) throw new HubException("room.membership_required");

        room.AddConnection(member.MemberId, Context.ConnectionId);
        await rooms.SaveAsync(room, Context.ConnectionAborted);
        await cleanup.RemoveAsync(room.Id, Context.ConnectionAborted);

        Context.Items[RoomIdItem] = room.Id;
        Context.Items[MemberIdItem] = member.MemberId;
        await Groups.AddToGroupAsync(Context.ConnectionId, $"room:{room.Id}", Context.ConnectionAborted);
        await Groups.AddToGroupAsync(Context.ConnectionId, $"member:{member.MemberId}", Context.ConnectionAborted);
        await Clients.Group($"room:{room.Id}").SendAsync("RoomChanged", cancellationToken: Context.ConnectionAborted);
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        if (Context.Items.TryGetValue(RoomIdItem, out var roomValue) && roomValue is string roomId
            && Context.Items.TryGetValue(MemberIdItem, out var memberValue) && memberValue is string memberId)
        {
            try
            {
                await using var lease = await roomLock.AcquireAsync(roomId, CancellationToken.None);
                var room = await rooms.GetByIdAsync(roomId, CancellationToken.None);
                if (room is not null)
                {
                    room.RemoveConnection(memberId, Context.ConnectionId);
                    await rooms.SaveAsync(room, CancellationToken.None);
                    if (room.Members.All(member => !member.IsConnected))
                        await cleanup.ScheduleAsync(room.Id, DateTimeOffset.UtcNow.AddMinutes(1), CancellationToken.None);
                    else
                        await cleanup.RemoveAsync(room.Id, CancellationToken.None);
                    await Clients.Group($"room:{roomId}").SendAsync("RoomChanged");
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to persist SignalR disconnect for room {RoomId}, member {MemberId}, connection {ConnectionId}",
                    roomId, memberId, Context.ConnectionId);
            }
        }
        await base.OnDisconnectedAsync(exception);
    }
}
