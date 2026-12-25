using System.Data;
using System.Security.Cryptography;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;

namespace Aiursoft.EmployeeCenter.Services.Documents;

public class AttachmentService(
    EmployeeCenterDbContext dbContext,
    StorageService storageService,
    AttachmentAccessService accessService,
    AuditService auditService,
    OutboxService outboxService) : IScopedDependency
{
    public async Task<Attachment> RegisterExistingAsync(
        string storagePath,
        AttachmentStorageArea storageArea,
        string originalFileName,
        string? contentType,
        User actor,
        CancellationToken cancellationToken = default)
    {
        if (storageArea != AttachmentStorageArea.Vault)
        {
            throw new InvalidOperationException("Business attachments must be stored in the vault.");
        }
        var normalizedStoragePath = storagePath.Replace('\\', '/');
        var expectedPrefix = $"business-attachments/{actor.Id}/";
        if (!normalizedStoragePath.StartsWith(expectedPrefix, StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("The attachment is outside the current user's upload area.");
        }
        var normalizedOriginalFileName = originalFileName.Replace('\\', '/');
        if (string.IsNullOrWhiteSpace(originalFileName) ||
            normalizedOriginalFileName != Path.GetFileName(normalizedOriginalFileName) ||
            originalFileName.Any(char.IsControl))
        {
            throw new ArgumentException("A valid original file name is required.", nameof(originalFileName));
        }

        var isVault = true;
        var physicalPath = storageService.GetFilePhysicalPath(storagePath, isVault);
        if (!File.Exists(physicalPath))
        {
            throw new FileNotFoundException("The uploaded file does not exist.", storagePath);
        }

        if (await dbContext.Attachments.AnyAsync(attachment =>
                attachment.StorageArea == storageArea && attachment.StoragePath == normalizedStoragePath,
                cancellationToken))
        {
            throw new InvalidOperationException("This stored file is already registered.");
        }

        var fileInfo = new FileInfo(physicalPath);
        await using var stream = new FileStream(physicalPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken)).ToLowerInvariant();
        var attachment = new Attachment
        {
            StorageArea = storageArea,
            StoragePath = normalizedStoragePath,
            OriginalFileName = normalizedOriginalFileName,
            ContentType = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType,
            Size = fileInfo.Length,
            Sha256 = hash,
            UploadedById = actor.Id,
            UploadedByDisplayName = actor.DisplayName
        };
        dbContext.Attachments.Add(attachment);
        auditService.Append("Attachment", attachment.Id.ToString(), "Registered", actor, after: new
        {
            attachment.StorageArea,
            attachment.StoragePath,
            attachment.OriginalFileName,
            attachment.Size,
            attachment.Sha256
        });
        outboxService.Enqueue("AttachmentRegistered", new
        {
            AttachmentId = attachment.Id,
            attachment.StoragePath,
            attachment.Sha256,
            attachment.Size
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        return attachment;
    }

    public async Task<AttachmentLink?> RestoreMissingPurchaseContractEvidenceAsync(
        Guid uploadedAttachmentId, Guid contractId, AttachmentCategory category, User actor,
        AttachmentAccessContext access, CancellationToken cancellationToken = default)
    {
        var ownerId = contractId.ToString();
        if (!await accessService.CanLinkOwnerAsync(AttachmentOwnerType.PurchaseContract, ownerId, actor, access, cancellationToken))
            throw new UnauthorizedAccessException("The current user cannot access the attachment owner.");
        if (!await dbContext.PurchaseContracts.AnyAsync(item => item.Id == contractId &&
                item.Status == PurchaseContractStatus.Draft && item.ConfirmationAssigneeId == null, cancellationToken))
            throw new InvalidOperationException("Only unsubmitted draft evidence can be restored.");
        var uploaded = await dbContext.Attachments.SingleAsync(item => item.Id == uploadedAttachmentId, cancellationToken);
        if (uploaded.UploadedById != actor.Id || uploaded.DeletedAt != null ||
            !uploaded.StoragePath.StartsWith($"business-attachments/{actor.Id}/", StringComparison.Ordinal) ||
            !ProcurementEvidenceFilePolicy.IsAllowedFileName(uploaded.OriginalFileName) ||
            uploaded.StorageArea != AttachmentStorageArea.Vault || uploaded.ScanStatus == AttachmentScanStatus.Rejected ||
            uploaded.Size is <= 0 or > 20 * 1024 * 1024)
            throw new UnauthorizedAccessException("A valid upload owned by the current user is required.");
        var candidates = await dbContext.AttachmentLinks.Include(link => link.Attachment)
            .Where(link => link.OwnerType == AttachmentOwnerType.PurchaseContract && link.OwnerId.ToLower() == ownerId &&
                link.Category == category && link.RemovedAt == null && link.AttachmentId != uploadedAttachmentId &&
                link.Attachment != null && link.Attachment.DeletedAt == null &&
                link.Attachment.StorageArea == AttachmentStorageArea.Vault && link.Attachment.ScanStatus != AttachmentScanStatus.Rejected &&
                link.Attachment.Size == uploaded.Size && link.Attachment.Sha256 == uploaded.Sha256)
            .ToListAsync(cancellationToken);
        var missing = candidates.Where(link => !File.Exists(storageService.GetFilePhysicalPath(link.Attachment!.StoragePath, true))).ToList();
        if (missing.Count == 0) return null;

        await using var source = new FileStream(storageService.GetFilePhysicalPath(uploaded.StoragePath, true),
            FileMode.Open, FileAccess.Read, FileShare.Read);
        if (source.Length != uploaded.Size || !string.Equals(
                Convert.ToHexString(await SHA256.HashDataAsync(source, cancellationToken)), uploaded.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Uploaded original integrity check failed; 重新上传原件后重试。");
        foreach (var link in missing)
        {
            var original = link.Attachment!;
            var destination = storageService.GetFilePhysicalPath(original.StoragePath, true);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            var staging = destination + ".restore-" + Guid.NewGuid().ToString("N");
            try
            {
                source.Position = 0;
                await using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await source.CopyToAsync(output, cancellationToken);
                await using (var verification = File.OpenRead(staging))
                {
                    if (verification.Length != original.Size || !string.Equals(
                            Convert.ToHexString(await SHA256.HashDataAsync(verification, cancellationToken)), original.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Restored original integrity check failed.");
                }
                File.Move(staging, destination, overwrite: false);
            }
            finally
            {
                if (File.Exists(staging)) File.Delete(staging);
            }
            auditService.Append("PurchaseContract", ownerId, "AttachmentFileRestored", actor,
                metadata: new { AttachmentId = original.Id, UploadedAttachmentId = uploaded.Id, original.Size, original.Sha256 });
        }
        await dbContext.SaveChangesAsync(cancellationToken);
        return missing[0];
    }

    public async Task<AttachmentLink> LinkAsync(
        Guid attachmentId,
        AttachmentOwnerType ownerType,
        string ownerId,
        AttachmentCategory category,
        User actor,
        AttachmentAccessContext access,
        CancellationToken cancellationToken = default)
    {
        ownerId = NormalizeOwnerId(ownerType, ownerId);
        if (category == AttachmentCategory.Invoice && ownerType == AttachmentOwnerType.PurchaseOrder)
        {
            throw new InvalidOperationException("Purchase order invoice evidence must be registered through independent AP review.");
        }
        var attachment = await dbContext.Attachments.SingleOrDefaultAsync(item => item.Id == attachmentId, cancellationToken)
            ?? throw new KeyNotFoundException("Attachment not found.");
        if (attachment.DeletedAt.HasValue)
        {
            throw new InvalidOperationException("Deleted attachments cannot be linked.");
        }
        if (!await accessService.OwnerExistsAsync(ownerType, ownerId, cancellationToken))
        {
            throw new InvalidOperationException("The attachment owner does not exist or is not supported yet.");
        }
        var actorOwnsAttachment = attachment.UploadedById == actor.Id;
        var actorCanReadExistingLink = false;
        if (!actorOwnsAttachment)
        {
            var existingLinks = await dbContext.AttachmentLinks.AsNoTracking()
                .Where(link => link.AttachmentId == attachmentId && link.RemovedAt == null)
                .Select(link => new { link.OwnerType, link.OwnerId })
                .Distinct()
                .ToListAsync(cancellationToken);
            foreach (var existingLink in existingLinks)
            {
                if (await accessService.CanReadOwnerAsync(
                        existingLink.OwnerType,
                        existingLink.OwnerId,
                        actor,
                        access,
                        cancellationToken))
                {
                    actorCanReadExistingLink = true;
                    break;
                }
            }
        }
        if (!actorOwnsAttachment && !actorCanReadExistingLink)
        {
            throw new UnauthorizedAccessException("The current user is not authorized to redistribute this attachment.");
        }
        if (!await accessService.CanLinkOwnerAsync(ownerType, ownerId, actor, access, cancellationToken))
        {
            throw new UnauthorizedAccessException("The current user cannot access the attachment owner.");
        }

        if (ownerType is AttachmentOwnerType.Project or AttachmentOwnerType.Requirement)
        {
            await using var transaction = dbContext.Database.IsRelational()
                ? await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken)
                : null;
            var projectId = ownerType == AttachmentOwnerType.Project
                ? int.Parse(ownerId)
                : await dbContext.Requirements.AsNoTracking()
                    .Where(requirement => requirement.Id == int.Parse(ownerId))
                    .Select(requirement => requirement.ProjectId)
                    .SingleAsync(cancellationToken);
            if (!projectId.HasValue && ownerType == AttachmentOwnerType.Requirement)
            {
                if (await dbContext.AttachmentLinks.AsNoTracking().AnyAsync(link =>
                        link.RemovedAt == null && link.OwnerType == AttachmentOwnerType.Requirement &&
                        link.OwnerId == ownerId && link.Attachment != null &&
                        link.Attachment.DeletedAt == null && link.Attachment.Sha256 == attachment.Sha256 &&
                        !(link.AttachmentId == attachmentId && link.Category == category), cancellationToken))
                {
                    throw new InvalidOperationException("This file content is already attached to this requirement.");
                }
            }
            if (projectId.HasValue)
            {
                var requirementIds = await dbContext.Requirements.AsNoTracking()
                    .Where(requirement => requirement.ProjectId == projectId)
                    .Select(requirement => requirement.Id.ToString())
                    .ToListAsync(cancellationToken);
                var duplicate = await dbContext.AttachmentLinks.AsNoTracking()
                    .Where(link => link.RemovedAt == null && link.Attachment != null &&
                        link.Attachment.DeletedAt == null && link.Attachment.Sha256 == attachment.Sha256 &&
                        !(link.AttachmentId == attachmentId && link.OwnerType == ownerType &&
                          link.OwnerId == ownerId && link.Category == category) &&
                        ((link.OwnerType == AttachmentOwnerType.Project && link.OwnerId == projectId.Value.ToString()) ||
                         (link.OwnerType == AttachmentOwnerType.Requirement && requirementIds.Contains(link.OwnerId))))
                    .AnyAsync(cancellationToken);
                if (duplicate)
                {
                    throw new InvalidOperationException("This file content is already attached to this project or one of its requirements.");
                }
            }

            var result = await LinkToOwnerAsync(attachmentId, ownerType, ownerId, category, actor, cancellationToken);
            if (transaction != null) await transaction.CommitAsync(cancellationToken);
            return result;
        }
        return await LinkToOwnerAsync(attachmentId, ownerType, ownerId, category, actor, cancellationToken);
    }

    private async Task<AttachmentLink> LinkToOwnerAsync(
        Guid attachmentId,
        AttachmentOwnerType ownerType,
        string ownerId,
        AttachmentCategory category,
        User actor,
        CancellationToken cancellationToken)
    {
        var existing = await dbContext.AttachmentLinks.SingleOrDefaultAsync(link =>
            link.AttachmentId == attachmentId &&
            link.OwnerType == ownerType &&
            link.OwnerId == ownerId &&
            link.Category == category,
            cancellationToken);
        if (existing != null)
        {
            if (existing.RemovedAt.HasValue)
            {
                existing.RemovedAt = null;
                auditService.Append(ownerType.ToString(), ownerId.ToString(), "AttachmentRelinked", actor, metadata: new
                {
                    AttachmentId = attachmentId,
                    Category = category.ToString()
                });
                outboxService.Enqueue("AttachmentRelinked", new
                {
                    AttachmentId = attachmentId,
                    OwnerType = ownerType.ToString(),
                    OwnerId = ownerId,
                    Category = category.ToString()
                });
                await dbContext.SaveChangesAsync(cancellationToken);
            }
            return existing;
        }

        var link = new AttachmentLink
        {
            AttachmentId = attachmentId,
            OwnerType = ownerType,
            OwnerId = ownerId,
            Category = category,
            CreatedById = actor.Id,
            CreatedByDisplayName = actor.DisplayName
        };
        dbContext.AttachmentLinks.Add(link);
        auditService.Append(ownerType.ToString(), ownerId.ToString(), "AttachmentLinked", actor, metadata: new
        {
            AttachmentId = attachmentId,
            Category = category.ToString()
        });
        outboxService.Enqueue("AttachmentLinked", new
        {
            AttachmentId = attachmentId,
            OwnerType = ownerType.ToString(),
            OwnerId = ownerId,
            Category = category.ToString()
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        return link;
    }

    public async Task UnlinkDraftPurchaseContractAsync(Guid contractId, long linkId, long expectedVersion,
        string reason, User actor, AttachmentAccessContext access, CancellationToken cancellationToken = default)
    {
        if (!access.CanCreatePurchaseContracts || string.IsNullOrWhiteSpace(actor.Id))
            throw new UnauthorizedAccessException("Purchase contract management permission is required.");
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 1000)
            throw new InvalidOperationException("An unlink reason (up to 1000 characters) is required.");
        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken) : null;
        var contract = await dbContext.PurchaseContracts.SingleOrDefaultAsync(item => item.Id == contractId, cancellationToken)
            ?? throw new KeyNotFoundException("Purchase contract not found.");
        if (contract.CreatedById != actor.Id || !await dbContext.Projects.AnyAsync(project => project.Id == contract.ProjectId && project.ManagerId == actor.Id, cancellationToken))
            throw new UnauthorizedAccessException("Only the creating project manager can change contract evidence.");
        if (contract.Version != expectedVersion) throw new DbUpdateConcurrencyException("Contract changed; reload.");
        if (contract.Status != PurchaseContractStatus.Draft || contract.ConfirmationAssigneeId != null || (contract.UsesDutyWorkflow && contract.DutyStage != ProcurementDutyStage.Draft && contract.DutyStage != ProcurementDutyStage.Returned) ||
            contract.ArchiveContractId != null ||
            await dbContext.PurchaseOrders.AnyAsync(item => item.PurchaseContractId == contractId, cancellationToken) ||
            await dbContext.PurchaseContractPaymentMilestones.AnyAsync(item => item.PurchaseContractId == contractId, cancellationToken))
            throw new InvalidOperationException("Only unsubmitted, unarchived draft evidence without orders or payment milestones can be unlinked.");
        var link = await dbContext.AttachmentLinks.SingleOrDefaultAsync(item => item.Id == linkId &&
            item.OwnerType == AttachmentOwnerType.PurchaseContract && item.OwnerId.ToLower() == contractId.ToString() &&
            item.RemovedAt == null, cancellationToken) ?? throw new KeyNotFoundException("Attachment link not found.");
        if (dbContext.Database.IsRelational())
        {
            var updated = await dbContext.PurchaseContracts.Where(item => item.Id == contractId && item.Version == expectedVersion &&
                item.Status == PurchaseContractStatus.Draft && item.ConfirmationAssigneeId == null && (!item.UsesDutyWorkflow || item.DutyStage == ProcurementDutyStage.Draft || item.DutyStage == ProcurementDutyStage.Returned) && item.ArchiveContractId == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.Version, expectedVersion + 1), cancellationToken);
            if (updated != 1) throw new DbUpdateConcurrencyException("Contract changed; reload.");
            var version = dbContext.Entry(contract).Property(item => item.Version);
            version.CurrentValue = version.OriginalValue = expectedVersion + 1;
            version.IsModified = false;
        }
        contract.UpdateTime = DateTime.UtcNow;
        link.RemovedAt = DateTime.UtcNow;
        auditService.Append("PurchaseContract", contractId.ToString(), "DraftAttachmentUnlinked", actor,
            metadata: new { LinkId = link.Id, link.AttachmentId, Category = link.Category.ToString(), Reason = reason.Trim(), link.RemovedAt });
        outboxService.Enqueue("PurchaseContractDraftAttachmentUnlinked", new
            { ContractId = contractId, LinkId = link.Id, link.AttachmentId, ActorId = actor.Id, Reason = reason.Trim(), link.RemovedAt });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task<(string PhysicalPath, string ContentType)?> GetVerifiedProcurementPreviewAsync(
        Guid attachmentId,
        AttachmentOwnerType ownerType,
        string ownerId,
        User user,
        AttachmentAccessContext access,
        CancellationToken cancellationToken = default)
    {
        if (!IsProcurementEvidenceOwner(ownerType)) return null;
        ownerId = NormalizeOwnerId(ownerType, ownerId);
        if (!await accessService.CanReadOwnerAsync(ownerType, ownerId, user, access, cancellationToken)) return null;

        var attachment = await dbContext.Attachments.AsNoTracking()
            .Where(item => item.Id == attachmentId && item.DeletedAt == null &&
                item.StorageArea == AttachmentStorageArea.Vault && item.ScanStatus != AttachmentScanStatus.Rejected &&
                item.Links.Any(link => link.OwnerType == ownerType && link.OwnerId.ToLower() == ownerId && link.RemovedAt == null))
            .SingleOrDefaultAsync(cancellationToken);
        if (attachment is null || !ProcurementEvidenceFilePolicy.IsInlinePreviewable(attachment.OriginalFileName)) return null;

        try
        {
            var path = storageService.GetFilePhysicalPath(attachment.StoragePath, isVault: true);
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var extension = Path.GetExtension(attachment.OriginalFileName).ToLowerInvariant();
            if (extension == ".pdf")
            {
                var signature = new byte[5];
                var count = await stream.ReadAtLeastAsync(signature, signature.Length, throwOnEndOfStream: false, cancellationToken: cancellationToken);
                return count == signature.Length && signature.AsSpan().SequenceEqual("%PDF-"u8) ? (path, "application/pdf") : null;
            }

            using var codec = SKCodec.Create(stream);
            var expectedFormat = extension == ".png" ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg;
            const long maxPreviewPixels = 25_000_000;
            if (codec is null || codec.EncodedFormat != expectedFormat || codec.Info.Width <= 0 || codec.Info.Height <= 0 ||
                (long)codec.Info.Width * codec.Info.Height > maxPreviewPixels) return null;

            using var bitmap = new SKBitmap();
            if (!bitmap.TryAllocPixels(codec.Info.WithColorType(SKColorType.Rgba8888)) ||
                codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success) return null;
            return (path, expectedFormat == SKEncodedImageFormat.Png ? "image/png" : "image/jpeg");
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsProcurementEvidenceOwner(AttachmentOwnerType ownerType) =>
        ownerType is AttachmentOwnerType.PurchaseContract or AttachmentOwnerType.PurchaseOrder or AttachmentOwnerType.DeliveryAcceptance;

    public async Task<string> GetAuthorizedDownloadUrlAsync(
        Guid attachmentId,
        AttachmentOwnerType ownerType,
        string ownerId,
        User user,
        AttachmentAccessContext access,
        CancellationToken cancellationToken = default)
    {
        ownerId = NormalizeOwnerId(ownerType, ownerId);
        var link = await dbContext.AttachmentLinks.AsNoTracking()
            .Include(item => item.Attachment)
            .Where(item =>
                item.AttachmentId == attachmentId &&
                item.OwnerType == ownerType &&
                item.OwnerId.ToLower() == ownerId.ToLower() &&
                item.RemovedAt == null)
            .OrderBy(item => item.Id)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Attachment link not found.");
        if (link.Attachment is null || link.Attachment.DeletedAt.HasValue ||
            (IsProcurementEvidenceOwner(ownerType) && link.Attachment.ScanStatus == AttachmentScanStatus.Rejected))
        {
            throw new KeyNotFoundException("Attachment not found.");
        }
        if (!await accessService.CanReadOwnerAsync(ownerType, ownerId, user, access, cancellationToken))
        {
            throw new UnauthorizedAccessException("The current user cannot access this attachment.");
        }

        return storageService.RelativePathToInternetUrl(
            link.Attachment.StoragePath,
            link.Attachment.StorageArea == AttachmentStorageArea.Vault,
            user.Id);
    }

    private static string NormalizeOwnerId(AttachmentOwnerType ownerType, string ownerId)
    {
        return ownerType switch
        {
            AttachmentOwnerType.Project or AttachmentOwnerType.Customer or AttachmentOwnerType.Requirement
                when int.TryParse(ownerId, out var intId) && intId > 0 => intId.ToString(),
            AttachmentOwnerType.ExpenseClaim or AttachmentOwnerType.SalesContract or AttachmentOwnerType.InvoiceApplication or
                AttachmentOwnerType.SalesInvoice or AttachmentOwnerType.PurchaseContract or AttachmentOwnerType.PurchaseOrder or AttachmentOwnerType.DeliveryAcceptance or
                AttachmentOwnerType.Receipt or AttachmentOwnerType.Receivable when Guid.TryParse(ownerId, out var guidId) => guidId.ToString(),
            _ => throw new ArgumentException("The attachment owner ID is invalid.", nameof(ownerId))
        };
    }
}
