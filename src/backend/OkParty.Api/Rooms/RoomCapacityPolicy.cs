using OkParty.Api.Billing;

namespace OkParty.Api.Rooms;

/// <summary>Single policy for translating account entitlements into room capacity.</summary>
public static class RoomCapacityPolicy
{
    public static int GetPlayerLimit(EntitlementSnapshot? snapshot)
    {
        if (snapshot is null) return 6;
        return snapshot.Entitlements.TryGetValue("room.max_players", out var value) && value.TryGetInt32(out var limit)
            ? Math.Clamp(limit, 1, 99)
            : 6;
    }
}
