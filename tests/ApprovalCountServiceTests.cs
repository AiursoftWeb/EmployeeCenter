using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Services.Approvals;
using Aiursoft.EmployeeCenter.Services.Billing;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class ApprovalCountServiceTests
{
    private SqliteConnection _connection = null!;
    private SqliteContext _db = null!;
    private ApprovalCountService _service = null!;

    [TestInitialize]
    public async Task Initialize()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        await _connection.OpenAsync();
        _db = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        _db.Users.AddRange(
            User("actor"),
            User("other"),
            User("outsider"),
            User("report", "actor"),
            User("indirect-report", "report"));
        await _db.SaveChangesAsync();
        _service = new ApprovalCountService(_db, new ApprovalInboxService(_db));
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [TestMethod]
    public async Task SnapshotCountsOnlyCurrentlyActionableApprovals()
    {
        AddExpenseTask("actor", "other", ExpenseApprovalStepType.ProjectManager, ExpenseApprovalTaskStatus.Pending);
        AddExpenseTask(null, "other", ExpenseApprovalStepType.Finance, ExpenseApprovalTaskStatus.Pending);
        AddExpenseTask("actor", "other", ExpenseApprovalStepType.ProjectManager, ExpenseApprovalTaskStatus.Waiting);
        AddExpenseTask("outsider", "other", ExpenseApprovalStepType.ProjectManager, ExpenseApprovalTaskStatus.Pending);
        AddExpenseTask("actor", "actor", ExpenseApprovalStepType.ProjectManager, ExpenseApprovalTaskStatus.Pending);
        AddExpenseTask("actor", "other", ExpenseApprovalStepType.ProjectManager, ExpenseApprovalTaskStatus.Pending, payeeId: "actor");

        AddPurchaseOrderTask("actor", "other", PurchaseOrderApprovalStepType.ProjectManager, PurchaseOrderApprovalTaskStatus.Pending);
        AddPurchaseOrderTask(null, "other", PurchaseOrderApprovalStepType.Finance, PurchaseOrderApprovalTaskStatus.Pending);
        AddPurchaseOrderTask("actor", "actor", PurchaseOrderApprovalStepType.ProjectManager, PurchaseOrderApprovalTaskStatus.Pending);
        AddPurchaseOrderTask("actor", "other", PurchaseOrderApprovalStepType.ProjectManager, PurchaseOrderApprovalTaskStatus.Returned);

        AddPaymentTask("actor", "other", "other", PaymentApprovalStepType.ProjectManager, PaymentApprovalTaskStatus.Pending);
        AddPaymentTask(null, "other", "other", PaymentApprovalStepType.Finance, PaymentApprovalTaskStatus.Pending);
        AddPaymentTask("actor", "actor", "other", PaymentApprovalStepType.ProjectManager, PaymentApprovalTaskStatus.Pending);
        AddPaymentTask("actor", "other", "actor", PaymentApprovalStepType.ProjectManager, PaymentApprovalTaskStatus.Pending);
        AddPaymentTask("actor", "other", "other", PaymentApprovalStepType.ProjectManager, PaymentApprovalTaskStatus.Cancelled);

        _db.Requirements.AddRange(
            Requirement("other", RequirementStatus.PendingApproval),
            Requirement("actor", RequirementStatus.PendingApproval),
            Requirement("other", RequirementStatus.Approved));
        _db.LeaveApplications.AddRange(
            Leave("report", pending: true),
            Leave("indirect-report", pending: true),
            Leave("outsider", pending: true),
            Leave("actor", pending: true),
            Leave("report", pending: true, withdrawn: true),
            Leave("report", pending: false));
        _db.Reimbursements.AddRange(
            Reimbursement("other", ReimbursementStatus.Applying),
            Reimbursement("other", ReimbursementStatus.Acknowledged),
            Reimbursement("actor", ReimbursementStatus.Applying),
            Reimbursement("other", ReimbursementStatus.Rejected));
        await _db.SaveChangesAsync();

        var counts = await _service.GetSnapshotAsync("actor", new ApprovalAccess(
            CanApproveBilling: false,
            CanApproveExpenses: true,
            CanApprovePurchaseOrders: true,
            CanApprovePayments: true,
            CanExecutePayments: false,
            CanApproveRequirements: true,
            CanApproveAnyLeave: false,
            CanApproveLegacyReimbursements: true,
            LegacyReimbursementWritesEnabled: true));

        Assert.AreEqual(0, counts.Billing);
        Assert.AreEqual(2, counts.Expenses);
        Assert.AreEqual(2, counts.PurchaseOrders);
        Assert.AreEqual(0, counts.PurchaseOrderReturns);
        Assert.AreEqual(2, counts.Payments);
        Assert.AreEqual(2, counts.Requirements);
        Assert.AreEqual(2, counts.Leave);
        Assert.AreEqual(2, counts.LegacyReimbursements);
    }

    [TestMethod]
    public async Task SupplierInvoiceCountRequiresApPermissionAndExcludesRequester()
    {
        var payableOrder = AddPurchaseOrder("other", PurchaseOrderBusinessStatus.Accepted);
        var ownOrder = AddPurchaseOrder("actor", PurchaseOrderBusinessStatus.Accepted);
        payableOrder.TotalAmount = 500m;
        ownOrder.TotalAmount = 300m;
        _db.Payables.AddRange(
            new Payable { DeliveryAcceptance = new DeliveryAcceptance
                { AcceptanceNo = "DA-INVOICE-OTHER", PurchaseOrder = payableOrder, Status = DeliveryAcceptanceStatus.FinanceReview, Currency = "CNY" },
                BuyerCompanyEntity = payableOrder.BuyerCompanyEntity, Supplier = payableOrder.Supplier,
                Currency = "CNY", OriginalAmount = 500m },
            new Payable { DeliveryAcceptance = new DeliveryAcceptance
                { AcceptanceNo = "DA-INVOICE-OWN", PurchaseOrder = ownOrder, Status = DeliveryAcceptanceStatus.FinanceReview, Currency = "CNY" },
                BuyerCompanyEntity = ownOrder.BuyerCompanyEntity, Supplier = ownOrder.Supplier,
                Currency = "CNY", OriginalAmount = 300m });
        await _db.SaveChangesAsync();
        foreach (var acceptance in await _db.DeliveryAcceptances.Where(item =>
                     item.AcceptanceNo == "DA-INVOICE-OTHER" || item.AcceptanceNo == "DA-INVOICE-OWN").ToListAsync())
            acceptance.Status = DeliveryAcceptanceStatus.Approved;
        await _db.SaveChangesAsync();

        var noPermission = await _service.GetSnapshotAsync("actor",
            new ApprovalAccess(false, false, false, false, false, false, false, false, true));
        var ap = await _service.GetSnapshotAsync("actor",
            new ApprovalAccess(false, false, false, false, false, false, false, false, true,
                CanRegisterSupplierInvoices: true));
        Assert.AreEqual(0, noPermission.SupplierInvoices);
        Assert.AreEqual(0, ap.SupplierInvoices);

        var invoiceAttachment1 = new Attachment
        {
            StoragePath = "business-attachments/actor/PARTIAL-100.pdf", OriginalFileName = "PARTIAL-100.pdf",
            Sha256 = Guid.NewGuid().ToString("N"), UploadedById = "actor"
        };
        _db.SupplierInvoices.Add(new SupplierInvoice
        {
            PurchaseOrderId = payableOrder.Id, SupplierId = payableOrder.SupplierId,
            InvoiceNumber = "PARTIAL-100", IssueDate = DateTime.UtcNow.Date,
            GrossAmount = 100m, Currency = "CNY", Attachment = invoiceAttachment1,
            RegisteredById = "actor", ReviewNote = "Checked the original invoice"
        });
        await _db.SaveChangesAsync();
        Assert.AreEqual(0, (await _service.GetSnapshotAsync("actor", new ApprovalAccess(
            false, false, false, false, false, false, false, false, true,
            CanRegisterSupplierInvoices: true))).SupplierInvoices);
        var invoiceAttachment2 = new Attachment
        {
            StoragePath = "business-attachments/actor/PARTIAL-400.pdf", OriginalFileName = "PARTIAL-400.pdf",
            Sha256 = Guid.NewGuid().ToString("N"), UploadedById = "actor"
        };
        _db.SupplierInvoices.Add(new SupplierInvoice
        {
            PurchaseOrderId = payableOrder.Id, SupplierId = payableOrder.SupplierId,
            InvoiceNumber = "PARTIAL-400", IssueDate = DateTime.UtcNow.Date,
            GrossAmount = 400m, Currency = "CNY", Attachment = invoiceAttachment2,
            RegisteredById = "actor", ReviewNote = "Checked the second invoice"
        });
        await _db.SaveChangesAsync();
        Assert.AreEqual(0, (await _service.GetSnapshotAsync("actor", new ApprovalAccess(
            false, false, false, false, false, false, false, false, true,
            CanRegisterSupplierInvoices: true))).SupplierInvoices);
        var payable = await _db.Payables.SingleAsync(item => item.DeliveryAcceptance!.PurchaseOrderId == payableOrder.Id);
        payable.SettledAmount = payable.OriginalAmount;
        payable.Status = PayableStatus.Settled;
        await _db.SaveChangesAsync();
        Assert.AreEqual(0, (await _service.GetSnapshotAsync("actor", new ApprovalAccess(
            false, false, false, false, false, false, false, false, true,
            CanRegisterSupplierInvoices: true))).SupplierInvoices);
    }

    [TestMethod]
    public async Task SettledPayableStillRequiresSupplierInvoiceRegistration()
    {
        var order = AddPurchaseOrder("other", PurchaseOrderBusinessStatus.Accepted);
        order.TotalAmount = 141m;
        _db.Payables.Add(new Payable { DeliveryAcceptance = new DeliveryAcceptance
            { AcceptanceNo = "DA-SETTLED-UNINVOICED", PurchaseOrder = order,
              Status = DeliveryAcceptanceStatus.FinanceReview, Currency = "CNY" },
            BuyerCompanyEntity = order.BuyerCompanyEntity, Supplier = order.Supplier,
            Currency = "CNY", OriginalAmount = 141m, SettledAmount = 141m, Status = PayableStatus.Settled });
        await _db.SaveChangesAsync();
        var acceptance = await _db.DeliveryAcceptances.SingleAsync(item => item.AcceptanceNo == "DA-SETTLED-UNINVOICED");
        acceptance.Status = DeliveryAcceptanceStatus.Approved;
        await _db.SaveChangesAsync();
        var apAccess = new ApprovalAccess(false, false, false, false, false, false, false, false, true,
            CanRegisterSupplierInvoices: true);
        Assert.AreEqual(0, (await _service.GetSnapshotAsync("actor", apAccess)).SupplierInvoices);
        var attachment = new Attachment { StoragePath = "business-attachments/other/ready.pdf",
            OriginalFileName = "ready.pdf", Sha256 = new string('a', 64), Size = 100, UploadedById = "other" };
        var link = new AttachmentLink { Attachment = attachment, OwnerType = AttachmentOwnerType.PurchaseOrder,
            OwnerId = order.Id.ToString(), Category = AttachmentCategory.Invoice };
        _db.AttachmentLinks.Add(link);
        await _db.SaveChangesAsync();
        Assert.AreEqual(0, (await _service.GetSnapshotAsync("actor", apAccess)).SupplierInvoices);
        _db.SupplierInvoicePreparations.Add(new SupplierInvoicePreparation { PurchaseOrderId = order.Id,
            SupplierId = order.SupplierId, AttachmentId = attachment.Id, InvoiceNumber = "READY-141",
            IssueDate = DateTime.UtcNow.Date, GrossAmount = 141m, Currency = "CNY", PreparedById = "other" });
        await _db.SaveChangesAsync();
        Assert.AreEqual(1, (await _service.GetSnapshotAsync("actor", apAccess)).SupplierInvoices);
        Assert.AreEqual(0, (await _service.GetSnapshotAsync("other", apAccess)).SupplierInvoices);
        attachment.DeletedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        Assert.AreEqual(0, (await _service.GetSnapshotAsync("actor", apAccess)).SupplierInvoices);
        attachment.DeletedAt = null;
        attachment.ScanStatus = AttachmentScanStatus.Rejected;
        await _db.SaveChangesAsync();
        Assert.AreEqual(0, (await _service.GetSnapshotAsync("actor", apAccess)).SupplierInvoices);
        attachment.ScanStatus = AttachmentScanStatus.NotScanned;
        link.RemovedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        Assert.AreEqual(0, (await _service.GetSnapshotAsync("actor", apAccess)).SupplierInvoices);
        link.RemovedAt = null;
        await _db.SaveChangesAsync();
        Assert.AreEqual(1, (await _service.GetSnapshotAsync("actor", apAccess)).SupplierInvoices);
        _db.SupplierInvoices.Add(new SupplierInvoice { PurchaseOrderId = order.Id,
            SupplierId = order.SupplierId, AttachmentId = attachment.Id, InvoiceNumber = "READY-141",
            IssueDate = DateTime.UtcNow.Date, GrossAmount = 100m, Currency = "CNY", RegisteredById = "actor",
            ReviewNote = "Reviewed original" });
        await _db.SaveChangesAsync();
        Assert.AreEqual(0, (await _service.GetSnapshotAsync("actor", apAccess)).SupplierInvoices);
        var procurement = await _service.GetSnapshotAsync("actor", new ApprovalAccess(
            false, false, false, false, false, false, false, false, true,
            CanExecuteProcurement: true));
        Assert.AreEqual(1, procurement.ProcurementInvoices);
        Assert.AreEqual(0, (await _service.GetSnapshotAsync("actor", new ApprovalAccess(
            false, false, false, false, false, false, false, false, true))).SupplierInvoices);
        Assert.AreEqual(0, (await _service.GetSnapshotAsync("actor", new ApprovalAccess(
            false, false, false, false, false, false, false, false, true))).ProcurementInvoices);
    }

    [TestMethod]
    public async Task SupplierPrepaymentBadgeCountsOnlyCurrentActorsAndUnrequestedMilestones()
    {
        var order = AddPurchaseOrder("other", PurchaseOrderBusinessStatus.Approved);
        order.ApprovalStatus = PurchaseOrderApprovalStatus.Approved;
        order.TotalAmount = 141m;
        var contract = new PurchaseContract
        {
            ContractNo = "PC-BADGE", Name = "Before delivery",
            Project = new Project
            {
                Code = "PRJ-BADGE", Name = "Badge test", Type = ProjectType.SoftwareDevelopment,
                Status = ProjectStatus.Active, Currency = "CNY", ManagerId = "other",
                OwningCompanyEntity = order.BuyerCompanyEntity,
                Customer = new Customer
                {
                    Code = "CUSTOMER-BADGE", LegalName = "Badge customer",
                    CompanyEntity = new CompanyEntity { CompanyName = "Badge customer", EntityCode = "BADGE-CUSTOMER", CanBeCustomer = true }
                }
            },
            BuyerCompanyEntity = order.BuyerCompanyEntity, Supplier = order.Supplier,
            Currency = "CNY", ContractAmount = 141m, Status = PurchaseContractStatus.Active,
            SignedAt = DateTime.UtcNow.Date
        };
        order.PurchaseContract = contract;
        var milestone = new PurchaseContractPaymentMilestone
        {
            PurchaseContract = contract, PurchaseOrder = order, Trigger = "Before delivery", Amount = 141m,
            PaymentTiming = ContractPaymentTiming.BeforeDelivery, InvoiceRequirementConfirmed = true
        };
        _db.PurchaseContractPaymentMilestones.Add(milestone);
        await _db.SaveChangesAsync();
        var apAccess = new ApprovalAccess(false, false, false, false, false, false, false, false, true,
            CanCreatePayments: true, CanViewPayables: true);
        Assert.AreEqual(1, (await _service.GetSnapshotAsync("actor", apAccess)).SupplierPrepayments);
        Assert.AreEqual(0, (await _service.GetSnapshotAsync("other", apAccess)).SupplierPrepayments);
        var request = new SupplierPrepayment
        {
            MilestoneId = milestone.Id, CompanyEntityId = order.BuyerCompanyEntityId, SupplierId = order.SupplierId,
            Currency = "CNY", Amount = 141m, RequestedById = "actor"
        };
        _db.SupplierPrepayments.Add(request);
        _db.SupplierPrepaymentApprovalTasks.Add(new SupplierPrepaymentApprovalTask
        {
            Prepayment = request, Step = SupplierPrepaymentApprovalStep.ProjectManager, AssigneeId = "other"
        });
        await _db.SaveChangesAsync();
        Assert.AreEqual(0, (await _service.GetSnapshotAsync("actor", apAccess)).SupplierPrepayments);
        Assert.AreEqual(1, (await _service.GetSnapshotAsync("other", new ApprovalAccess(false, false, false, false, false, false, false, false, true))).SupplierPrepayments);
        request.Status = SupplierPrepaymentStatus.PendingFinanceApproval;
        request.ProjectApprovedById = "other";
        await _db.SaveChangesAsync();
        var finance = new ApprovalAccess(false, false, false, true, false, false, false, false, true);
        Assert.AreEqual(1, (await _service.GetSnapshotAsync("finance", finance)).SupplierPrepayments);
        Assert.AreEqual(0, (await _service.GetSnapshotAsync("other", finance)).SupplierPrepayments);
        request.Status = SupplierPrepaymentStatus.Approved;
        request.FinanceApprovedById = "finance";
        await _db.SaveChangesAsync();
        var cashier = new ApprovalAccess(false, false, false, false, true, false, false, false, true);
        Assert.AreEqual(1, (await _service.GetSnapshotAsync("cashier", cashier)).SupplierPrepayments);
        Assert.AreEqual(0, (await _service.GetSnapshotAsync("finance", cashier)).SupplierPrepayments);
    }

    [TestMethod]
    public async Task PrepaymentOffsetBadgeMovesFromApToIndependentFinanceAndClosesOnConfirmation()
    {
        var order = AddPurchaseOrder("other", PurchaseOrderBusinessStatus.Accepted);
        order.ApprovalStatus = PurchaseOrderApprovalStatus.Approved;
        order.TotalAmount = 141m;
        var contract = new PurchaseContract
        {
            ContractNo = "PC-OFFSET-BADGE", Name = "Advance", Currency = "CNY", ContractAmount = 141m,
            Status = PurchaseContractStatus.Active, SignedAt = DateTime.UtcNow.Date,
            BuyerCompanyEntity = order.BuyerCompanyEntity, Supplier = order.Supplier,
            Project = new Project
            {
                Code = "PRJ-OFFSET-BADGE", Name = "Offset project", Currency = "CNY",
                Type = ProjectType.SoftwareDevelopment, Status = ProjectStatus.Active, ManagerId = "other",
                OwningCompanyEntity = order.BuyerCompanyEntity,
                Customer = new Customer { Code = "CUSTOMER-OFFSET", LegalName = "Offset customer",
                    CompanyEntity = new CompanyEntity { CompanyName = "Offset customer", EntityCode = "CUSTOMER-OFFSET", CanBeCustomer = true } }
            }
        };
        order.PurchaseContract = contract;
        var milestone = new PurchaseContractPaymentMilestone { PurchaseContract = contract, PurchaseOrder = order,
            Trigger = "Before delivery", Amount = 141m, PaymentTiming = ContractPaymentTiming.BeforeDelivery,
            InvoiceRequirementConfirmed = true };
        var advance = new SupplierPrepayment { Milestone = milestone, CompanyEntityId = 0, SupplierId = 0,
            Currency = "CNY", Amount = 141m, Status = SupplierPrepaymentStatus.Paid, RequestedById = "other" };
        var acceptance = new DeliveryAcceptance { PurchaseOrder = order, AcceptanceNo = "DA-OFFSET-BADGE",
            Status = DeliveryAcceptanceStatus.FinanceReview, Amount = 141m, Currency = "CNY" };
        var payable = new Payable { DeliveryAcceptance = acceptance, BuyerCompanyEntity = order.BuyerCompanyEntity,
            Supplier = order.Supplier, Currency = "CNY", OriginalAmount = 141m };
        _db.AddRange(advance, payable);
        await _db.SaveChangesAsync();
        advance.CompanyEntityId = order.BuyerCompanyEntityId;
        advance.SupplierId = order.SupplierId;
        acceptance.Status = DeliveryAcceptanceStatus.Approved;
        await _db.SaveChangesAsync();
        var ap = new ApprovalAccess(false, false, false, false, false, false, false, false, true,
            CanCreatePayments: true, CanViewPayables: true);
        var finance = new ApprovalAccess(false, false, false, true, false, false, false, false, true);
        Assert.AreEqual(1, (await _service.GetSnapshotAsync("actor", ap)).SupplierPrepayments);
        Assert.AreEqual(0, (await _service.GetSnapshotAsync("actor", finance)).SupplierPrepayments);
        var offset = new SupplierAdvanceOffset { Prepayment = advance, Payable = payable, Amount = 141m,
            ProposedById = "actor" };
        _db.SupplierAdvanceOffsets.Add(offset);
        await _db.SaveChangesAsync();
        Assert.AreEqual(0, (await _service.GetSnapshotAsync("actor", ap)).SupplierPrepayments);
        Assert.AreEqual(1, (await _service.GetSnapshotAsync("finance", finance)).SupplierPrepayments);
        Assert.AreEqual(0, (await _service.GetSnapshotAsync("actor", finance)).SupplierPrepayments);
        offset.Status = SupplierAdvanceOffsetStatus.Confirmed;
        advance.OffsetAmount = 141m;
        payable.SettledAmount = 141m;
        payable.Status = PayableStatus.Settled;
        await _db.SaveChangesAsync();
        Assert.AreEqual(0, (await _service.GetSnapshotAsync("finance", finance)).SupplierPrepayments);
        Assert.AreEqual(0, (await _service.GetSnapshotAsync("actor", ap)).SupplierPrepayments);
    }

    [TestMethod]
    public async Task SnapshotCountsPendingAssetCandidatesOnlyForAssetAdministrators()
    {
        _db.AssetCandidates.AddRange(
            AssetCandidate("Pending 1", AssetCandidateStatus.Pending),
            AssetCandidate("Pending 2", AssetCandidateStatus.Pending),
            AssetCandidate("Awaiting registration", AssetCandidateStatus.ConfirmedForRegistration),
            AssetCandidate("Not an asset", AssetCandidateStatus.NotAnAsset));
        await _db.SaveChangesAsync();

        var noAssetAccess = await _service.GetSnapshotAsync("actor",
            new ApprovalAccess(false, false, false, false, false, false, false, false, true));
        var assetAdministrator = await _service.GetSnapshotAsync("actor",
            new ApprovalAccess(false, false, false, false, false, false, false, false, true, CanManageAssets: true));

        Assert.AreEqual(0, noAssetAccess.AssetCandidates);
        Assert.AreEqual(3, assetAdministrator.AssetCandidates);
    }

    [TestMethod]
    public async Task SnapshotCountsUnclaimedDeliveryAcceptanceOrdersForProjectMembers()
    {
        var company = Company("delivery-count");
        var customer = new Customer { Code = "delivery-count", LegalName = "Delivery Count Customer" };
        var project = new Project
        {
            Code = "PRJ-DELIVERY-COUNT", Name = "Delivery Count Project", Type = ProjectType.Internal,
            Status = ProjectStatus.Active, Customer = customer, OwningCompanyEntity = company, ManagerId = "other", Currency = "CNY"
        };
        project.Members.Add(new ProjectMember { UserId = "actor", UserDisplayName = "actor", Role = ProjectMemberRole.Member });
        var costObject = new CostObject { Code = "DELIVERY-COUNT", Name = "Delivery Count", Kind = CostObjectKind.Project, CompanyEntity = company, Project = project, Currency = "CNY" };
        project.CostObject = costObject;
        var order = new PurchaseOrder
        {
            OrderNo = "PO-DELIVERY-COUNT", BuyerCompanyEntity = company,
            Supplier = new Supplier { Code = "SUP-DELIVERY-COUNT", LegalName = "Delivery Supplier" }, Currency = "CNY",
            RequestedById = "other", RequestedByDisplayName = "other", BusinessStatus = PurchaseOrderBusinessStatus.Approved
        };
        var line = new PurchaseOrderLine { Sequence = 1, Description = "Delivery", Quantity = 1, UnitPrice = 100m, GrossAmount = 100m };
        line.Allocations.Add(new PurchaseOrderAllocation { CostObject = costObject, Amount = 100m });
        order.Lines.Add(line);
        _db.Add(order);
        await _db.SaveChangesAsync();

        var counts = await _service.GetSnapshotAsync("actor", new ApprovalAccess(false, false, false, false, false, false, false, false, true));
        Assert.AreEqual(1, counts.PurchaseOrders);

        var acceptance = new DeliveryAcceptance
        {
            AcceptanceNo = "DA-DELIVERY-COUNT", PurchaseOrderId = order.Id, Amount = 100m, Currency = "CNY",
            AcceptedAt = DateTime.UtcNow.Date, DueDate = DateTime.UtcNow.Date.AddDays(30), SubmittedById = "other"
        };
        _db.DeliveryAcceptances.Add(acceptance);
        await _db.SaveChangesAsync();
        _db.PurchaseOrderDeliveryClaims.Add(new PurchaseOrderDeliveryClaim
        {
            PurchaseOrderLineId = line.Id, HeldDeliveryAcceptanceId = acceptance.Id, ClaimedById = "other"
        });
        await _db.SaveChangesAsync();
        counts = await _service.GetSnapshotAsync("actor", new ApprovalAccess(false, false, false, false, false, false, false, false, true));
        Assert.AreEqual(0, counts.PurchaseOrders);
    }

    [TestMethod]
    public async Task SnapshotCountsReturnedDeliveryAcceptanceForResubmission()
    {
        var order = AddPurchaseOrder("actor", PurchaseOrderBusinessStatus.Approved);
        var acceptance = new DeliveryAcceptance
        {
            AcceptanceNo = "DA-RETURNED-COUNT", PurchaseOrder = order, Currency = "CNY",
            SubmittedById = "actor", SubmittedByDisplayName = "actor", Status = DeliveryAcceptanceStatus.Returned
        };
        _db.DeliveryAcceptances.Add(acceptance);
        await _db.SaveChangesAsync();

        Assert.AreEqual(1, await _service.GetReturnedDeliveryAcceptanceOrdersForSubmitter("actor").CountAsync());
        Assert.AreEqual(1, (await _service.GetSnapshotAsync("actor",
            new ApprovalAccess(false, false, false, false, false, false, false, false, true))).PurchaseOrders);
    }

    [TestMethod]
    public async Task SubmittedDeliveryApplicationDoesNotLeaveFalseEmployeeReceiptBadge()
    {
        var company = Company("delivery-in-progress");
        var customer = new Customer { Code = "delivery-in-progress", LegalName = "Delivery customer" };
        var project = new Project { Code = "PRJ-DELIVERY-IN-PROGRESS", Name = "Delivery project",
            Type = ProjectType.Internal, Status = ProjectStatus.Active, Customer = customer,
            OwningCompanyEntity = company, ManagerId = "other", Currency = "CNY" };
        project.Members.Add(new ProjectMember { UserId = "actor", UserDisplayName = "actor", Role = ProjectMemberRole.Member });
        var cost = new CostObject { Code = project.Code, Name = project.Name, Kind = CostObjectKind.Project,
            CompanyEntity = company, Project = project, Currency = "CNY" };
        project.CostObject = cost;
        var order = new PurchaseOrder { OrderNo = "PO-DELIVERY-IN-PROGRESS", BuyerCompanyEntity = company,
            Supplier = new Supplier { Code = "SUP-DELIVERY-IN-PROGRESS", LegalName = "Delivery supplier" },
            Currency = "CNY", RequestedById = "other", RequestedByDisplayName = "other",
            BusinessStatus = PurchaseOrderBusinessStatus.Approved };
        var line = new PurchaseOrderLine { Sequence = 1, Description = "Remaining item", Quantity = 1,
            UnitPrice = 100m, GrossAmount = 100m };
        line.Allocations.Add(new PurchaseOrderAllocation { CostObject = cost, Amount = 100m });
        order.Lines.Add(line);
        _db.Add(order);
        await _db.SaveChangesAsync();
        Assert.AreEqual(1, await _service.GetDeliveryAcceptanceEligiblePurchaseOrders("actor").CountAsync());
        _db.DeliveryAcceptances.Add(new DeliveryAcceptance { PurchaseOrderId = order.Id,
            AcceptanceNo = "DA-IN-PROGRESS", Currency = "CNY", Status = DeliveryAcceptanceStatus.ProjectManagerReview,
            SubmittedById = "actor" });
        await _db.SaveChangesAsync();
        Assert.AreEqual(0, await _service.GetDeliveryAcceptanceEligiblePurchaseOrders("actor").CountAsync());
        Assert.AreEqual(0, (await _service.GetSnapshotAsync("actor", new ApprovalAccess(
            false, false, false, false, false, false, false, false, true))).PurchaseOrders);
    }

    [TestMethod]
    public async Task SnapshotDoesNotOfferDeliveryClaimToProjectManager()
    {
        var company = Company("delivery-manager");
        var customer = new Customer { Code = "delivery-manager", LegalName = "Delivery Manager Customer" };
        var project = new Project
        {
            Code = "PRJ-DELIVERY-MANAGER", Name = "Delivery Manager Project", Type = ProjectType.Internal,
            Status = ProjectStatus.Active, Customer = customer, OwningCompanyEntity = company, ManagerId = "actor", Currency = "CNY"
        };
        project.Members.Add(new ProjectMember { UserId = "actor", UserDisplayName = "actor", Role = ProjectMemberRole.Member });
        var costObject = new CostObject { Code = "DELIVERY-MANAGER", Name = "Delivery Manager", Kind = CostObjectKind.Project, CompanyEntity = company, Project = project, Currency = "CNY" };
        project.CostObject = costObject;
        var order = new PurchaseOrder
        {
            OrderNo = "PO-DELIVERY-MANAGER", BuyerCompanyEntity = company,
            Supplier = new Supplier { Code = "SUP-DELIVERY-MANAGER", LegalName = "Delivery Manager Supplier" }, Currency = "CNY",
            RequestedById = "other", RequestedByDisplayName = "other", BusinessStatus = PurchaseOrderBusinessStatus.Approved
        };
        var line = new PurchaseOrderLine { Sequence = 1, Description = "Delivery", Quantity = 1, UnitPrice = 100m, GrossAmount = 100m };
        line.Allocations.Add(new PurchaseOrderAllocation { CostObject = costObject, Amount = 100m });
        order.Lines.Add(line);
        _db.Add(order);
        await _db.SaveChangesAsync();

        Assert.AreEqual(0, await _service.GetDeliveryAcceptanceEligiblePurchaseOrders("actor").CountAsync());
        Assert.AreEqual(0, (await _service.GetSnapshotAsync("actor",
            new ApprovalAccess(false, false, false, false, false, false, false, false, true))).PurchaseOrders);
    }

    [TestMethod]
    public async Task SnapshotCountsPendingDeliveryAcceptanceApprovalTasksForTheirAuthorizedApprover()
    {
        var managerTask = AddDeliveryAcceptanceTask("actor", "other", DeliveryAcceptanceApprovalStepType.ProjectManager,
            DeliveryAcceptanceApprovalTaskStatus.Pending);
        var financeTask = AddDeliveryAcceptanceTask(null, "other", DeliveryAcceptanceApprovalStepType.Finance,
            DeliveryAcceptanceApprovalTaskStatus.Pending);
        var ownTask = AddDeliveryAcceptanceTask("actor", "actor", DeliveryAcceptanceApprovalStepType.ProjectManager,
            DeliveryAcceptanceApprovalTaskStatus.Pending);
        AddDeliveryAcceptanceTask("outsider", "other", DeliveryAcceptanceApprovalStepType.ProjectManager,
            DeliveryAcceptanceApprovalTaskStatus.Pending);
        AddDeliveryAcceptanceTask("actor", "other", DeliveryAcceptanceApprovalStepType.ProjectManager,
            DeliveryAcceptanceApprovalTaskStatus.Waiting);
        await _db.SaveChangesAsync();

        var withoutFinance = await _service.GetActionableDeliveryAcceptanceTasks("actor", false).ToListAsync();
        CollectionAssert.AreEquivalent(new[] { managerTask.Id }, withoutFinance.Select(task => task.Id).ToArray());
        Assert.AreEqual(1, (await _service.GetSnapshotAsync("actor",
            new ApprovalAccess(false, false, false, false, false, false, false, false, true))).PurchaseOrders);

        var withFinance = await _service.GetActionableDeliveryAcceptanceTasks("actor", true).ToListAsync();
        CollectionAssert.AreEquivalent(new[] { managerTask.Id, financeTask.Id }, withFinance.Select(task => task.Id).ToArray());
        Assert.IsFalse(withFinance.Any(task => task.Id == ownTask.Id));
        Assert.AreEqual(2, (await _service.GetSnapshotAsync("actor",
            new ApprovalAccess(false, false, true, false, false, false, false, false, true))).PurchaseOrders);
    }

    [TestMethod]
    public async Task SnapshotCountsReturnedPurchaseOrdersForTheirRequester()
    {
        AddPurchaseOrder("actor", PurchaseOrderBusinessStatus.Returned);
        AddPurchaseOrder("actor", PurchaseOrderBusinessStatus.Draft);
        AddPurchaseOrder("other", PurchaseOrderBusinessStatus.Returned);
        await _db.SaveChangesAsync();

        var counts = await _service.GetSnapshotAsync("actor", new ApprovalAccess(
            CanApproveBilling: false, CanApproveExpenses: false, CanApprovePurchaseOrders: false,
            CanApprovePayments: false, CanExecutePayments: false, CanApproveRequirements: false,
            CanApproveAnyLeave: false, CanApproveLegacyReimbursements: false, LegacyReimbursementWritesEnabled: true));

        Assert.AreEqual(0, counts.PurchaseOrders);
        Assert.AreEqual(1, counts.PurchaseOrderReturns);
    }

    [TestMethod]
    public async Task LeaveInboxAndCountShareManagementChainSet()
    {
        _db.LeaveApplications.AddRange(
            Leave("report", pending: true),
            Leave("indirect-report", pending: true),
            Leave("outsider", pending: true));
        await _db.SaveChangesAsync();

        var inbox = await _service.GetActionableLeaveApplicationsAsync("actor", canApproveAny: false);
        var subordinateIds = await _service.GetAllSubordinateUserIdsAsync("actor");
        var count = await _service.GetActionableLeaveApplications("actor", false, subordinateIds).CountAsync();

        Assert.AreEqual(2, count);
        Assert.AreEqual(count, inbox.Count);
    }

    [TestMethod]
    public async Task DeepCyclicLeaveHierarchyUsesOneDatabaseQuery()
    {
        _db.Users.AddRange(
            User("deep-1", "indirect-report"),
            User("deep-2", "deep-1"),
            User("cycle-a"),
            User("cycle-b"));
        await _db.SaveChangesAsync();
        _db.Users.Single(user => user.Id == "cycle-a").ManagerId = "cycle-b";
        _db.Users.Single(user => user.Id == "cycle-b").ManagerId = "cycle-a";
        await _db.SaveChangesAsync();
        var interceptor = new CommandCounterInterceptor();
        await using var countedDb = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>()
            .UseSqlite(_connection)
            .AddInterceptors(interceptor)
            .Options);
        var service = new ApprovalCountService(countedDb, new ApprovalInboxService(countedDb));

        var descendants = await service.GetAllSubordinateUserIdsAsync("actor");

        CollectionAssert.AreEquivalent(
            new[] { "report", "indirect-report", "deep-1", "deep-2" },
            descendants.ToArray());
        Assert.AreEqual(1, interceptor.ReaderCommandCount);
        Assert.IsFalse(descendants.Contains("cycle-a"));
        Assert.IsFalse(descendants.Contains("actor"));
    }

    [TestMethod]
    public async Task CyclicLeaveHierarchyIsCycleSafe()
    {
        _db.Users.Single(user => user.Id == "actor").ManagerId = "indirect-report";
        await _db.SaveChangesAsync();

        var descendants = await _service.GetAllSubordinateUserIdsAsync("actor");

        CollectionAssert.AreEquivalent(new[] { "report", "indirect-report" }, descendants.ToArray());
        Assert.IsFalse(descendants.Contains("actor"));
    }

    [TestMethod]
    public async Task PaymentExecutionCountIncludesOnlyIndependentApprovedPendingPayments()
    {
        _db.Payments.AddRange(
            Payment("other", "other", PaymentBusinessStatus.Approved, PaymentExecutionStatus.Pending),
            Payment("actor", "other", PaymentBusinessStatus.Approved, PaymentExecutionStatus.Pending),
            Payment("other", "actor", PaymentBusinessStatus.Approved, PaymentExecutionStatus.Pending),
            Payment("other", "other", PaymentBusinessStatus.Approved, PaymentExecutionStatus.Paid),
            Payment("other", "other", PaymentBusinessStatus.Approval, PaymentExecutionStatus.Pending));
        await _db.SaveChangesAsync();

        var executor = await _service.GetSnapshotAsync("actor", new ApprovalAccess(
            CanApproveBilling: false, CanApproveExpenses: false, CanApprovePurchaseOrders: false,
            CanApprovePayments: false, CanExecutePayments: true, CanApproveRequirements: false,
            CanApproveAnyLeave: false, CanApproveLegacyReimbursements: false, LegacyReimbursementWritesEnabled: true));
        var nonExecutor = await _service.GetSnapshotAsync("actor", new ApprovalAccess(
            CanApproveBilling: false, CanApproveExpenses: false, CanApprovePurchaseOrders: false,
            CanApprovePayments: false, CanExecutePayments: false, CanApproveRequirements: false,
            CanApproveAnyLeave: false, CanApproveLegacyReimbursements: false, LegacyReimbursementWritesEnabled: true));

        Assert.AreEqual(1, executor.Payments);
        Assert.AreEqual(0, nonExecutor.Payments);
    }

    [TestMethod]
    public async Task PermissionGatesFinanceAndPermissionOnlyDestinations()
    {
        AddExpenseTask(null, "other", ExpenseApprovalStepType.Finance, ExpenseApprovalTaskStatus.Pending);
        AddPurchaseOrderTask(null, "other", PurchaseOrderApprovalStepType.Finance, PurchaseOrderApprovalTaskStatus.Pending);
        AddPaymentTask(null, "other", "other", PaymentApprovalStepType.Finance, PaymentApprovalTaskStatus.Pending);
        _db.Requirements.Add(Requirement("other", RequirementStatus.PendingApproval));
        _db.LeaveApplications.Add(Leave("outsider", pending: true));
        _db.Reimbursements.Add(Reimbursement("other", ReimbursementStatus.Applying));
        await _db.SaveChangesAsync();

        var denied = await _service.GetSnapshotAsync("actor", new ApprovalAccess(false, false, false, false, false, false, false, false, true));
        Assert.AreEqual(0, denied.Expenses);
        Assert.AreEqual(0, denied.PurchaseOrders);
        Assert.AreEqual(0, denied.Payments);
        Assert.AreEqual(0, denied.Requirements);
        Assert.AreEqual(0, denied.Leave);
        Assert.AreEqual(0, denied.LegacyReimbursements);

        Assert.AreEqual(1, (await _service.GetSnapshotAsync("actor",
            new ApprovalAccess(false, false, false, false, false, false, true, false, true))).Leave);
        Assert.AreEqual(0, (await _service.GetSnapshotAsync("actor",
            new ApprovalAccess(false, false, false, false, false, false, false, true, false))).LegacyReimbursements);
    }

    [TestMethod]
    public async Task ExpenseApprovalHistoryIncludesOnlyTheApproversOwnCompletedTasks()
    {
        var ownProjectTask = AddExpenseTask("actor", "other", ExpenseApprovalStepType.ProjectManager, ExpenseApprovalTaskStatus.Approved);
        ownProjectTask.ActedById = "actor";
        ownProjectTask.ActedAt = DateTime.UtcNow;
        var anotherProjectTask = AddExpenseTask("outsider", "other", ExpenseApprovalStepType.ProjectManager, ExpenseApprovalTaskStatus.Returned);
        anotherProjectTask.ActedById = "outsider";
        anotherProjectTask.ActedAt = DateTime.UtcNow;
        var financeTask = AddExpenseTask(null, "other", ExpenseApprovalStepType.Finance, ExpenseApprovalTaskStatus.Approved);
        financeTask.ActedById = "actor";
        financeTask.ActedAt = DateTime.UtcNow;
        var anotherFinanceTask = AddExpenseTask(null, "other", ExpenseApprovalStepType.Finance, ExpenseApprovalTaskStatus.Rejected);
        anotherFinanceTask.ActedById = "outsider";
        anotherFinanceTask.ActedAt = DateTime.UtcNow;
        var submitterTask = AddExpenseTask("actor", "actor", ExpenseApprovalStepType.ProjectManager, ExpenseApprovalTaskStatus.Approved);
        submitterTask.ActedById = "actor";
        submitterTask.ActedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        var withoutFinance = await _service.GetExpenseApprovalHistoryAsync("actor", false);
        CollectionAssert.AreEquivalent(new[] { ownProjectTask.Id }, withoutFinance.Select(task => task.Id).ToArray());

        var withFinance = await _service.GetExpenseApprovalHistoryAsync("actor", true);
        CollectionAssert.AreEquivalent(new[] { ownProjectTask.Id, financeTask.Id }, withFinance.Select(task => task.Id).ToArray());
        Assert.IsFalse(withFinance.Any(task => task.Id == anotherProjectTask.Id || task.Id == anotherFinanceTask.Id || task.Id == submitterTask.Id));
    }

    [TestMethod]
    public async Task ExpenseInboxQueryAndCountShareActionableSet()
    {
        AddExpenseTask("actor", "other", ExpenseApprovalStepType.ProjectManager, ExpenseApprovalTaskStatus.Pending);
        AddExpenseTask("actor", "actor", ExpenseApprovalStepType.ProjectManager, ExpenseApprovalTaskStatus.Pending);
        AddExpenseTask("actor", "other", ExpenseApprovalStepType.ProjectManager, ExpenseApprovalTaskStatus.Pending, payeeId: "actor");
        var legacyNullPayee = AddExpenseTask(
            "actor", "other", ExpenseApprovalStepType.ProjectManager, ExpenseApprovalTaskStatus.Pending,
            employeeReimbursable: true);
        var legacyNullPayeeFinance = AddExpenseTask(
            null, "other", ExpenseApprovalStepType.Finance, ExpenseApprovalTaskStatus.Pending,
            employeeReimbursable: true);
        await _db.SaveChangesAsync();

        var tasks = await _service.GetActionableExpenseTasks("actor", false).ToListAsync();
        Assert.HasCount(2, tasks);
        Assert.IsTrue(tasks.Any(task => task.Id == legacyNullPayee.Id));
        Assert.AreEqual(tasks.Count, await _service.GetActionableExpenseTasks("actor", false).CountAsync());

        var financeTasks = await _service.GetActionableExpenseTasks("actor", true).ToListAsync();
        Assert.HasCount(3, financeTasks);
        Assert.IsTrue(financeTasks.Any(task => task.Id == legacyNullPayeeFinance.Id));
    }

    private static User User(string id, string? managerId = null) => new()
    {
        Id = id,
        UserName = id,
        Email = $"{id}@example.com",
        DisplayName = id,
        ManagerId = managerId,
        AvatarRelativePath = Aiursoft.EmployeeCenter.Entities.User.DefaultAvatarPath
    };

    private ExpenseApprovalTask AddExpenseTask(
        string? assigneeId,
        string submitterId,
        ExpenseApprovalStepType step,
        ExpenseApprovalTaskStatus status,
        string? payeeId = null,
        bool employeeReimbursable = false)
    {
        var claim = new ExpenseClaim
        {
            ClaimNo = $"EXP-{Guid.NewGuid():N}"[..30],
            SubmitterId = submitterId,
            SubmitterDisplayName = submitterId,
            Title = "Approval claim",
            ClaimCurrency = "CNY"
        };
        claim.Items.Add(new ExpenseItem
        {
            CategoryCode = "Travel",
            Description = "Item",
            PaymentMethod = payeeId != null || employeeReimbursable
                ? ExpensePaymentSourceCodes.EmployeePersonalAdvance
                : ExpensePaymentSourceCodes.CompanyBankTransfer,
            PaidById = payeeId
        });
        var task = new ExpenseApprovalTask
        {
            StepType = step,
            Sequence = step == ExpenseApprovalStepType.ProjectManager ? 1 : 2,
            AssigneeUserId = assigneeId,
            RequiredPermission = step == ExpenseApprovalStepType.Finance ? AppPermissionNames.CanApproveReimbursement : null,
            Status = status
        };
        claim.ApprovalTasks.Add(task);
        _db.ExpenseClaims.Add(claim);
        return task;
    }

    private DeliveryAcceptanceApprovalTask AddDeliveryAcceptanceTask(
        string? assigneeId,
        string submitterId,
        DeliveryAcceptanceApprovalStepType step,
        DeliveryAcceptanceApprovalTaskStatus status)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var order = new PurchaseOrder
        {
            OrderNo = $"PO-DA-{suffix}"[..30],
            BuyerCompanyEntity = Company(suffix),
            Supplier = new Supplier { Code = $"S-DA-{suffix}"[..30], LegalName = $"Delivery Supplier {suffix}" },
            Currency = "CNY",
            RequestedById = "other",
            RequestedByDisplayName = "other",
            BusinessStatus = PurchaseOrderBusinessStatus.Approved
        };
        var acceptance = new DeliveryAcceptance
        {
            AcceptanceNo = $"DA-{suffix}"[..30],
            Currency = "CNY",
            PurchaseOrder = order,
            SubmittedById = submitterId,
            SubmittedByDisplayName = submitterId,
            Status = DeliveryAcceptanceStatus.ProjectManagerReview
        };
        var task = new DeliveryAcceptanceApprovalTask
        {
            StepType = step,
            Sequence = step == DeliveryAcceptanceApprovalStepType.ProjectManager ? 1 : 2,
            AssigneeUserId = assigneeId,
            RequiredPermission = step == DeliveryAcceptanceApprovalStepType.Finance ? AppPermissionNames.CanApprovePurchaseOrders : null,
            Status = status
        };
        acceptance.ApprovalTasks.Add(task);
        _db.DeliveryAcceptances.Add(acceptance);
        return task;
    }

    private static AssetCandidate AssetCandidate(string description, AssetCandidateStatus status) => new()
    {
        DeliveryAcceptanceId = Guid.NewGuid(),
        PurchaseOrderId = Guid.NewGuid(),
        PurchaseOrderLineId = Random.Shared.NextInt64(1, long.MaxValue),
        AcceptanceNo = $"DA-{Guid.NewGuid():N}"[..30],
        PurchaseOrderNo = $"PO-{Guid.NewGuid():N}"[..30],
        Description = description,
        BuyerCompanyName = "Test buyer",
        SupplierName = "Test supplier",
        Currency = "CNY",
        AcceptedAt = DateTime.UtcNow,
        Status = status
    };

    private PurchaseOrder AddPurchaseOrder(string requesterId, PurchaseOrderBusinessStatus businessStatus)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var order = new PurchaseOrder
        {
            OrderNo = $"PO-{suffix}"[..20],
            BuyerCompanyEntity = Company(suffix),
            Supplier = new Supplier { Code = $"S-{suffix}"[..20], LegalName = $"Supplier {suffix}" },
            Currency = "CNY",
            RequestedById = requesterId,
            RequestedByDisplayName = requesterId,
            BusinessStatus = businessStatus
        };
        _db.PurchaseOrders.Add(order);
        return order;
    }

    private void AddPurchaseOrderTask(string? assigneeId, string requesterId, PurchaseOrderApprovalStepType step,
        PurchaseOrderApprovalTaskStatus status)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var company = Company(suffix);
        var supplier = new Supplier { Code = $"S-{suffix}"[..20], LegalName = $"Supplier {suffix}" };
        var order = new PurchaseOrder
        {
            OrderNo = $"PO-{suffix}"[..20],
            BuyerCompanyEntity = company,
            Supplier = supplier,
            Currency = "CNY",
            RequestedById = requesterId,
            RequestedByDisplayName = requesterId
        };
        order.ApprovalTasks.Add(new PurchaseOrderApprovalTask
        {
            StepType = step,
            Sequence = step == PurchaseOrderApprovalStepType.ProjectManager ? 1 : 2,
            AssigneeUserId = assigneeId,
            RequiredPermission = step == PurchaseOrderApprovalStepType.Finance ? AppPermissionNames.CanApprovePurchaseOrders : null,
            Status = status
        });
        _db.PurchaseOrders.Add(order);
    }

    private Payment Payment(
        string requesterId,
        string? payeeId,
        PaymentBusinessStatus businessStatus,
        PaymentExecutionStatus executionStatus) => new()
    {
        PaymentNo = $"PM-{Guid.NewGuid():N}"[..30],
        CompanyEntity = Company(Guid.NewGuid().ToString("N")),
        RequestedById = requesterId,
        PayeeUserId = payeeId,
        PayeeDisplayName = payeeId,
        Amount = 1m,
        Currency = "CNY",
        BusinessStatus = businessStatus,
        ExecutionStatus = executionStatus
    };

    private void AddPaymentTask(string? assigneeId, string requesterId, string? payeeId,
        PaymentApprovalStepType step, PaymentApprovalTaskStatus status)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var payment = new Payment
        {
            PaymentNo = $"PAY-{suffix}"[..20],
            CompanyEntity = Company(suffix),
            Currency = "CNY",
            RequestedById = requesterId,
            PayeeUserId = payeeId,
            PayeeDisplayName = payeeId,
            Amount = 1
        };
        payment.ApprovalTasks.Add(new PaymentApprovalTask
        {
            StepType = step,
            Sequence = step == PaymentApprovalStepType.ProjectManager ? 1 : 2,
            AssigneeUserId = assigneeId,
            RequiredPermission = step == PaymentApprovalStepType.Finance ? AppPermissionNames.CanApprovePayments : null,
            Status = status
        });
        _db.Payments.Add(payment);
    }

    private static CompanyEntity Company(string suffix) => new()
    {
        CompanyName = $"Company {suffix}",
        EntityCode = $"C-{suffix}",
        CanOwnProjects = true
    };

    private static Requirement Requirement(string submitterId, RequirementStatus status) => new()
    {
        Title = $"Requirement {Guid.NewGuid():N}",
        Content = "Content",
        SubmitterId = submitterId,
        Status = status
    };

    private static LeaveApplication Leave(string userId, bool pending, bool withdrawn = false) => new()
    {
        UserId = userId,
        Reason = $"Leave {Guid.NewGuid():N}",
        StartDate = DateTime.UtcNow.Date.AddDays(1),
        EndDate = DateTime.UtcNow.Date.AddDays(1),
        TotalDays = 1,
        IsPending = pending,
        IsWithdrawn = withdrawn
    };

    private static Reimbursement Reimbursement(string submitterId, ReimbursementStatus status) => new()
    {
        SubmitterId = submitterId,
        Purpose = $"Legacy {Guid.NewGuid():N}",
        Amount = 1,
        Category = "Travel",
        Status = status
    };

    private sealed class CommandCounterInterceptor : DbCommandInterceptor
    {
        public int ReaderCommandCount { get; private set; }

        public override InterceptionResult<System.Data.Common.DbDataReader> ReaderExecuting(
            System.Data.Common.DbCommand command,
            CommandEventData eventData,
            InterceptionResult<System.Data.Common.DbDataReader> result)
        {
            ReaderCommandCount++;
            return result;
        }

        public override ValueTask<InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
            System.Data.Common.DbCommand command,
            CommandEventData eventData,
            InterceptionResult<System.Data.Common.DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            ReaderCommandCount++;
            return ValueTask.FromResult(result);
        }
    }
}
