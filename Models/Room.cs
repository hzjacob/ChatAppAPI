using Postgrest.Attributes;
using Postgrest.Models;

namespace ChatAppTest.Models;

// A group chat. Its messages use room_id "group-{Id}".
[Table("rooms")]
public class Room : BaseModel
{
    [PrimaryKey("id", false)]
    public long Id { get; set; }

    [Column("name")]
    public string Name { get; set; } = string.Empty;

    [Column("created_by")]
    public int CreatedBy { get; set; }

    [Column("created_at", ignoreOnInsert: true)]
    public DateTime CreatedAt { get; set; }
}

[Table("room_members")]
public class RoomMember : BaseModel
{
    [Column("room_id")]
    public long RoomId { get; set; }

    [Column("user_id")]
    public int UserId { get; set; }

    [Column("added_by")]
    public int? AddedBy { get; set; }

    [Column("joined_at", ignoreOnInsert: true)]
    public DateTime JoinedAt { get; set; }
}
