using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Localization;
using Aiursoft.EmployeeCenter.Models.ReceiptViewModels;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Currencies;
using Aiursoft.EmployeeCenter.Services.Receipts;
using Aiursoft.UiStack.Navigation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers;

[Authorize]
public class ReceiptsController(EmployeeCenterDbContext dbContext, UserManager<User> userManager, IAuthorizationService authorizationService, ReceiptService receiptService, CurrencyService currencyService, FinanceUiLocalizer financeUiLocalizer) : Controller
{
	[HttpGet]
	[Authorize(Policy = "CanViewReceipts")]
	[RenderInNavBar(NavGroupName = "Administration", NavGroupOrder = 3, CascadedLinksGroupName = "Project Billing", CascadedLinksIcon = "file-text", CascadedLinksOrder = 3, LinkText = "Customer Receipts", LinkOrder = 4)]
	[FinancePageTitle("Customer Receipts")]
	public async Task<IActionResult> Index()
	{
		List<Receipt> receipts = await (from item in dbContext.Receipts.AsNoTracking().Include((Receipt item) => item.CompanyEntity).Include((Receipt item) => item.Customer)
				.Include((Receipt item) => item.FinanceAccount)
				.Include((Receipt item) => item.Allocations)
			orderby item.ReceivedAt descending
			select item).ToListAsync();
		return this.StackView(new ReceiptIndexViewModel
		{
			Receipts = receipts
		});
	}

	[HttpGet]
	[Authorize(Policy = "CanManageReceipts")]
	[FinancePageTitle("Register Customer Receipt")]
	public async Task<IActionResult> Create()
	{
		ReceiptEditorViewModel model = new ReceiptEditorViewModel();
		await PopulateEditorAsync(model);
		return this.StackView(model);
	}

	[HttpPost]
	[ValidateAntiForgeryToken]
	[Authorize(Policy = "CanManageReceipts")]
	[FinancePageTitle("Register Customer Receipt")]
	public async Task<IActionResult> Create(ReceiptEditorViewModel model)
	{
		if (!base.ModelState.IsValid)
		{
			await PopulateEditorAsync(model);
			return this.StackView(model);
		}
		User? user = await userManager.GetUserAsync(base.User);
		if (user == null)
		{
			return Unauthorized();
		}
		try
		{
			return RedirectToAction("Details", new
			{
				id = (await receiptService.CreateDraftAsync(model.CompanyEntityId, model.CustomerId, model.FinanceAccountId, model.Amount, model.Currency, model.ReceivedAt, model.BankReference, model.Description, model.LedgerTransactionId, user)).Id
			});
		}
		catch (Exception ex) when (((ex is InvalidOperationException || ex is DbUpdateException) ? 1 : 0) != 0)
		{
			base.ModelState.AddModelError(string.Empty, financeUiLocalizer.Text(ex.Message));
			await PopulateEditorAsync(model);
			return this.StackView(model);
		}
	}

	[HttpGet]
	[Authorize(Policy = "CanViewReceipts")]
	public async Task<IActionResult> Details(Guid id)
	{
		Receipt? receipt = await dbContext.Receipts.AsNoTracking().Include((Receipt item) => item.CompanyEntity).Include((Receipt item) => item.Customer)
			.Include((Receipt item) => item.FinanceAccount)
			.Include((Receipt item) => item.LedgerTransaction)
			.Include((Receipt item) => item.Allocations)
			.ThenInclude((ReceiptAllocation allocation) => allocation.Receivable)
			.ThenInclude((Receivable? receivable) => receivable!.SalesInvoice)
			.SingleOrDefaultAsync((Receipt item) => item.Id == id);
		if (receipt == null)
		{
			return NotFound();
		}
		decimal allocated = receipt.Allocations.Where((ReceiptAllocation item) => item.Status == ReceiptAllocationStatus.Active).Sum((ReceiptAllocation item) => item.Amount);
		bool canAllocate = await HasPermissionAsync("CanAllocateReceipts");
		bool canManageLedger = await HasPermissionAsync("CanManageLedger");
		var openReceivables = !canAllocate ? [] : await (from item in dbContext.Receivables.AsNoTracking().Include(item => item.SalesInvoice).Include(item => item.Project).Include(item => item.Customer)
			where item.Currency == receipt.Currency && item.SalesInvoice!.SellerCompanyEntityId == receipt.CompanyEntityId && item.Status != ReceivableStatus.Cancelled && item.Status != ReceivableStatus.Settled && (!receipt.CustomerId.HasValue || item.CustomerId == receipt.CustomerId)
			orderby item.DueDate select item).ToListAsync();
		var sourceAccounts = await (from item in dbContext.FinanceAccounts.AsNoTracking()
			where canManageLedger && item.CompanyEntityId == receipt.CompanyEntityId && !item.IsArchived && item.Currency == receipt.Currency && item.Id != receipt.FinanceAccountId && (item.AccountType == FinanceAccountType.Income || item.AccountType == FinanceAccountType.Asset)
			orderby item.AccountName select item).ToListAsync();
		return this.StackView(new ReceiptDetailsViewModel
		{
			Receipt = receipt, AllocatedAmount = allocated, CanConfirm = await HasPermissionAsync("CanConfirmReceipts"),
			CanAllocate = canAllocate, CanManageLedger = canManageLedger, OpenReceivables = openReceivables,
			SourceAccounts = sourceAccounts, PageTitle = receipt.ReceiptNo
		});
	}

