using System.Security.Claims;
using ChatAppTest.Models;
using static ChatAppTest.Services.RoomAccess;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Postgrest;
using Postgrest.Interfaces;
using static Postgrest.Constants;
using ChatAppTest.Services;
namespace ChatAppTest.Controllers
{
    [Authorize]
    [ApiController]
    [Route("api/[controller]")]
    public class MessageController : ControllerBase
    {
        private const int MaxPageSize = 100;

        private readonly Supabase.Client _supabase;
        private readonly WebhookQueue _webhookQueue;
        private readonly RoomAccessService _rooms;

        public MessageController(Supabase.Client supabase, WebhookQueue webhookQueue, RoomAccessService rooms)
        {
            _supabase = supabase;
            _webhookQueue = webhookQueue;
            _rooms = rooms;
        }

        // The user ID and username come from the signed JWT, never from the request,
        // so a client cannot pretend to be someone else.
        private bool TryGetCurrentUser(out int userId, out string username)
        {
            username = User.FindFirst(ClaimTypes.Name)?.Value ?? string.Empty;
            var idClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            return int.TryParse(idClaim, out userId) && username.Length > 0;
        }

        // Narrows the query to the public room plus rooms that LOOK like the user's private rooms.
        // LIKE can over-match ("private-2-%" also matches "private-27-28"), so results must
        // always go through OnlyAccessible() as well.
        // groupRooms: the "group-{id}" rooms the user is a member of.
        private static List<IPostgrestQueryFilter> VisibleRoomsFilter(int userId, IReadOnlyCollection<string> groupRooms)
        {
            var filters = new List<IPostgrestQueryFilter>
            {
                new QueryFilter("room_id", Operator.Equals, PublicRoomId),
                new QueryFilter("room_id", Operator.Like, $"private-{userId}-%"),
                new QueryFilter("room_id", Operator.Like, $"private-%-{userId}")
            };
            if (groupRooms.Count > 0)
                filters.Add(new QueryFilter("room_id", Operator.In, groupRooms.Cast<object>().ToList()));
            return filters;
        }

        private async Task<HashSet<string>> GetGroupRoomsAsync(int userId) =>
            (await _rooms.GetGroupIdsAsync(userId)).Select(GroupRoomId).ToHashSet();

        // Exact access check on every row, so a LIKE over-match never leaks someone else's chat.
        private static IEnumerable<MessageDTO> OnlyAccessible(IEnumerable<Message> messages, int userId, HashSet<string> groupRooms) =>
            messages.Where(m => CanAccessRoom(m.RoomId, userId, out _)
                             || (m.RoomId is not null && groupRooms.Contains(m.RoomId)))
                    .Select(ToDto);

        private static MessageDTO ToDto(Message m) => new()
        {
            Id = m.Id,
            Username = m.Username,
            Content = m.Content,
            CreatedAt = m.CreatedAt,
            SendTo = m.SendTo,
            RoomId = m.RoomId,
            SenderId = m.SenderId
        };

        [HttpGet]
        public async Task<IActionResult> GetMessages()
        {
            if (!TryGetCurrentUser(out var userId, out _))
                return Unauthorized();

            try
            {
                var groupRooms = await GetGroupRoomsAsync(userId);
                var result = await _supabase.From<Message>()
                    .Or(VisibleRoomsFilter(userId, groupRooms))
                    .Get();
                return Ok(OnlyAccessible(result.Models, userId, groupRooms).ToList());
            }
            catch (Exception ex)
            {
                return StatusCode(500, $"Error fetching messages: {ex.Message}");
            }
        }

