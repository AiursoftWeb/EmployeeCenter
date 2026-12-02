using System.ComponentModel.DataAnnotations;
using Aiursoft.AiurProtocol.Models;

namespace Aiursoft.EmployeeCenter.SDK.Models;

public sealed class SshKeyDto
{
    public int Id { get; set; }
    public string OwnerId { get; set; } = string.Empty;
    public string? OwnerDisplayName { get; set; }
    public string Name { get; set; } = string.Empty;
    public string PublicKey { get; set; } = string.Empty;
    public DateTime CreationTime { get; set; }
}

public sealed class SshKeyListResponse : AiurResponse
{
    public string TargetUserId { get; set; } = string.Empty;
    public string? TargetUserDisplayName { get; set; }
    public List<SshKeyDto> Keys { get; set; } = [];
}

public sealed class SshKeyDetailResponse : AiurResponse
{
    public SshKeyDto Key { get; set; } = new();
}

public sealed class CreateSshKeyRequest
{
    [MaxLength(255)]
    public string? TargetUserId { get; set; }

    [Required]
    [MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    [Required]
    [MaxLength(5000)]
    public string PublicKey { get; set; } = string.Empty;
}

public sealed class UpdateSshKeyRequest
{
    [Required]
    [MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    [Required]
    [MaxLength(5000)]
    public string PublicKey { get; set; } = string.Empty;
}
