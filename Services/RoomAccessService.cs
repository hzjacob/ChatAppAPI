using ChatAppTest.Models;
using static Postgrest.Constants;

namespace ChatAppTest.Services;

// Room checks that need the database (group membership).
// Public and private rooms are still checked by the static RoomAccess helper, without a query.
public class RoomAccessService
{
    private readonly Supabase.Client _supabase;

    public RoomAccessService(Supabase.Client supabase)
    {
        _supabase = supabase;
    }

    // Allowed: may the user read/write this room?
    // OtherUserId: the other person in a private room, otherwise 0.
    public async Task<(bool Allowed, long OtherUserId)> CheckAsync(string? roomId, int userId)
    {
        if (RoomAccess.CanAccessRoom(roomId, userId, out var otherUserId))
            return (true, otherUserId);

        if (RoomAccess.TryParseGroupRoom(roomId, out var groupId))
            return (await IsMemberAsync(groupId, userId), 0);

        return (false, 0);
    }

    public async Task<bool> IsMemberAsync(long groupId, int userId)
    {
        var result = await _supabase.From<RoomMember>()
            .Filter("room_id", Operator.Equals, groupId.ToString())
            .Filter("user_id", Operator.Equals, userId.ToString())
            .Get();
        return result.Models.Count > 0;
    }

    public async Task<List<long>> GetGroupIdsAsync(int userId)
    {
        var result = await _supabase.From<RoomMember>()
            .Filter("user_id", Operator.Equals, userId.ToString())
            .Get();
        return result.Models.Select(m => m.RoomId).Distinct().ToList();
    }
}