        [HttpPost]
        public async Task<IActionResult> SendMessage([FromBody] MessageDTO message)
        {
            if (!TryGetCurrentUser(out var userId, out var username))
                return Unauthorized();

            if (string.IsNullOrWhiteSpace(message.Content))
                return BadRequest("Message content is required.");

            var (allowed, otherUserId) = await _rooms.CheckAsync(message.RoomId, userId);
            if (!allowed)
                return Forbid();

            try
            {
                var insertMessage = new Message
                {
                    Username = username,          // from JWT
                    SenderId = userId,            // from JWT
                    SendTo = otherUserId,         // derived from the room, not trusted from the client
                    RoomId = message.RoomId,
                    Content = message.Content,
                    CreatedAt = DateTime.UtcNow
                };
                var inserted = await _supabase.From<Message>().Insert(insertMessage);
                var saved = inserted.Models.FirstOrDefault() ?? insertMessage;

                _webhookQueue.TryEnqueue(new OutgoingEvent(saved.Id, saved.RoomId!, saved.Username, saved.SenderId, saved.Content, saved.CreatedAt));


                return Ok(new { success = true });
            }
            catch (Exception ex)
            {
                return StatusCode(500, $"Error sending message: {ex.Message}");
            }
        }

        [HttpGet("search")]
        public async Task<IActionResult> SearchMessages(string query)
        {
            if (!TryGetCurrentUser(out var userId, out _))
                return Unauthorized();

            try
            {
                var groupRooms = await GetGroupRoomsAsync(userId);
                var result = await _supabase.From<Message>()
                    .Filter("content", Operator.ILike, $"%{query}%")
                    .Or(VisibleRoomsFilter(userId, groupRooms))
                    .Get();
                return Ok(OnlyAccessible(result.Models, userId, groupRooms).ToList());
            }
            catch (Exception ex)
            {
                return StatusCode(500, $"Error searching messages: {ex.Message}");
            }
        }

        [HttpDelete]
        public async Task<IActionResult> DeleteMessage(long id)
        {
            if (!TryGetCurrentUser(out var userId, out _))
                return Unauthorized();

            try
            {
                var existing = await _supabase.From<Message>()
                    .Filter("id", Operator.Equals, id.ToString())
                    .Single();

                if (existing == null)
                    return NotFound();

                // Only the sender may delete their own message.
                if (existing.SenderId != userId)
                    return Forbid();

                await _supabase.From<Message>()
                    .Filter("id", Operator.Equals, id.ToString())
                    .Filter("sender_id", Operator.Equals, userId.ToString())
                    .Delete();
                return Ok($"Message with ID {id} deleted.");
            }
            catch (Exception ex)
            {
                return StatusCode(500, $"Error deleting message: {ex.Message}");
            }
        }

        [HttpGet("paged")]
        public async Task<IActionResult> GetPagedMessages([FromQuery] int currentOffset, [FromQuery] int messagePageSize, [FromQuery] string roomId)
        {
            if (!TryGetCurrentUser(out var userId, out _))
                return Unauthorized();

            if (!(await _rooms.CheckAsync(roomId, userId)).Allowed)
                return Forbid();

            if (currentOffset < 0 || messagePageSize < 1 || messagePageSize > MaxPageSize)
                return BadRequest($"Offset must be >= 0 and page size between 1 and {MaxPageSize}.");

            try
            {
                var response = await _supabase
                    .From<Message>()
                    .Order("created_at", Ordering.Descending)
                    .Filter("room_id", Operator.Equals, roomId)
                    .Range(currentOffset, currentOffset + messagePageSize - 1)
                    .Get();

                if (response.ResponseMessage?.IsSuccessStatusCode == true)
                    return Ok(response.Models.Select(ToDto).ToList());

                return BadRequest("Could not fetch messages from Supabase.");
            }
            catch (Exception ex)
            {
                return StatusCode(500, $"Internal Server Error: {ex.Message}");
            }
        }

        [HttpGet("room/{roomId}")]
        public async Task<IActionResult> GetMessagesByRoomId(string roomId)
        {
            if (!TryGetCurrentUser(out var userId, out _))
                return Unauthorized();

            if (!(await _rooms.CheckAsync(roomId, userId)).Allowed)
                return Forbid();

            try
            {
                var result = await _supabase.From<Message>()
                    .Filter("room_id", Operator.Equals, roomId)
                    .Get();
                return Ok(result.Models.Select(ToDto).ToList());
            }
            catch (Exception ex)
            {
                return StatusCode(500, $"Error fetching messages by room ID: {ex.Message}");
            }
        }
    }
}