	[HttpPost]
	[ValidateAntiForgeryToken]
	[Authorize(Policy = "CanConfirmReceipts")]
	public async Task<IActionResult> Confirm(Guid id, long version)
	{
		User? user = await userManager.GetUserAsync(base.User);
		if (user == null)
		{
			return Unauthorized();
		}
		try
		{
			await receiptService.ConfirmAsync(id, version, user);
			return RedirectToAction("Details", new { id });
		}
		catch (KeyNotFoundException)
		{
			return NotFound();
		}
		catch (DbUpdateConcurrencyException)
		{
			return Conflict(financeUiLocalizer.Text("The receipt changed concurrently."));
		}
		catch (InvalidOperationException ex3)
		{
			return Error(id, ex3.Message);
		}
	}

	[HttpPost]
	[ValidateAntiForgeryToken]
	[Authorize(Policy = "CanManageLedger")]
	public async Task<IActionResult> CreateLedgerTransaction(Guid id, int sourceAccountId)
	{
		User? user = await userManager.GetUserAsync(base.User);
		if (user == null)
		{
			return Unauthorized();
		}
		try
		{
			await receiptService.CreateAndLinkLedgerTransactionAsync(id, sourceAccountId, user);
			return RedirectToAction("Details", new { id });
		}
		catch (KeyNotFoundException)
		{
			return NotFound();
		}
		catch (DbUpdateConcurrencyException)
		{
			base.TempData["ReceiptError"] = "The receipt Ledger posting changed concurrently. Refresh the receipt and try again.";
			return Conflict(financeUiLocalizer.Text("The receipt Ledger posting changed concurrently. Refresh the receipt and try again."));
		}
		catch (Exception ex3) when (((ex3 is InvalidOperationException || ex3 is DbUpdateException) ? 1 : 0) != 0)
		{
			return Error(id, ex3.Message);
		}
	}

	[HttpPost]
	[ValidateAntiForgeryToken]
	[Authorize(Policy = "CanAllocateReceipts")]
	public async Task<IActionResult> Allocate(Guid id, ReceiptAllocationViewModel model)
	{
		if (!base.ModelState.IsValid)
		{
			return Error(id, financeUiLocalizer.Text("Enter a valid allocation."));
		}
		User? user = await userManager.GetUserAsync(base.User);
		if (user == null)
		{
			return Unauthorized();
		}
		try
		{
			await receiptService.AllocateAsync(id, model.ReceivableId, model.Amount, user);
			return RedirectToAction("Details", new { id });
		}
		catch (KeyNotFoundException)
		{
			return NotFound();
		}
		catch (DbUpdateConcurrencyException)
		{
			return Conflict(financeUiLocalizer.Text("Receipt or receivable balances changed concurrently."));
		}
		catch (Exception ex3) when (((ex3 is InvalidOperationException || ex3 is DbUpdateException) ? 1 : 0) != 0)
		{
			return Error(id, ex3.Message);
		}
	}

	[HttpPost]
	[ValidateAntiForgeryToken]
	[Authorize(Policy = "CanAllocateReceipts")]
	public async Task<IActionResult> CancelAllocation(Guid id, long allocationId)
	{
		User? user = await userManager.GetUserAsync(base.User);
		if (user == null)
		{
			return Unauthorized();
		}
		try
		{
			await receiptService.CancelAllocationAsync(id, allocationId, user);
			return RedirectToAction("Details", new { id });
		}
		catch (KeyNotFoundException)
		{
			return NotFound();
		}
		catch (DbUpdateConcurrencyException)
		{
			return Conflict(financeUiLocalizer.Text("Receipt or receivable balances changed concurrently."));
		}
		catch (Exception ex3) when (((ex3 is InvalidOperationException || ex3 is DbUpdateException) ? 1 : 0) != 0)
		{
			return Error(id, ex3.Message);
		}
	}

	private async Task PopulateEditorAsync(ReceiptEditorViewModel model)
	{
		model.Companies = await (from item in dbContext.CompanyEntities.AsNoTracking()
			where item.IsActive && item.CanOwnProjects
			orderby item.CompanyName
			select item).ToListAsync();
		model.Customers = await (from item in dbContext.Customers.AsNoTracking().Include((Customer item) => item.CompanyEntity)
			where item.IsActive && item.CompanyEntity != null && item.CompanyEntity.IsActive && item.CompanyEntity.CanBeCustomer
			orderby item.CompanyEntity!.CompanyName
			select item).ToListAsync();
		model.Accounts = await (from item in dbContext.FinanceAccounts.AsNoTracking()
			where !item.IsArchived && (int)item.AccountType == 0
			orderby item.AccountName
			select item).ToListAsync();
		model.Transactions = await (from item in dbContext.Transactions.AsNoTracking().Include((Transaction item) => item.DestinationAccount)
			where !dbContext.Receipts.Any((Receipt receipt) => receipt.LedgerTransactionId == (int?)item.Id)
			orderby item.TransactionTime descending
			select item).Take(200).ToListAsync();
		model.CurrencyOptions = await currencyService.GetOptionsAsync();
	}

	private async Task<bool> HasPermissionAsync(string permission)
	{
		return (await authorizationService.AuthorizeAsync(base.User, permission)).Succeeded;
	}

	private IActionResult Error(Guid id, string message)
	{
		base.TempData["ReceiptError"] = message;
		return RedirectToAction("Details", new { id });
	}
}
