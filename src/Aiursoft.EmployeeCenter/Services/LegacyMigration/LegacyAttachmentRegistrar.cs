using System.Security.Cryptography;
using System.Text;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.LegacyMigration;

public class LegacyAttachmentRegistrar(
    EmployeeCenterDbContext dbContext,
    StorageService storageService) : IScopedDependency
{
    public async Task<LegacyAttachmentResult> ValidateOrRegisterAsync(
        LegacyAttachmentCandidate candidate,
        IReadOnlyList<string> approvedRoots,
        User actor,
        bool apply,
        string? expectedFingerprint = null,
        CancellationToken cancellationToken = default)
    {
        if (approvedRoots.Count == 0)
            return Failure("ATTACHMENT_ROOT_NOT_CONFIGURED", "No approved legacy attachment root was supplied.", candidate.SourceField);

        string sourcePath;
        string approvedRoot;
        try
        {
            (sourcePath, approvedRoot) = ResolveApprovedSource(candidate.LegacyPath, approvedRoots);
        }
        catch (LegacyMigrationException exception)
        {
            return Failure(exception.Code, exception.Message, candidate.SourceField);
        }

        var sourcePathHash = LegacyMigrationHashing.Sha256(sourcePath);
        var approvedRootHash = LegacyMigrationHashing.Sha256(approvedRoot);
        if (!File.Exists(sourcePath))
            return Failure("ATTACHMENT_MISSING", $"The {candidate.SourceField} attachment is missing.", candidate.SourceField);

        string hash;
        long size;
        try
        {
            await using var stream = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            size = stream.Length;
            hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken)).ToLowerInvariant();
        }
        catch (UnauthorizedAccessException)
        {
            return Failure("ATTACHMENT_UNREADABLE", $"The {candidate.SourceField} attachment cannot be read.", candidate.SourceField);
        }
        catch (IOException)
        {
            return Failure("ATTACHMENT_UNREADABLE", $"The {candidate.SourceField} attachment cannot be read.", candidate.SourceField);
        }

        if (expectedFingerprint != null && !string.Equals(hash, expectedFingerprint, StringComparison.Ordinal))
            throw new LegacyMigrationException("ATTACHMENT_CHANGED", $"The {candidate.SourceField} attachment changed since validation.");
        if (apply && expectedFingerprint == null)
            return Failure("ATTACHMENT_EVIDENCE_REQUIRED", $"Dry-run hash evidence is required before copying {candidate.SourceField}.", candidate.SourceField);

        var existing = await dbContext.LegacyAttachmentRegistrations.AsNoTracking()
            .SingleOrDefaultAsync(registration =>
                registration.SourceSystem == candidate.SourceSystem &&
                registration.SourceType == candidate.SourceType &&
                registration.LegacyId == candidate.LegacyId &&
                registration.SourceField == candidate.SourceField,
                cancellationToken);
        if (existing != null)
        {
            if (existing.SourcePathHash != sourcePathHash || existing.FileSha256 != hash || existing.FileSize != size)
                return Failure("ATTACHMENT_CHANGED", $"The {candidate.SourceField} attachment differs from its registered evidence.", candidate.SourceField);
            var integrityError = await ValidateRegisteredIntegrityCoreAsync(existing, candidate, sourcePath, approvedRoot, cancellationToken);
            return integrityError ?? new LegacyAttachmentResult(true, true, existing.AttachmentId, hash, size, null, null,
                candidate.SourceField, SourcePathHash: sourcePathHash, ApprovedRootHash: approvedRootHash);
        }

        if (!apply)
            return new LegacyAttachmentResult(true, false, null, hash, size, null, null, candidate.SourceField,
                SourcePathHash: sourcePathHash, ApprovedRootHash: approvedRootHash);

        var safeName = SafeFileName(Path.GetFileName(sourcePath));
        var destination = $"business-attachments/{SafeSegment(actor.Id)}/legacy/{SafeSegment(candidate.SourceType)}/{SafeSegment(candidate.LegacyId)}/{Guid.NewGuid():N}-{safeName}";
        await using (var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            destination = await storageService.SaveFromStream(destination, source, isVault: true, cancellationToken);

        var copiedPath = storageService.GetFilePhysicalPath(destination, isVault: true);
        try
        {
            await using var copiedStream = new FileStream(copiedPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var copiedHash = Convert.ToHexString(await SHA256.HashDataAsync(copiedStream, cancellationToken)).ToLowerInvariant();
            if (copiedHash != hash || copiedStream.Length != size)
            {
                File.Delete(copiedPath);
                return Failure("ATTACHMENT_COPY_MISMATCH", $"The copied {candidate.SourceField} attachment failed verification.", candidate.SourceField);
            }
        }
        catch
        {
            File.Delete(copiedPath);
            throw;
        }

        var attachment = new Attachment
        {
            StorageArea = AttachmentStorageArea.Vault,
            StoragePath = destination,
            OriginalFileName = safeName,
            ContentType = ConservativeContentType(safeName),
            Size = size,
            Sha256 = hash,
            UploadedById = actor.Id,
            UploadedByDisplayName = actor.DisplayName
        };
        dbContext.Attachments.Add(attachment);
        dbContext.AttachmentLinks.Add(new AttachmentLink
        {
            AttachmentId = attachment.Id,
            OwnerType = candidate.OwnerType,
            OwnerId = candidate.OwnerId,
            Category = candidate.Category,
            CreatedById = actor.Id,
            CreatedByDisplayName = actor.DisplayName
        });
        dbContext.LegacyAttachmentRegistrations.Add(new LegacyAttachmentRegistration
        {
            SourceSystem = candidate.SourceSystem,
            SourceType = candidate.SourceType,
            LegacyId = candidate.LegacyId,
            SourceField = candidate.SourceField,
            SourcePathHash = sourcePathHash,
            FileSha256 = hash,
            FileSize = size,
            AttachmentId = attachment.Id
        });
        return new LegacyAttachmentResult(true, false, attachment.Id, hash, size, null, null, candidate.SourceField,
            destination, sourcePathHash, approvedRootHash);
    }

    public async Task<string?> ValidateRegisteredIntegrityAsync(
        LegacyAttachmentRegistration registration,
        LegacyAttachmentCandidate candidate,
        string legacyPath,
        IReadOnlyList<string> approvedRoots,
        CancellationToken cancellationToken = default)
    {
        string sourcePath;
        string approvedRoot;
        try
        {
            (sourcePath, approvedRoot) = ResolveApprovedSource(legacyPath, approvedRoots);
        }
        catch (LegacyMigrationException exception)
        {
            return exception.Code;
        }
        return await ValidateRegisteredIntegrityCoreAsync(registration, candidate, sourcePath, approvedRoot, cancellationToken) is { } failure
            ? failure.ErrorCode
            : null;
    }

    private async Task<LegacyAttachmentResult?> ValidateRegisteredIntegrityCoreAsync(
        LegacyAttachmentRegistration registration,
        LegacyAttachmentCandidate candidate,
        string sourcePath,
        string approvedRoot,
        CancellationToken cancellationToken)
    {
        if (registration.SourceSystem != candidate.SourceSystem || registration.SourceType != candidate.SourceType ||
            registration.LegacyId != candidate.LegacyId || registration.SourceField != candidate.SourceField)
            return Failure("ATTACHMENT_REGISTRATION_MISMATCH", "The attachment registration does not belong to the expected legacy source field.", candidate.SourceField);
        if (registration.SourcePathHash != LegacyMigrationHashing.Sha256(sourcePath) || !File.Exists(sourcePath))
            return Failure("ATTACHMENT_SOURCE_CHANGED", "The current legacy source attachment is missing or outside its recorded location.", candidate.SourceField);
        if (!approvedRoot.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(approvedRoot)), StringComparison.Ordinal))
            return Failure("ATTACHMENT_ROOT_INVALID", "The approved attachment root is invalid.", candidate.SourceField);

        var attachment = await dbContext.Attachments.AsNoTracking().SingleOrDefaultAsync(item => item.Id == registration.AttachmentId, cancellationToken);
        if (attachment == null || attachment.DeletedAt.HasValue || attachment.StorageArea != AttachmentStorageArea.Vault ||
            attachment.Size != registration.FileSize || attachment.Sha256 != registration.FileSha256)
            return Failure("ATTACHMENT_TARGET_INVALID", "The registered Vault attachment is missing, deleted, or has inconsistent metadata.", candidate.SourceField);
        if (!await dbContext.AttachmentLinks.AsNoTracking().AnyAsync(link => link.AttachmentId == registration.AttachmentId &&
                link.RemovedAt == null && link.OwnerType == candidate.OwnerType && link.OwnerId == candidate.OwnerId &&
                link.Category == candidate.Category, cancellationToken))
            return Failure("ATTACHMENT_LINK_INVALID", "The required active attachment link is missing or has the wrong owner/category.", candidate.SourceField);

        try
        {
            var sourceIntegrity = await HashFileAsync(sourcePath, cancellationToken);
            if (sourceIntegrity.Hash != registration.FileSha256 || sourceIntegrity.Size != registration.FileSize)
                return Failure("ATTACHMENT_SOURCE_CHANGED", "The current legacy source attachment differs from registered evidence.", candidate.SourceField);
            var vaultPath = storageService.GetFilePhysicalPath(attachment.StoragePath, isVault: true);
            if (!File.Exists(vaultPath))
                return Failure("ATTACHMENT_VAULT_MISSING", "The registered Vault attachment file is missing.", candidate.SourceField);
            var vaultIntegrity = await HashFileAsync(vaultPath, cancellationToken);
            if (vaultIntegrity.Hash != registration.FileSha256 || vaultIntegrity.Size != registration.FileSize)
                return Failure("ATTACHMENT_VAULT_CHANGED", "The registered Vault attachment differs from its integrity metadata.", candidate.SourceField);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Failure("ATTACHMENT_UNREADABLE", "A required attachment cannot be safely read.", candidate.SourceField);
        }
        return null;
    }

    private static async Task<(string Hash, long Size)> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken)).ToLowerInvariant();
        return (hash, stream.Length);
    }

    public void DeleteNewlyCreatedFile(string logicalPath)
    {
        var physicalPath = storageService.GetFilePhysicalPath(logicalPath, isVault: true);
        if (File.Exists(physicalPath)) File.Delete(physicalPath);
    }

    private static (string SourcePath, string ApprovedRoot) ResolveApprovedSource(string legacyPath, IReadOnlyList<string> approvedRoots)
    {
        if (string.IsNullOrWhiteSpace(legacyPath) || legacyPath.IndexOfAny(['\0', '\r', '\n']) >= 0)
            throw new LegacyMigrationException("ATTACHMENT_PATH_INVALID", "The attachment path is invalid.");

        foreach (var configuredRoot in approvedRoots.Where(root => !string.IsNullOrWhiteSpace(root)))
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configuredRoot));
            var candidate = Path.GetFullPath(Path.IsPathRooted(legacyPath) ? legacyPath : Path.Combine(root, legacyPath));
            if (!IsContained(root, candidate)) continue;
            EnsureNoSymlinkEscape(root, candidate);
            return (candidate, root);
        }
        throw new LegacyMigrationException("ATTACHMENT_PATH_OUTSIDE_ROOT", "The attachment path is outside approved roots.");
    }

    private static void EnsureNoSymlinkEscape(string root, string candidate)
    {
        var rootInfo = new DirectoryInfo(root);
        var resolvedRoot = rootInfo.Exists ? rootInfo.ResolveLinkTarget(returnFinalTarget: true) : null;
        if (resolvedRoot != null && !string.Equals(Path.GetFullPath(resolvedRoot.FullName), Path.GetFullPath(root), StringComparison.Ordinal))
            throw new LegacyMigrationException("ATTACHMENT_SYMLINK_ESCAPE", "An approved root must not be a symbolic link.");
        var current = root;
        var relative = Path.GetRelativePath(root, candidate);
        foreach (var segment in relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            var info = Directory.Exists(current) ? new DirectoryInfo(current) as FileSystemInfo : new FileInfo(current);
            if (!info.Exists) continue;
            var target = info.ResolveLinkTarget(returnFinalTarget: true);
            if (target != null && !IsContained(root, Path.GetFullPath(target.FullName)))
                throw new LegacyMigrationException("ATTACHMENT_SYMLINK_ESCAPE", "The attachment path escapes an approved root through a symbolic link.");
        }
    }

    private static bool IsContained(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return relative != ".." && !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !Path.IsPathRooted(relative);
    }

    private static string SafeSegment(string value)
    {
        var result = new string(value.Where(character => char.IsLetterOrDigit(character) || character is '-' or '_').ToArray());
        return string.IsNullOrEmpty(result) ? LegacyMigrationHashing.Sha256(value)[..16] : result[..Math.Min(80, result.Length)];
    }

    private static string SafeFileName(string value)
    {
        var normalized = new string(value.Where(character => !char.IsControl(character) && !Path.GetInvalidFileNameChars().Contains(character)).ToArray());
        return string.IsNullOrWhiteSpace(normalized) ? "legacy-attachment.bin" : normalized[..Math.Min(200, normalized.Length)];
    }

    private static string ConservativeContentType(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".pdf" => "application/pdf",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".tif" or ".tiff" => "image/tiff",
        ".txt" => "text/plain",
        _ => "application/octet-stream"
    };

    private static LegacyAttachmentResult Failure(string code, string detail, string? sourceField = null) => new(false, false, null, null, null, code, detail, sourceField);
}
