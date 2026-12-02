using System.ComponentModel.DataAnnotations;
using Aiursoft.AiurProtocol.Models;

namespace Aiursoft.EmployeeCenter.SDK.Models;

public sealed class CustomerDto
{
    public int Id { get; set; }
    public int? CompanyEntityId { get; set; }
    public string? CompanyEntityName { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? JobTitle { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? Address { get; set; }
    public string? WeChatId { get; set; }
    public string? Remark { get; set; }
    public DateTime CreationTime { get; set; }
    public DateTime UpdateTime { get; set; }
}

public sealed class CustomerListResponse : AiurResponse
{
    public List<CustomerDto> Customers { get; set; } = [];
}

public sealed class CustomerDetailResponse : AiurResponse
{
    public CustomerDto Customer { get; set; } = new();
}

public sealed class SaveCustomerRequest
{
    public int? CompanyEntityId { get; set; }

    [Required]
    [MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    [MaxLength(100)]
    public string? JobTitle { get; set; }

    [EmailAddress]
    [MaxLength(100)]
    public string? Email { get; set; }

    [MaxLength(50)]
    public string? Phone { get; set; }

    [MaxLength(500)]
    public string? Address { get; set; }

    [MaxLength(100)]
    public string? WeChatId { get; set; }

    public string? Remark { get; set; }
}

public sealed class MarketChannelDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string ManagerId { get; set; } = string.Empty;
    public string? ManagerDisplayName { get; set; }
    public string TargetAudience { get; set; } = string.Empty;
    public string? Description { get; set; }
    public DateTime CreationTime { get; set; }
    public DateTime UpdateTime { get; set; }
}

public sealed class MarketChannelListResponse : AiurResponse
{
    public List<MarketChannelDto> MarketChannels { get; set; } = [];
}

public sealed class MarketChannelDetailResponse : AiurResponse
{
    public MarketChannelDto MarketChannel { get; set; } = new();
}

public sealed class SaveMarketChannelRequest
{
    [Required]
    [MaxLength(200)]
    public string Name { get; set; } = string.Empty;

    [Required]
    [MaxLength(255)]
    public string ManagerId { get; set; } = string.Empty;

    [Required]
    [MaxLength(200)]
    public string TargetAudience { get; set; } = string.Empty;

    public string? Description { get; set; }
}
