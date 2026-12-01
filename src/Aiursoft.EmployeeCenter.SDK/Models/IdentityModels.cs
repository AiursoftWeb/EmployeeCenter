using Aiursoft.AiurProtocol.Models;

namespace Aiursoft.EmployeeCenter.SDK.Models;

public sealed class ApiKeySummaryDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Prefix { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime ExpirationTime { get; set; }
    public DateTime? LastUsedAt { get; set; }
    public long TotalUses { get; set; }
}

public sealed class WhoAmIResponse : AiurResponse
{
    public string UserId { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string? Title { get; set; }
    public string? JobLevel { get; set; }
    public string? LegalName { get; set; }
    public string AvatarRelativePath { get; set; } = string.Empty;
    public string AvatarUrl { get; set; } = string.Empty;
    public List<string> Roles { get; set; } = [];
    public List<string> Permissions { get; set; } = [];
    public ApiKeySummaryDto? ApiKey { get; set; }
}
