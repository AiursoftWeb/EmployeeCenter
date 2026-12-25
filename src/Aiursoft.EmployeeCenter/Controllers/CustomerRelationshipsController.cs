using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.CustomerRelationshipViewModels;
using Aiursoft.EmployeeCenter.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

using Microsoft.Extensions.Localization;

namespace Aiursoft.EmployeeCenter.Controllers;

[Authorize]
public class CustomerRelationshipsController(
    EmployeeCenterDbContext dbContext,
    IStringLocalizer<CustomerRelationshipsController> localizer) : Controller
{
    [HttpGet]
    public IActionResult Index(string? keyword, int? companyEntityId, int page = 1)
        => Redirect(Url.CompanyContactHub(tab: "contacts", keyword: keyword, companyEntityId: companyEntityId, page: page));

    [HttpGet]
    public async Task<IActionResult> Details(int id)
    {
        var relationship = await dbContext.CustomerRelationships
            .Include(t => t.CompanyEntity)
            .FirstOrDefaultAsync(t => t.Id == id);
        if (relationship == null) return NotFound();

        var model = new EditorViewModel
        {
            Id = relationship.Id,
            CompanyEntityId = relationship.CompanyEntityId,
            Name = relationship.Name,
            JobTitle = relationship.JobTitle,
            Email = relationship.Email,
            Phone = relationship.Phone,
            Address = relationship.Address,
            WeChatId = relationship.WeChatId,
            Remark = relationship.Remark,
            AvailableCompanyEntities = [], // Not needed for details view
            PageTitle = localizer["Customer Relationship Details"]
        };
        return this.StackView(model);
    }

    [HttpGet]
    [Authorize(Policy = AppPermissionNames.CanManageCustomerRelationships)]
    public IActionResult Manage(string? keyword, int? companyEntityId, int page = 1)
        => Redirect(Url.CompanyContactHub(tab: "contacts", keyword: keyword, companyEntityId: companyEntityId, page: page));

    [HttpGet]
    [Authorize(Policy = AppPermissionNames.CanManageCustomerRelationships)]
    public async Task<IActionResult> Create(int? companyEntityId, bool returnToCompany = false)
    {
        if (companyEntityId.HasValue && !await dbContext.CompanyEntities.AnyAsync(c => c.Id == companyEntityId)) return NotFound();
        var model = new EditorViewModel
        {
            CompanyEntityId = companyEntityId,
            ReturnToCompany = returnToCompany,
            AvailableCompanyEntities = await GetCompanyEntities(),
            PageTitle = localizer["Create Customer Relationship"]
        };
        return this.StackView(model, "Editor");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanManageCustomerRelationships)]
    public async Task<IActionResult> Create(EditorViewModel model)
    {
        if (model.CompanyEntityId.HasValue && !await dbContext.CompanyEntities.AnyAsync(c => c.Id == model.CompanyEntityId))
            ModelState.AddModelError(nameof(model.CompanyEntityId), "Select an existing company.");
        if (!ModelState.IsValid)
        {
            model.PageTitle = localizer["Create Customer Relationship"];
            model.AvailableCompanyEntities = await GetCompanyEntities();
            return this.StackView(model, "Editor");
        }

        var relationship = new CustomerRelationship
        {
            CompanyEntityId = model.CompanyEntityId,
            Name = model.Name,
            JobTitle = model.JobTitle,
            Email = model.Email,
            Phone = model.Phone,
            Address = model.Address,
            WeChatId = model.WeChatId,
            Remark = model.Remark, // Markdown
            CreationTime = DateTime.UtcNow,
            UpdateTime = DateTime.UtcNow
        };

        dbContext.CustomerRelationships.Add(relationship);
        await dbContext.SaveChangesAsync();

        return ContactDestination(model.CompanyEntityId, model.ReturnToCompany);
    }

    [HttpGet]
    [Authorize(Policy = AppPermissionNames.CanManageCustomerRelationships)]
    public async Task<IActionResult> Edit(int id, bool returnToCompany = false)
    {
        var relationship = await dbContext.CustomerRelationships.FindAsync(id);
        if (relationship == null) return NotFound();

        var model = new EditorViewModel
        {
            Id = relationship.Id,
            ReturnToCompany = returnToCompany,
            CompanyEntityId = relationship.CompanyEntityId,
            Name = relationship.Name,
            JobTitle = relationship.JobTitle,
            Email = relationship.Email,
            Phone = relationship.Phone,
            Address = relationship.Address,
            WeChatId = relationship.WeChatId,
            Remark = relationship.Remark,
            AvailableCompanyEntities = await GetCompanyEntities(),
            PageTitle = localizer["Edit Customer Relationship"]
        };
        return this.StackView(model, "Editor");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanManageCustomerRelationships)]
    public async Task<IActionResult> Edit(EditorViewModel model)
    {
        if (model.CompanyEntityId.HasValue && !await dbContext.CompanyEntities.AnyAsync(c => c.Id == model.CompanyEntityId))
            ModelState.AddModelError(nameof(model.CompanyEntityId), "Select an existing company.");
        if (!ModelState.IsValid)
        {
            model.PageTitle = localizer["Edit Customer Relationship"];
            model.AvailableCompanyEntities = await GetCompanyEntities();
            return this.StackView(model, "Editor");
        }

        var relationship = await dbContext.CustomerRelationships.FindAsync(model.Id);
        if (relationship == null) return NotFound();

        relationship.CompanyEntityId = model.CompanyEntityId;
        relationship.Name = model.Name;
        relationship.JobTitle = model.JobTitle;
        relationship.Email = model.Email;
        relationship.Phone = model.Phone;
        relationship.Address = model.Address;
        relationship.WeChatId = model.WeChatId;
        relationship.Remark = model.Remark;
        relationship.UpdateTime = DateTime.UtcNow;

        await dbContext.SaveChangesAsync();

        return ContactDestination(model.CompanyEntityId, model.ReturnToCompany);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanManageCustomerRelationships)]
    public async Task<IActionResult> Delete(int id, bool returnToCompany = false)
    {
        var relationship = await dbContext.CustomerRelationships.FindAsync(id);
        if (relationship == null) return NotFound();

        dbContext.CustomerRelationships.Remove(relationship);
        await dbContext.SaveChangesAsync();
        return ContactDestination(relationship.CompanyEntityId, returnToCompany);
    }

    private IActionResult ContactDestination(int? companyEntityId, bool returnToCompany)
        => returnToCompany && companyEntityId.HasValue
            ? RedirectToAction("Details", "CompanyEntity", new { id = companyEntityId })
            : Redirect(Url.CompanyContactHub(tab: "contacts", companyEntityId: companyEntityId));

    private async Task<IEnumerable<SelectListItem>> GetCompanyEntities()
    {
        var entities = await dbContext.CompanyEntities
            .OrderBy(c => c.CompanyName)
            .Select(c => new SelectListItem
            {
                Value = c.Id.ToString(),
                Text = c.CompanyName
            })
            .ToListAsync();
        return entities;
    }
}
