using System.ComponentModel.DataAnnotations;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.UiStack.Layout;

namespace Aiursoft.EmployeeCenter.Models.AssetsViewModels;

public class EditAssetViewModel : UiStackLayoutViewModel
{
    public EditAssetViewModel()
    {
        PageTitle = "Edit Asset";
    }

    [Required(ErrorMessage = "The {0} is required.")]
    [Display(Name = "Id")]
    public Guid Id { get; set; }

    [Required(ErrorMessage = "The {0} is required.")]
    [Display(Name = "Asset Tag")]
    [MaxLength(50, ErrorMessage = "The {0} cannot exceed {1} characters.")]
    public string AssetTag { get; set; } = string.Empty;

    [Display(Name = "Serial Number")]
    [MaxLength(100, ErrorMessage = "The {0} cannot exceed {1} characters.")]
    public string? SerialNumber { get; set; }

    [Required(ErrorMessage = "The {0} is required.")]
    [Display(Name = "Model")]
    public int ModelId { get; set; }

    [Required(ErrorMessage = "The {0} is required.")]
    [Display(Name = "Status")]
    public AssetStatus Status { get; set; }

    [Display(Name = "Assignee")]
    [MaxLength(255, ErrorMessage = "The {0} cannot exceed {1} characters.")]
    public string? AssigneeId { get; set; }

    [Display(Name = "Location")]
    public int? LocationId { get; set; }

    [Display(Name = "Belongs to Entity")]
    public int? CompanyEntityId { get; set; }

    [Display(Name = "Purchase Date")]
    public DateTime? PurchaseDate { get; set; }

    public string Currency { get; set; } = "CNY";
    public string? ProcurementSupplierName { get; set; }
    public bool IsProcurementAsset { get; set; }
    public List<AssetPurchaseInvoiceViewModel> SourceInvoices { get; set; } = new();

    [Display(Name = "Purchase Price")]
    [Range(typeof(decimal), "0", "999999999999999.99", ParseLimitsInInvariantCulture = true)]
    public decimal? PurchasePrice { get; set; }

    [Display(Name = "Vendor")]
    public int? VendorId { get; set; }

    [Display(Name = "Warranty Expire Date")]
    public DateTime? WarrantyExpireDate { get; set; }

    [Display(Name = "Invoice File")]
    [MaxLength(500, ErrorMessage = "The {0} cannot exceed {1} characters.")]
    public string? InvoiceFileUrl { get; set; }

    [Display(Name = "Is Reimbursed")]
    public bool IsReimbursed { get; set; }

    // Selection lists
    public List<AssetModel> AllModels { get; set; } = new();
    public List<Location> AllLocations { get; set; } = new();
    public List<CompanyEntity> AllCompanyEntities { get; set; } = new();
    public List<Vendor> AllVendors { get; set; } = new();
    public List<User> AllUsers { get; set; } = new();
}
