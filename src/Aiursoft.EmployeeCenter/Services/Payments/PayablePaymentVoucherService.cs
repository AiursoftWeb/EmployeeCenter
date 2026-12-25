using System.Security.Cryptography;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;

namespace Aiursoft.EmployeeCenter.Services.Payments;

public class PayablePaymentVoucherService(EmployeeCenterDbContext db, StorageService storage) : IScopedDependency
{
    internal const string VoucherRequired = "Upload the original payment voucher before posting.";
    private const string InvalidVoucher = "The uploaded payment voucher is invalid or unavailable.";

    internal static string Folder(Guid paymentId, string userId) => $"business-attachments/{userId}/payable-payments/{paymentId:D}";

    internal async Task<Attachment> RegisterAsync(Guid paymentId, string? path, User actor, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new InvalidOperationException(VoucherRequired);
        if (path.Length > 500 || !BelongsToPayment(path, paymentId, actor.Id))
            throw new InvalidOperationException(InvalidVoucher);

        var file = await VerifyAsync(path, ct);
        if (file is null) throw new InvalidOperationException(InvalidVoucher);
        var existing = await db.Attachments.SingleOrDefaultAsync(a =>
            a.StorageArea == AttachmentStorageArea.Vault && a.StoragePath == path, ct);
        if (existing is not null)
        {
            if (existing.UploadedById != actor.Id || !Matches(existing, file))
                throw new InvalidOperationException(InvalidVoucher);
            return existing;
        }

        var attachment = new Attachment
        {
            StoragePath = path, OriginalFileName = Path.GetFileName(path), ContentType = file.ContentType,
            Size = file.Size, Sha256 = file.Hash, UploadedById = actor.Id, UploadedByDisplayName = actor.DisplayName
        };
        db.Attachments.Add(attachment);
        return attachment;
    }

    internal async Task<(string PhysicalPath, string ContentType)?> GetPreviewAsync(Guid paymentId, string path, string? registrarId, CancellationToken ct)
    {
        if (registrarId == null || !BelongsToPayment(path, paymentId, registrarId)) return null;
        var attachment = await db.Attachments.AsNoTracking().SingleOrDefaultAsync(a =>
            a.StorageArea == AttachmentStorageArea.Vault && a.StoragePath == path && a.UploadedById == registrarId, ct);
        if (attachment is null) return null;
        var file = await VerifyAsync(path, ct);
        return file != null && Matches(attachment, file) ? (file.PhysicalPath, file.ContentType) : null;
    }

    private static bool Matches(Attachment attachment, VerifiedVoucher file) => attachment.DeletedAt == null &&
        attachment.ScanStatus != AttachmentScanStatus.Rejected && attachment.Size == file.Size &&
        string.Equals(attachment.Sha256, file.Hash, StringComparison.OrdinalIgnoreCase);

    private static bool BelongsToPayment(string path, Guid paymentId, string userId)
    {
        if (userId.Contains('/') || userId.Contains('\\') || path.Contains('\\')) return false;
        var prefix = Folder(paymentId, userId) + "/";
        return path.StartsWith(prefix, StringComparison.Ordinal) && path[prefix.Length..] == Path.GetFileName(path) &&
            ProcurementEvidenceFilePolicy.IsAllowedFileName(path);
    }

    private async Task<VerifiedVoucher?> VerifyAsync(string path, CancellationToken ct)
    {
        try
        {
            var physicalPath = storage.GetFilePhysicalPath(path, isVault: true);
            await using var stream = File.OpenRead(physicalPath);
            if (stream.Length is <= 0 or > 20 * 1024 * 1024) return null;
            var extension = Path.GetExtension(path).ToLowerInvariant();
            string contentType;
            if (extension == ".pdf")
            {
                var signature = new byte[5];
                if (await stream.ReadAtLeastAsync(signature, signature.Length, false, ct) != signature.Length ||
                    !signature.AsSpan().SequenceEqual("%PDF-"u8)) return null;
                contentType = "application/pdf";
            }
            else
            {
                // Skia owns the stream passed to it; keep the original stream open for hashing.
                using var codec = SKCodec.Create(physicalPath);
                var format = extension == ".png" ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg;
                if (codec == null || codec.EncodedFormat != format || codec.Info.Width <= 0 || codec.Info.Height <= 0 ||
                    (long)codec.Info.Width * codec.Info.Height > 25_000_000) return null;
                using var bitmap = new SKBitmap();
                if (!bitmap.TryAllocPixels(codec.Info.WithColorType(SKColorType.Rgba8888)) ||
                    codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success) return null;
                contentType = format == SKEncodedImageFormat.Png ? "image/png" : "image/jpeg";
            }
            stream.Position = 0;
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)).ToLowerInvariant();
            return new VerifiedVoucher(physicalPath, contentType, stream.Length, hash);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private sealed record VerifiedVoucher(string PhysicalPath, string ContentType, long Size, string Hash);
}
