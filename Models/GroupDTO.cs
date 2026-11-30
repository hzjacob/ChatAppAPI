namespace ChatAppTest.Models;

public class GroupDTO
{
    public long Id { get; set; }
    public string RoomId { get; set; } = string.Empty;   // "group-{Id}", use this for messages
    public string Name { get; set; } = string.Empty;
    public int CreatedBy { get; set; }
    public List<GroupMemberDTO> Members { get; set; } = new();
}

public class GroupMemberDTO
{
    public int UserId { get; set; }
    public string Username { get; set; } = string.Empty;
}

public record CreateGroupRequest(string Name, List<int>? MemberIds);

public record AddMemberRequest(int UserId);
