using System.Security.Cryptography;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.EmployeeCenter.Services.Procurement;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Caching.Memory;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class SupplierInvoiceServiceTests
{
    [TestMethod]
    public void ParsesSyntheticPdfTextLayerWithoutSubstringSellerMatches()
    {
        const string text = "Invoice Number: INV-123\nIssue Date: 2026-01-05\nGross Amount: 60.00\nCurrency: CNY\n";
        var fields = SupplierInvoicePdfExtractor.ParseText(text + "Vendor Name: Example Supplier Ltd\n");
        Assert.AreEqual("INV-123", fields.InvoiceNumber);
        Assert.AreEqual("Example Supplier Ltd", fields.Seller);
        Assert.AreEqual(60m, fields.GrossAmount);
        Assert.AreEqual("CNY", fields.Currency);
        var missingSeller = Assert.ThrowsExactly<InvalidOperationException>(() => SupplierInvoicePdfExtractor.ParseText(text));
        StringAssert.Contains(missingSeller.Message, "Seller name could not be reliably extracted");
        Assert.ThrowsExactly<InvalidOperationException>(() => SupplierInvoicePdfExtractor.ParseText(text + "Buyer Name: Example Supplier Ltd\n"));
        Assert.ThrowsExactly<InvalidOperationException>(() => SupplierInvoicePdfExtractor.ParseText(text + "Seller:\nBuyer Name: Example Supplier Ltd\n"));
        StringAssert.Contains(Assert.ThrowsExactly<InvalidOperationException>(() =>
            SupplierInvoicePdfExtractor.ParseText(text + "Seller: Example Supplier Ltd\nVendor Name: Different Co\n")).Message, "ambiguous");
        Assert.ThrowsExactly<InvalidOperationException>(() => SupplierInvoicePdfExtractor.ParseText("scanned image"));
    }

    [TestMethod]
    public async Task IndependentApReviewRegistersOnlyRealVaultInvoiceAndDoesNotAcceptReceipt()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        await using var db = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var requester = new User { Id = "invoice-requester", UserName = "invoice-requester", DisplayName = "Requester", AvatarRelativePath = User.DefaultAvatarPath };
        var reviewer = new User { Id = "invoice-reviewer", UserName = "invoice-reviewer", DisplayName = "AP", AvatarRelativePath = User.DefaultAvatarPath };
        var supplier = new Supplier { Code = "INVOICE-SUPPLIER", LegalName = "Invoice supplier", IsActive = true };
        var order = new PurchaseOrder
        {
            OrderNo = "PO-INVOICE-TEST", Supplier = supplier, Currency = "CNY", TotalAmount = 100,
            BusinessStatus = PurchaseOrderBusinessStatus.Approved, RequestedById = requester.Id,
            RequestedByDisplayName = requester.DisplayName
        };
        var buyer = new CompanyEntity { CompanyName = "Invoice buyer", EntityCode = "INV-BUYER", IsActive = true, CanOwnProjects = true };
        order.BuyerCompanyEntity = buyer;
        db.AddRange(requester, reviewer, order);
        await db.SaveChangesAsync();
        var root = Path.Combine(Directory.GetCurrentDirectory(), "tests", ".supplier-invoice-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["Storage:Path"] = root }).Build();
            var folders = new FeatureFoldersProvider(new StorageRootPathProvider(configuration));
            var storage = new StorageService(folders, new FileLockProvider(new MemoryCache(new MemoryCacheOptions())),
                new EphemeralDataProtectionProvider(), configuration);
            var service = new SupplierInvoiceService(db, storage, new AuditService(db));
            var bytes = "%PDF-1.4\n%%EOF"u8.ToArray();
            var logical = $"business-attachments/{reviewer.Id}/invoice.pdf";
            var physical = storage.GetFilePhysicalPath(logical, isVault: true);
            Directory.CreateDirectory(Path.GetDirectoryName(physical)!);
            await File.WriteAllBytesAsync(physical, bytes);
            var attachment = new Attachment
            {
                StoragePath = logical, OriginalFileName = "invoice.pdf", Size = bytes.Length,
                Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), UploadedById = reviewer.Id
            };
            db.Attachments.Add(attachment);
            await db.SaveChangesAsync();
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => service.RegisterAsync(
                order.Id, supplier.Id, "INV-1", DateTime.UtcNow.Date, 60, attachment.Id, "I reviewed the actual invoice", requester));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => service.RegisterAsync(
                order.Id, supplier.Id + 1, "INV-1", DateTime.UtcNow.Date, 60, attachment.Id, "I reviewed the actual invoice", reviewer));
            var unbound = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => service.RegisterAsync(order.Id, supplier.Id,
                "INV-1", DateTime.UtcNow.Date, 60, attachment.Id, "I reviewed the actual invoice", reviewer, true));
            StringAssert.Contains(unbound.Message, "explicitly linked");
            db.AttachmentLinks.Add(new AttachmentLink
            {
                AttachmentId = attachment.Id, OwnerType = AttachmentOwnerType.PurchaseOrder,
                OwnerId = Guid.NewGuid().ToString(), Category = AttachmentCategory.Invoice,
                CreatedById = reviewer.Id, CreatedByDisplayName = reviewer.DisplayName
            });
            await db.SaveChangesAsync();
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => service.RegisterAsync(order.Id, supplier.Id,
                "INV-1", DateTime.UtcNow.Date, 60, attachment.Id, "I reviewed the actual invoice", reviewer, true));
            var wrongLink = await db.AttachmentLinks.SingleAsync();
            db.AttachmentLinks.Remove(wrongLink);
            await db.SaveChangesAsync();
            db.AttachmentLinks.Add(new AttachmentLink
            {
                AttachmentId = attachment.Id, OwnerType = AttachmentOwnerType.PurchaseOrder,
                OwnerId = order.Id.ToString(), Category = AttachmentCategory.Invoice,
                CreatedById = reviewer.Id, CreatedByDisplayName = reviewer.DisplayName
            });
            await db.SaveChangesAsync();
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => service.RegisterAsync(
                order.Id, supplier.Id, "INV-2", DateTime.UtcNow.Date, 50, attachment.Id, "I reviewed the actual invoice", reviewer));
            db.SupplierInvoicePreparations.Add(new SupplierInvoicePreparation
            {
                PurchaseOrderId = order.Id, SupplierId = supplier.Id, AttachmentId = attachment.Id,
                InvoiceNumber = "INV-1", IssueDate = DateTime.UtcNow.Date, GrossAmount = 60m,
                Currency = "CNY", PreparedById = requester.Id, IsUatSimulation = true
            });
            await db.SaveChangesAsync();
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => service.RegisterAsync(order.Id, supplier.Id,
                "INV-1", DateTime.UtcNow.Date, 60, attachment.Id, "Checked the original supplier invoice", requester, true));
            var registered = await service.RegisterAsync(order.Id, supplier.Id, "INV-1", DateTime.UtcNow.Date,
                60, attachment.Id, "Checked the original supplier invoice", reviewer, true);
            Assert.AreEqual("INV-1", registered.InvoiceNumber);
            Assert.IsTrue(registered.IsUatSimulation);
            Assert.AreEqual(1, await db.SupplierInvoices.CountAsync());
            Assert.IsTrue(await db.AuditEntries.AnyAsync(entry => entry.TargetType == "SupplierInvoice" &&
                entry.TargetId == registered.Id.ToString() && entry.Action == "RegisteredAfterHumanReview"));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => service.RegisterAsync(order.Id, supplier.Id,
                "INV-2", DateTime.UtcNow.Date, 20, attachment.Id, "Checked the original", reviewer, true));
            await VerifyNumberCorrectionAsync(db, service, registered, order, attachment, requester, reviewer, physical);

        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
    private static async Task VerifyNumberCorrectionAsync(SqliteContext db, SupplierInvoiceService service,
        SupplierInvoice invoice, PurchaseOrder order, Attachment attachment, User requester, User reviewer, string physical)
    {
        var version = order.Version;
        var originalHash = attachment.Sha256;
        var originalDate = invoice.IssueDate;
        var originalAmount = invoice.GrossAmount;
        var reviewNote = invoice.ReviewNote;
        var registeredAt = invoice.RegisteredAt;
        async Task Correct(string number = "INV-CORRECT", string reason = "原票号码录入有误，重新核对原件", bool reviewed = true,
            User? actor = null, long? token = null, string oldNumber = "INV-1") =>
            await service.CorrectNumberAsync(invoice.Id, token ?? version, oldNumber, number, reason, reviewed, actor ?? reviewer);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Correct(actor: requester));
        var independentRequester = new User { Id = "different-requester", UserName = "different-requester", DisplayName = "Other", AvatarRelativePath = User.DefaultAvatarPath };
        db.Users.Add(independentRequester);
        order.RequestedById = independentRequester.Id;
        await db.SaveChangesAsync();
        version = order.Version;
        // The preparer is forbidden even when they are no longer the order requester.
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Correct(actor: requester));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Correct(reason: ""));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Correct(reviewed: false));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Correct(number: ""));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Correct(token: version - 1));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Correct(oldNumber: "stale"));

        var document = new InvoiceDocument { FileSha256 = originalHash, PrimaryAttachmentId = attachment.Id, InvoiceNumber = "ＩＮＶ－ＣＯＲＲＥＣＴ" };
        db.InvoiceDocuments.Add(document);
        await db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Correct());
        db.InvoiceDocuments.Remove(document);
        await db.SaveChangesAsync();
        // Use a distinct attachment so the number reservation, not the file index, is tested.
        var otherFile = new Attachment { StoragePath = "other.pdf", OriginalFileName = "other.pdf", Size = 1, Sha256 = new string('f', 64), UploadedById = requester.Id };
        db.Attachments.Add(otherFile);
        await db.SaveChangesAsync();
        var otherPreparation = new SupplierInvoicePreparation { PurchaseOrderId = order.Id, SupplierId = invoice.SupplierId,
            AttachmentId = otherFile.Id, InvoiceNumber = "ＩＮＶ－ＣＯＲＲＥＣＴ", Currency = "CNY", PreparedById = requester.Id,
            IssueDate = originalDate, GrossAmount = 1 };
        db.SupplierInvoicePreparations.Add(otherPreparation);
        await db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Correct());
        db.SupplierInvoicePreparations.Remove(otherPreparation);
        await db.SaveChangesAsync();
        var otherInvoice = new SupplierInvoice { PurchaseOrderId = order.Id, SupplierId = invoice.SupplierId,
            AttachmentId = otherFile.Id, InvoiceNumber = "ＩＮＶ－ＣＯＲＲＥＣＴ", Currency = "CNY", RegisteredById = reviewer.Id,
            IssueDate = originalDate, GrossAmount = 1, ReviewNote = "Original reviewed" };
        db.SupplierInvoices.Add(otherInvoice);
        await db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Correct());
        db.SupplierInvoices.Remove(otherInvoice);
        await db.SaveChangesAsync();

        var milestone = new PurchaseContractPaymentMilestone { PurchaseOrderId = order.Id, Trigger = "Invoice first", RequiresInvoiceBeforePayment = true };
        // A real order contract is required by the milestone FK.
        var contract = new PurchaseContract { ContractNo = "CORRECTION-CONTRACT", SupplierId = invoice.SupplierId,
            BuyerCompanyEntityId = order.BuyerCompanyEntityId, Currency = "CNY", Name = "Correction test" };
        var customer = new Customer { Code = "CORRECTION-CUSTOMER", LegalName = "Correction customer" };
        var project = new Project { Code = "CORRECTION-PROJECT", Name = "Correction project", Customer = customer };
        contract.Project = project;
        db.PurchaseContracts.Add(contract);
        await db.SaveChangesAsync();
        milestone.PurchaseContractId = contract.Id;
        db.PurchaseContractPaymentMilestones.Add(milestone);
        await db.SaveChangesAsync();
        var advance = new SupplierPrepayment { MilestoneId = milestone.Id, CompanyEntityId = order.BuyerCompanyEntityId,
            SupplierId = invoice.SupplierId, Currency = "CNY", Amount = 1, RequestedById = requester.Id };
        db.SupplierPrepayments.Add(advance);
        await db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Correct());
        advance.Status = SupplierPrepaymentStatus.Rejected;
        await db.SaveChangesAsync();

        var cost = new CostObject { Code = "CORRECTION-COST", Name = "Correction cost", Currency = "CNY" };
        var line = new PurchaseOrderLine { PurchaseOrderId = order.Id, Description = "Correction line", Sequence = 1 };
        db.AddRange(cost, line);
        await db.SaveChangesAsync();
        db.PurchaseOrderAllocations.Add(new PurchaseOrderAllocation { PurchaseOrderLineId = line.Id, CostObjectId = cost.Id, Amount = 60 });
        var payment = new Payment { PaymentNo = "CORRECTION-PAY", CompanyEntityId = order.BuyerCompanyEntityId,
            SupplierId = invoice.SupplierId, Currency = "CNY", Amount = 60, ApprovalStatus = PaymentApprovalStatus.Pending };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();
        var allocation = new PaymentAllocation { PaymentId = payment.Id, CostObjectId = cost.Id, Amount = 60 };
        db.PaymentAllocations.Add(allocation);
        await db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Correct());
        payment.ApprovalStatus = PaymentApprovalStatus.Approved;
        await db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Correct());
        payment.ApprovalStatus = PaymentApprovalStatus.NotStarted;
        payment.ExecutionStatus = PaymentExecutionStatus.Paid;
        await db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Correct());
        // A payment for a different cost object does not globally freeze unrelated orders.
        var unrelatedCost = new CostObject { Code = "OTHER-COST", Name = "Unrelated cost" };
        db.CostObjects.Add(unrelatedCost);
        await db.SaveChangesAsync();
        allocation.CostObjectId = unrelatedCost.Id;
        await db.SaveChangesAsync();
        await service.RequireNumberCorrectionEligibleAsync(invoice, reviewer);
        var acceptance = new DeliveryAcceptance { PurchaseOrderId = order.Id, AcceptanceNo = "CORRECTION-ACCEPT", Currency = "CNY" };
        var payable = new Payable { DeliveryAcceptance = acceptance, BuyerCompanyEntityId = order.BuyerCompanyEntityId,
            SupplierId = invoice.SupplierId, Currency = "CNY", OriginalAmount = 60 };
        db.Payables.Add(payable);
        await db.SaveChangesAsync();
        var settlement = new PaymentSettlement { PaymentId = payment.Id, PayableId = payable.Id, Amount = 60 };
        db.PaymentSettlements.Add(settlement);
        await db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Correct());
        db.PaymentSettlements.Remove(settlement);
        payable.Status = PayableStatus.PartiallySettled;
        payable.SettledAmount = 1;
        await db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Correct());
        payable.Status = PayableStatus.Open;
        payable.SettledAmount = 0;
        await db.SaveChangesAsync();
        var activeLink = await db.AttachmentLinks.SingleAsync(l => l.AttachmentId == attachment.Id);
        activeLink.RemovedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Correct());
        activeLink.RemovedAt = null;
        await db.SaveChangesAsync();

        var bytes = await File.ReadAllBytesAsync(physical);
        File.Delete(physical);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Correct());
        await File.WriteAllBytesAsync(physical, bytes.Select(b => (byte)(b ^ 1)).ToArray());
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Correct());
        await File.WriteAllBytesAsync(physical, bytes);
        var correctionCount = await db.AuditEntries.CountAsync(e => e.Action == "InvoiceNumberCorrected");
        Assert.AreEqual(0, correctionCount);
        await Correct();
        var saved = await db.SupplierInvoices.AsNoTracking().SingleAsync(i => i.Id == invoice.Id);
        Assert.AreEqual("INV-CORRECT", saved.InvoiceNumber);
        Assert.AreEqual("INV-CORRECT", (await db.SupplierInvoicePreparations.AsNoTracking().SingleAsync(p => p.AttachmentId == attachment.Id)).InvoiceNumber);
        Assert.AreEqual(originalDate, saved.IssueDate);
        Assert.AreEqual(originalAmount, saved.GrossAmount);
        Assert.AreEqual(originalHash, (await db.Attachments.AsNoTracking().SingleAsync(a => a.Id == attachment.Id)).Sha256);
        Assert.AreEqual(reviewNote, saved.ReviewNote);
        Assert.AreEqual(registeredAt, saved.RegisteredAt);
        Assert.AreEqual(reviewer.Id, saved.RegisteredById);
        Assert.IsTrue(saved.IsUatSimulation);
        var audit = await db.AuditEntries.SingleAsync(e => e.TargetId == invoice.Id.ToString() && e.Action == "InvoiceNumberCorrected");
        StringAssert.Contains(audit.BeforeJson!, "INV-1");
        StringAssert.Contains(audit.AfterJson!, "INV-CORRECT");
        Assert.AreEqual(reviewer.Id, audit.ActorId);
        var prepAudit = await db.AuditEntries.SingleAsync(e => e.Action == "InvoiceNumberCorrectedByFinance");
        Assert.AreEqual(reviewer.Id, prepAudit.ActorId);
        Assert.AreEqual(audit.CorrelationId, prepAudit.CorrelationId);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Correct(number: "INV-NEXT", oldNumber: "INV-CORRECT"));
    }

    [TestMethod]
    public void CorrectionEndpointsRequireFinancePolicyAndPostAntiforgery()
    {
        var methods = typeof(Aiursoft.EmployeeCenter.Controllers.SupplierInvoicesController).GetMethods()
            .Where(m => m.Name == "CorrectNumber").ToList();
        Assert.HasCount(2, methods);
        foreach (var method in methods)
            Assert.IsTrue(method.GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), true)
                .Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>()
                .Any(a => a.Policy == Aiursoft.EmployeeCenter.Authorization.AppPermissionNames.CanRegisterSupplierInvoices));
        Assert.IsTrue(methods.Single(m => m.GetCustomAttributes(typeof(Microsoft.AspNetCore.Mvc.HttpPostAttribute), true).Length > 0)
            .GetCustomAttributes(typeof(Microsoft.AspNetCore.Mvc.ValidateAntiForgeryTokenAttribute), true).Length > 0);
    }

}
