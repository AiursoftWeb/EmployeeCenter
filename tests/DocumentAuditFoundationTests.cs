using System.Security.Cryptography;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Documents;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.EmployeeCenter.Services.Idempotency;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Services.ProjectManagement;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Caching.Memory;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class DocumentAuditFoundationTests
{
    private SqliteConnection _connection = null!;
    private SqliteContext _db = null!;
    private StorageService _storage = null!;
    private AttachmentService _attachments = null!;
    private string _storagePath = null!;
    private User _owner = null!;
    private User _outsider = null!;
    private Project _project = null!;

    [TestInitialize]
    public async Task Initialize()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        await _connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteContext>()
            .UseSqlite(_connection)
            .Options;
        _db = new SqliteContext(options);
        await _db.Database.EnsureCreatedAsync();

        _owner = new User
        {
            Id = "attachment-owner",
            UserName = "attachment-owner",
            DisplayName = "Attachment Owner",
            AvatarRelativePath = User.DefaultAvatarPath
        };
        _outsider = new User
        {
            Id = "attachment-outsider",
            UserName = "attachment-outsider",
            DisplayName = "Attachment Outsider",
            AvatarRelativePath = User.DefaultAvatarPath
        };
        var customer = new Customer { Code = "ATTACHMENT-CUSTOMER", LegalName = "Attachment Customer", CompanyEntity = new CompanyEntity { CompanyName = "Test Customer Company", EntityCode = $"TEST-CUSTOMER-{Guid.NewGuid():N}", CustomerCode = $"TEST-CUSTOMER-{Guid.NewGuid():N}", CanBeCustomer = true, IsActive = true } };
        _project = new Project
        {
            Code = "PRJ-2026-7001",
            Name = "Attachment Project",
            Type = ProjectType.SoftwareDevelopment,
            Customer = customer,
            CreatedById = _owner.Id
        };
        _db.AddRange(_owner, _outsider, _project);
        await _db.SaveChangesAsync();

        _storagePath = Path.Combine(Directory.GetCurrentDirectory(), "EmployeeCenterDocuments_" + Guid.NewGuid().ToString("N"));
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:Path"] = _storagePath })
            .Build();
        var folders = new FeatureFoldersProvider(new StorageRootPathProvider(configuration));
        var locks = new FileLockProvider(new MemoryCache(new MemoryCacheOptions()));
        _storage = new StorageService(folders, locks, new EphemeralDataProtectionProvider(), configuration);
        var audit = new AuditService(_db);
        var outbox = new OutboxService(_db);
        var access = new AttachmentAccessService(_db, new ProjectQueryService(_db));
        _attachments = new AttachmentService(_db, _storage, access, audit, outbox);
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
        if (Directory.Exists(_storagePath))
        {
            Directory.Delete(_storagePath, recursive: true);
        }
    }

    [TestMethod]
    public async Task SameHashUploadRestoresMissingContractOriginalWithoutNewLinkOrApproval()
    {
        _project.ManagerId = _owner.Id;
        var contract = new PurchaseContract
        {
            ContractNo = "RESTORE-TEST", Name = "Restore test", ProjectId = _project.Id, CreatedById = _owner.Id,
            BuyerCompanyEntityId = _project.Customer!.CompanyEntity!.Id,
            Supplier = new Supplier { Code = "RESTORE-SUP", LegalName = "Restore supplier" }, Currency = "CNY"
        };
        _db.PurchaseContracts.Add(contract);
        await _db.SaveChangesAsync();
        async Task<Attachment> Upload(string name, string content)
        {
            var path = $"business-attachments/{_owner.Id}/{name}.pdf";
            await using (var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(content)))
                await _storage.SaveFromStream(path, stream, true);
            return await _attachments.RegisterExistingAsync(path, AttachmentStorageArea.Vault, name + ".pdf", "application/pdf", _owner);
        }
        var access = new AttachmentAccessContext(CanCreatePurchaseContracts: true);
        var original = await Upload("original", "original bytes");
        var link = await _attachments.LinkAsync(original.Id, AttachmentOwnerType.PurchaseContract,
            contract.Id.ToString(), AttachmentCategory.Contract, _owner, access);
        var originalPath = _storage.GetFilePhysicalPath(original.StoragePath, true);
        File.Delete(originalPath);
        var replacement = await Upload("replacement", "original bytes");
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => _attachments.RestoreMissingPurchaseContractEvidenceAsync(
            replacement.Id, contract.Id, AttachmentCategory.Contract, _outsider, access));
        Assert.IsFalse(File.Exists(originalPath));
        var different = await Upload("different", "different bytes");
        Assert.IsNull(await _attachments.RestoreMissingPurchaseContractEvidenceAsync(
            different.Id, contract.Id, AttachmentCategory.Contract, _owner, access));
        Assert.IsFalse(File.Exists(originalPath));
        await File.WriteAllTextAsync(_storage.GetFilePhysicalPath(replacement.StoragePath, true), "tampered");
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _attachments.RestoreMissingPurchaseContractEvidenceAsync(
            replacement.Id, contract.Id, AttachmentCategory.Contract, _owner, access));
        Assert.IsFalse(File.Exists(originalPath));
        await File.WriteAllTextAsync(_storage.GetFilePhysicalPath(replacement.StoragePath, true), "original bytes");
        var restored = await _attachments.RestoreMissingPurchaseContractEvidenceAsync(
            replacement.Id, contract.Id, AttachmentCategory.Contract, _owner, access);
        Assert.AreEqual(link.Id, restored!.Id);
        Assert.AreEqual("original bytes", await File.ReadAllTextAsync(originalPath));
        Assert.AreEqual(1, await _db.AttachmentLinks.CountAsync());
        Assert.AreEqual(1, await _db.AuditEntries.CountAsync(item => item.Action == "AttachmentFileRestored"));
        Assert.AreEqual(PurchaseContractStatus.Draft, contract.Status);
        Assert.IsNull(contract.ConfirmationSubmittedAt);
        Assert.IsNull(await _attachments.RestoreMissingPurchaseContractEvidenceAsync(
            replacement.Id, contract.Id, AttachmentCategory.Contract, _owner, access));
        await File.WriteAllTextAsync(originalPath, "do not overwrite corrupt existing bytes");
        Assert.IsNull(await _attachments.RestoreMissingPurchaseContractEvidenceAsync(
            replacement.Id, contract.Id, AttachmentCategory.Contract, _owner, access));
        Assert.AreEqual("do not overwrite corrupt existing bytes", await File.ReadAllTextAsync(originalPath));
    }

    [TestMethod]
    public async Task RegisterLinkAndAuthorizeVaultAttachment()
    {
        const string content = "invoice-content";
        var logicalPath = $"business-attachments/{_owner.Id}/invoice.txt";
        await using (var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(content)))
        {
            await _storage.SaveFromStream(logicalPath, stream, isVault: true);
        }

        var attachment = await _attachments.RegisterExistingAsync(
            logicalPath,
            AttachmentStorageArea.Vault,
            "invoice.txt",
            "text/plain",
            _owner);
        await _attachments.LinkAsync(
            attachment.Id,
            AttachmentOwnerType.Project,
            _project.Id.ToString(),
            AttachmentCategory.Invoice,
            _owner,
            new AttachmentAccessContext());
        var url = await _attachments.GetAuthorizedDownloadUrlAsync(
            attachment.Id,
            AttachmentOwnerType.Project,
            _project.Id.ToString(),
            _owner,
            new AttachmentAccessContext());

        var expectedHash = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content))).ToLowerInvariant();
        Assert.AreEqual(expectedHash, attachment.Sha256);
        Assert.AreEqual(content.Length, attachment.Size);
        Assert.Contains("/download-private/", url);
        Assert.Contains("token=", url);
        Assert.AreEqual(2, await _db.AuditEntries.CountAsync());
        Assert.AreEqual(2, await _db.OutboxMessages.CountAsync());
        var registeredMessage = await _db.OutboxMessages.SingleAsync(message => message.Type == "AttachmentRegistered");
        Assert.Contains(attachment.Id.ToString(), registeredMessage.PayloadJson);
    }

    [TestMethod]
    public async Task SameContentCannotBeLinkedAcrossProjectAndRequirementsButOtherProjectsAreAllowed()
    {
        var otherProject = new Project
        {
            Code = "PRJ-2026-7002", Name = "Other project", Type = ProjectType.Internal,
            CustomerId = _project.CustomerId, CreatedById = _owner.Id
        };
        _db.Projects.Add(otherProject);
        await _db.SaveChangesAsync();
        var requirement = new Requirement
        {
            Title = "Evidence", Content = "Evidence", ProjectId = _project.Id,
            SubmitterId = _owner.Id
        };
        _db.Requirements.Add(requirement);
        await _db.SaveChangesAsync();
        async Task<Attachment> Upload(string name)
        {
            var path = $"business-attachments/{_owner.Id}/{name}";
            await using (var stream = new MemoryStream("identical bytes"u8.ToArray()))
                await _storage.SaveFromStream(path, stream, isVault: true);
            return await _attachments.RegisterExistingAsync(path, AttachmentStorageArea.Vault, name, "text/plain", _owner);
        }

        var first = await Upload("first.txt");
        var second = await Upload("second.txt");
        var original = await _attachments.LinkAsync(first.Id, AttachmentOwnerType.Project,
            _project.Id.ToString(), AttachmentCategory.General, _owner, new AttachmentAccessContext());
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _attachments.LinkAsync(
            second.Id, AttachmentOwnerType.Requirement, requirement.Id.ToString(),
            AttachmentCategory.General, _owner, new AttachmentAccessContext()));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _attachments.LinkAsync(
            first.Id, AttachmentOwnerType.Requirement, requirement.Id.ToString(),
            AttachmentCategory.General, _owner, new AttachmentAccessContext()));
        Assert.AreEqual(original.Id, (await _attachments.LinkAsync(first.Id, AttachmentOwnerType.Project,
            _project.Id.ToString(), AttachmentCategory.General, _owner, new AttachmentAccessContext())).Id);
        await _attachments.LinkAsync(second.Id, AttachmentOwnerType.Project, otherProject.Id.ToString(),
            AttachmentCategory.General, _owner, new AttachmentAccessContext());
        Assert.AreEqual(2, await _db.AttachmentLinks.CountAsync(link => link.RemovedAt == null));
        Assert.AreEqual(2, await _db.Attachments.CountAsync());

        var unassigned = new Requirement { Title = "Standalone", Content = "Standalone", SubmitterId = _owner.Id };
        _db.Requirements.Add(unassigned);
        await _db.SaveChangesAsync();
        var third = await Upload("third.txt");
        await _attachments.LinkAsync(first.Id, AttachmentOwnerType.Requirement, unassigned.Id.ToString(),
            AttachmentCategory.General, _owner, new AttachmentAccessContext());
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _attachments.LinkAsync(
            third.Id, AttachmentOwnerType.Requirement, unassigned.Id.ToString(),
            AttachmentCategory.General, _owner, new AttachmentAccessContext()));
    }

    [TestMethod]
    public async Task RemovedHistoricalDuplicateIsPreservedAndDoesNotBlockNewLink()
    {
        var first = new Attachment { StoragePath = "historical/first", OriginalFileName = "first.txt", Sha256 = new string('a', 64) };
        var second = new Attachment { StoragePath = "historical/second", OriginalFileName = "second.txt", Sha256 = first.Sha256, UploadedById = _owner.Id };
        _db.Attachments.AddRange(first, second);
        _db.AttachmentLinks.Add(new AttachmentLink
        {
            Attachment = first, OwnerType = AttachmentOwnerType.Project, OwnerId = _project.Id.ToString(),
            RemovedAt = DateTime.UtcNow
        });
        await _db.SaveChangesAsync();
        await _attachments.LinkAsync(second.Id, AttachmentOwnerType.Project, _project.Id.ToString(),
            AttachmentCategory.General, _owner, new AttachmentAccessContext());
        Assert.AreEqual(2, await _db.AttachmentLinks.CountAsync());
        Assert.AreEqual(1, await _db.AttachmentLinks.CountAsync(link => link.RemovedAt != null));
        Assert.AreEqual(2, await _db.Attachments.CountAsync());
        Assert.IsTrue(await _db.AuditEntries.AnyAsync(entry => entry.Action == "AttachmentLinked"));
    }

    [TestMethod]
    public async Task CannotRegisterFileOutsideCurrentUserUploadArea()
    {
        const string logicalPath = "business-attachments/someone-else/private.txt";
        await using (var stream = new MemoryStream("content"u8.ToArray()))
        {
            await _storage.SaveFromStream(logicalPath, stream, isVault: true);
        }

        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
            _attachments.RegisterExistingAsync(
                logicalPath,
                AttachmentStorageArea.Vault,
                "private.txt",
                "text/plain",
                _owner));
    }

    [TestMethod]
    public async Task OutsiderCannotLinkOrDownloadProjectAttachment()
    {
        var logicalPath = $"business-attachments/{_owner.Id}/private.txt";
        await using (var stream = new MemoryStream("private"u8.ToArray()))
        {
            await _storage.SaveFromStream(logicalPath, stream, isVault: true);
        }
        var attachment = await _attachments.RegisterExistingAsync(
            logicalPath,
            AttachmentStorageArea.Vault,
            "private.txt",
            "text/plain",
            _owner);

        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
            _attachments.LinkAsync(
                attachment.Id,
                AttachmentOwnerType.Project,
                _project.Id.ToString(),
                AttachmentCategory.General,
                _outsider,
                new AttachmentAccessContext()));
    }

    [TestMethod]
    public async Task AuditEntriesCannotBeChangedOrDeleted()
    {
        var entry = new AuditEntry
        {
            TargetType = "Project",
            TargetId = _project.Code,
            Action = "Created"
        };
        _db.AuditEntries.Add(entry);
        await _db.SaveChangesAsync();

        _db.Entry(entry).Property(nameof(AuditEntry.Action)).CurrentValue = "Tampered";
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _db.SaveChangesAsync());
        _db.Entry(entry).State = EntityState.Unchanged;
        _db.AuditEntries.Remove(entry);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _db.SaveChangesAsync());
    }

    [TestMethod]
    public async Task IdempotencyKeyCanOnlyRepresentOneRequest()
    {
        var service = new IdempotencyService(_db);
        var first = await service.BeginAsync("Project.Create", "request-1", _owner.Id, "payload-a", TimeSpan.FromHours(1));
        var repeated = await service.BeginAsync("Project.Create", "request-1", _owner.Id, "payload-a", TimeSpan.FromHours(1));

        Assert.IsTrue(first.Acquired);
        Assert.IsFalse(repeated.Acquired);
        Assert.AreEqual(first.Record.Id, repeated.Record.Id);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            service.CompleteAsync(repeated, "{}"));
        await service.CompleteAsync(first, "{\"id\":1}");
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            service.BeginAsync("Project.Create", "request-1", _owner.Id, "payload-b", TimeSpan.FromHours(1)));
    }

    [TestMethod]
    public async Task ExpiredIdempotencyKeyCanBeReacquired()
    {
        var expired = new IdempotencyRecord
        {
            Scope = "Project.Create",
            Key = "expired-key",
            ActorId = _owner.Id,
            RequestHash = new string('a', 64),
            ExpiresAt = DateTime.UtcNow.AddMinutes(-1)
        };
        _db.IdempotencyRecords.Add(expired);
        await _db.SaveChangesAsync();

        var service = new IdempotencyService(_db);
        var acquisition = await service.BeginAsync(
            "Project.Create",
            "expired-key",
            _owner.Id,
            "new-payload",
            TimeSpan.FromHours(1));

        Assert.IsTrue(acquisition.Acquired);
        Assert.AreNotEqual(expired.Id, acquisition.Record.Id);
    }

    [TestMethod]
    public async Task AttachmentOwnerIdsAreNormalized()
    {
        var attachment = new Attachment
        {
            StoragePath = $"business-attachments/{_owner.Id}/normalized.txt",
            OriginalFileName = "normalized.txt",
            ContentType = "text/plain",
            Size = 1,
            Sha256 = new string('c', 64),
            UploadedById = _owner.Id
        };
        _db.Attachments.Add(attachment);
        await _db.SaveChangesAsync();

        var link = await _attachments.LinkAsync(
            attachment.Id,
            AttachmentOwnerType.Project,
            $"00{_project.Id}",
            AttachmentCategory.General,
            _owner,
            new AttachmentAccessContext());

        Assert.AreEqual(_project.Id.ToString(), link.OwnerId);
    }

    [TestMethod]
    public async Task UserCannotRedistributeUnknownAttachment()
    {
        var attachment = new Attachment
        {
            StoragePath = $"business-attachments/{_owner.Id}/unknown.txt",
            OriginalFileName = "unknown.txt",
            ContentType = "text/plain",
            Size = 7,
            Sha256 = new string('b', 64),
            UploadedById = _owner.Id
        };
        var outsiderProject = new Project
        {
            Code = "PRJ-2026-7002",
            Name = "Outsider Project",
            Type = ProjectType.Internal,
            CustomerId = _project.CustomerId,
            CreatedById = _outsider.Id
        };
        _db.AddRange(attachment, outsiderProject);
        await _db.SaveChangesAsync();

        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
            _attachments.LinkAsync(
                attachment.Id,
                AttachmentOwnerType.Project,
                outsiderProject.Id.ToString(),
                AttachmentCategory.General,
                _outsider,
                new AttachmentAccessContext()));
    }
}
