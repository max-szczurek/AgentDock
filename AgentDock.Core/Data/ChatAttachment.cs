namespace AgentDock.Core.Data;

public sealed class ChatAttachment
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid ConversationId { get; set; }
    public Guid? TurnId { get; set; }
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public long Size { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public bool Deleted { get; set; }
    public bool Purged { get; set; }
}
