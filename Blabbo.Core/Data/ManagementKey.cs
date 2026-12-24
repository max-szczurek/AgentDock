using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;

namespace Blabbo.Core.Data;

[Table("ManagementKey")]
public sealed class ManagementKey
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Guid AccountId { get; init; }
    [MaxLength(450)] public required string OwnerUserId { get; init; }
    [MaxLength(80)] public required string Label { get; init; }
    [JsonIgnore, Column(TypeName = "binary(32)")] public required byte[] Digest { get; init; }
    [Column(TypeName = "char(6)")] public required string Suffix { get; init; }
    public DateTime CreatedUtc { get; init; }
    public DateTime? ExpiresUtc { get; init; }
    public DateTime? LastUsedUtc { get; set; }
    [ConcurrencyCheck] public DateTime? RevokedUtc { get; set; }
}

[Table("ManagementEvent")]
public sealed class ManagementEvent
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required Guid AccountId { get; init; }
    [MaxLength(450)] public required string ActorId { get; init; }
    [MaxLength(64)] public required string Operation { get; init; }
    public Guid? RequestId { get; init; }
    [Column(TypeName = "binary(32)")] public byte[]? RequestHash { get; init; }
    [Column(TypeName = "varchar(100)")] public string? ResultTag { get; init; }
    public required Guid ResourceId { get; init; }
    public DateTime CreatedUtc { get; init; }
}
