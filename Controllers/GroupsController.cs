using System.Security.Claims;
using ChatAppTest.Models;
using ChatAppTest.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using static Postgrest.Constants;
using DbUser = ChatAppTest.Models.User;

namespace ChatAppTest.Controllers
{
    // Group chats. A group's messages use room_id "group-{id}" with the normal /api/message endpoints.
    [Authorize]
    [ApiController]
    [Route("api/[controller]")]
    public class GroupsController : ControllerBase
    {
        private const int MaxNameLength = 60;
        private const int MaxMembers = 50;

        private readonly Supabase.Client _supabase;
        private readonly RoomAccessService _rooms;

        public GroupsController(Supabase.Client supabase, RoomAccessService rooms)
        {
            _supabase = supabase;
            _rooms = rooms;
        }

        private bool TryGetUserId(out int userId) =>
            int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out userId);

        // GET api/groups -> the groups I'm a member of, with their members
        [HttpGet]
        public async Task<IActionResult> GetMyGroups()
        {
            if (!TryGetUserId(out var userId))
                return Unauthorized();

            try
            {
                var groupIds = await _rooms.GetGroupIdsAsync(userId);
                return Ok(await BuildGroupsAsync(groupIds));
            }
            catch (Exception ex)
            {
                return StatusCode(500, $"Error loading groups: {ex.Message}");
            }
        }

        // POST api/groups  { name, memberIds? } -> creates the group; the creator is always a member
        [HttpPost]
        public async Task<IActionResult> Create([FromBody] CreateGroupRequest request)
        {
            if (!TryGetUserId(out var userId))
                return Unauthorized();

            var name = request.Name?.Trim();
            if (string.IsNullOrEmpty(name) || name.Length > MaxNameLength)
                return BadRequest($"Group name must be 1-{MaxNameLength} characters.");

            var memberIds = (request.MemberIds ?? new List<int>())
                .Where(id => id != userId)
                .Distinct()
                .ToList();
            if (memberIds.Count + 1 > MaxMembers)
                return BadRequest($"A group can have at most {MaxMembers} members.");

            try
            {
                if (memberIds.Count > 0 && (await LoadUsernamesAsync(memberIds)).Count != memberIds.Count)
                    return BadRequest("Some of those users don't exist.");

                var inserted = await _supabase.From<Room>().Insert(new Room { Name = name, CreatedBy = userId });
                var room = inserted.Models.FirstOrDefault()
                           ?? throw new InvalidOperationException("Supabase didn't return the new group.");

                var members = memberIds
                    .Prepend(userId)
                    .Select(id => new RoomMember { RoomId = room.Id, UserId = id, AddedBy = userId })
                    .ToList();
                await _supabase.From<RoomMember>().Insert(members);

                return Ok((await BuildGroupsAsync(new[] { room.Id })).Single());
            }
            catch (Exception ex)
            {
                return StatusCode(500, $"Error creating group: {ex.Message}");
            }
        }

        // POST api/groups/{groupId}/members  { userId } -> any member can add people (e.g. Hermes)
        [HttpPost("{groupId:long}/members")]
        public async Task<IActionResult> AddMember(long groupId, [FromBody] AddMemberRequest request)
        {
            if (!TryGetUserId(out var userId))
                return Unauthorized();

            try
            {
                if (!await _rooms.IsMemberAsync(groupId, userId))
                    return Forbid();

                if (await _rooms.IsMemberAsync(groupId, request.UserId))
                    return Conflict("That user is already in the group.");

                if ((await LoadUsernamesAsync(new[] { request.UserId })).Count == 0)
                    return BadRequest("That user doesn't exist.");

                var group = (await BuildGroupsAsync(new[] { groupId })).Single();
                if (group.Members.Count >= MaxMembers)
                    return BadRequest($"A group can have at most {MaxMembers} members.");

                await _supabase.From<RoomMember>().Insert(new RoomMember
                {
                    RoomId = groupId,
                    UserId = request.UserId,
                    AddedBy = userId
                });

                return Ok((await BuildGroupsAsync(new[] { groupId })).Single());
            }
            catch (Exception ex)
            {
                return StatusCode(500, $"Error adding member: {ex.Message}");
            }
        }

        // DELETE api/groups/{groupId}/members/{memberId}
        // Anyone can leave (memberId = yourself); only the group's creator can remove other people.
        [HttpDelete("{groupId:long}/members/{memberId:int}")]
        public async Task<IActionResult> RemoveMember(long groupId, int memberId)
        {
            if (!TryGetUserId(out var userId))
                return Unauthorized();

            try
            {
                var room = (await _supabase.From<Room>()
                    .Filter("id", Operator.Equals, groupId.ToString())
                    .Get()).Models.FirstOrDefault();
                if (room is null)
                    return NotFound();

                if (!await _rooms.IsMemberAsync(groupId, userId))
                    return Forbid();

                if (memberId != userId && room.CreatedBy != userId)
                    return Forbid();

                await _supabase.From<RoomMember>()
                    .Filter("room_id", Operator.Equals, groupId.ToString())
                    .Filter("user_id", Operator.Equals, memberId.ToString())
                    .Delete();

                return Ok(new { success = true });
            }
            catch (Exception ex)
            {
                return StatusCode(500, $"Error removing member: {ex.Message}");
            }
        }

        // ---------- helpers ----------

        private async Task<List<GroupDTO>> BuildGroupsAsync(IReadOnlyCollection<long> groupIds)
        {
            if (groupIds.Count == 0)
                return new List<GroupDTO>();

            var idList = groupIds.Select(id => (object)id.ToString()).ToList();

            var rooms = (await _supabase.From<Room>()
                .Filter("id", Operator.In, idList)
                .Get()).Models;

            var members = (await _supabase.From<RoomMember>()
                .Filter("room_id", Operator.In, idList)
                .Get()).Models;

            var usernames = await LoadUsernamesAsync(members.Select(m => m.UserId).Distinct().ToList());

            return rooms
                .OrderBy(r => r.Name)
                .Select(r => new GroupDTO
                {
                    Id = r.Id,
                    RoomId = RoomAccess.GroupRoomId(r.Id),
                    Name = r.Name,
                    CreatedBy = r.CreatedBy,
                    Members = members
                        .Where(m => m.RoomId == r.Id)
                        .Select(m => new GroupMemberDTO
                        {
                            UserId = m.UserId,
                            Username = usernames.GetValueOrDefault(m.UserId, "(deleted user)")
                        })
                        .OrderBy(m => m.Username)
                        .ToList()
                })
                .ToList();
        }

        // Only id + username, never password hashes or tokens.
        private async Task<Dictionary<int, string>> LoadUsernamesAsync(IReadOnlyCollection<int> userIds)
        {
            if (userIds.Count == 0)
                return new Dictionary<int, string>();

            var users = (await _supabase.From<DbUser>()
                .Select("id, username")
                .Filter("id", Operator.In, userIds.Select(id => (object)id.ToString()).ToList())
                .Get()).Models;

            return users.ToDictionary(u => u.Id, u => u.Username);
        }
    }
}
