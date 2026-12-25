using Aiursoft.Canon.BackgroundJobs;
using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Services.Invoices;
using Aiursoft.EmployeeCenter.Services.Expenses;
using Aiursoft.EmployeeCenter.Services.Billing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Aiursoft.EmployeeCenter.Services.BackgroundJobs;

public class DocumentProcessingJobRunner(
    EmployeeCenterDbContext dbContext,
    OcrService ocrService,
    StorageService storageService,
    AuditService auditService,
    OutboxService outboxService,
    IOptions<OcrSettings> settings,
    ILogger<DocumentProcessingJobRunner> logger,
    ExpenseOcrValidationService? ocrValidationService = null,
    BillingService? billingService = null) : IBackgroundJob
{
    private const string ProcessorVersion = "invoice-ocr-v1";
    private readonly OcrSettings _settings = settings.Value;

    public string Name => "Invoice Document Processing";
    public string Description => "Processes queued invoice documents using leased OCR tasks.";

    public async Task ExecuteAsync()
    {
        var externalPdfOcrConfigured = _settings.Enabled &&
                                       !string.IsNullOrWhiteSpace(_settings.Endpoint) &&
                                       !string.IsNullOrWhiteSpace(_settings.BearerToken);
        if (!externalPdfOcrConfigured)
            logger.LogInformation("External PDF OCR is not configured; processing queued OFD invoices with the built-in extractor only.");

        var now = DateTime.UtcNow;
        await RecoverExhaustedAsync(now);
        var candidates = await dbContext.DocumentProcessingJobs.AsNoTracking()
            .Where(job =>
                job.AttemptCount < job.MaxAttempts &&
                (((job.Status == DocumentProcessingJobStatus.Pending || job.Status == DocumentProcessingJobStatus.RetryWaiting) && job.NextAttemptAt <= now) ||
                 (job.Status == DocumentProcessingJobStatus.Processing && job.LeaseExpiresAt < now)) &&
                (externalPdfOcrConfigured ||
                 EF.Functions.Like(job.InvoiceDocument!.PrimaryAttachment!.OriginalFileName, "%.ofd") ||
                 EF.Functions.Like(job.InvoiceDocument.PrimaryAttachment.OriginalFileName, "%.OFD")))
            .OrderBy(job => job.NextAttemptAt)
            .ThenBy(job => job.CreationTime)
            .Select(job => new { job.Id, job.Version })
            .Take(10)
            .ToListAsync();

        foreach (var candidate in candidates)
        {
            var leaseToken = Guid.NewGuid();
            if (!await TryAcquireAsync(candidate.Id, candidate.Version, leaseToken, now)) continue;
            try
            {
                await ProcessLeasedAsync(candidate.Id, leaseToken);
            }
            catch (Exception exception)
            {
                var errorCode = ErrorCode(exception);
                logger.LogWarning("Invoice OCR job {JobId} failed with {ErrorCode}.", candidate.Id, errorCode);
                await FailLeasedAsync(candidate.Id, leaseToken, errorCode);
            }
        }
    }

    private async Task RecoverExhaustedAsync(DateTime now)
    {
        var exhausted = await dbContext.DocumentProcessingJobs.AsNoTracking()
            .Where(job => job.AttemptCount >= job.MaxAttempts &&
                          (job.Status == DocumentProcessingJobStatus.Pending ||
                           job.Status == DocumentProcessingJobStatus.RetryWaiting ||
                           (job.Status == DocumentProcessingJobStatus.Processing && job.LeaseExpiresAt < now)))
            .Select(job => new { job.Id, job.InvoiceDocumentId, job.Version })
            .Take(10)
            .ToListAsync();
        foreach (var candidate in exhausted)
        {
            await using var transaction = dbContext.Database.IsRelational()
                ? await dbContext.Database.BeginTransactionAsync()
                : null;
            var recovered = false;
            if (dbContext.Database.IsRelational())
            {
                recovered = await dbContext.DocumentProcessingJobs
                    .Where(job => job.Id == candidate.Id && job.Version == candidate.Version &&
                                  job.AttemptCount >= job.MaxAttempts &&
                                  (job.Status == DocumentProcessingJobStatus.Pending ||
                                   job.Status == DocumentProcessingJobStatus.RetryWaiting ||
                                   (job.Status == DocumentProcessingJobStatus.Processing && job.LeaseExpiresAt < now)))
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(job => job.Status, DocumentProcessingJobStatus.Failed)
                        .SetProperty(job => job.LeaseToken, (Guid?)null)
                        .SetProperty(job => job.LeaseExpiresAt, (DateTime?)null)
                        .SetProperty(job => job.LastError, "AttemptLimitReached")
                        .SetProperty(job => job.CompletedAt, now)
                        .SetProperty(job => job.Version, job => job.Version + 1)) == 1;
                if (recovered)
                {
                    await dbContext.InvoiceDocuments.Where(document => document.Id == candidate.InvoiceDocumentId)
                        .ExecuteUpdateAsync(setters => setters
                            .SetProperty(document => document.ProcessingStatus, InvoiceDocumentProcessingStatus.Failed)
                            .SetProperty(document => document.UpdateTime, now)
                            .SetProperty(document => document.Version, document => document.Version + 1));
                }
            }
            else
            {
                var job = await dbContext.DocumentProcessingJobs.Include(item => item.InvoiceDocument)
                    .SingleOrDefaultAsync(item => item.Id == candidate.Id && item.Version == candidate.Version);
                if (job != null)
                {
                    job.Status = DocumentProcessingJobStatus.Failed;
                    job.LeaseToken = null;
                    job.LeaseExpiresAt = null;
                    job.LastError = "AttemptLimitReached";
                    job.CompletedAt = now;
                    if (job.InvoiceDocument != null)
                    {
                        job.InvoiceDocument.ProcessingStatus = InvoiceDocumentProcessingStatus.Failed;
                        job.InvoiceDocument.UpdateTime = now;
                    }
                    recovered = true;
                }
            }
            if (recovered)
            {
                auditService.Append("InvoiceDocument", candidate.InvoiceDocumentId.ToString(), "OcrAttemptLimitReached", null);
                outboxService.Enqueue("InvoiceDocumentOcrFailed", new { Id = candidate.InvoiceDocumentId, ErrorCode = "AttemptLimitReached" });
                await dbContext.SaveChangesAsync();
                if (transaction != null) await transaction.CommitAsync();
                await EvaluateClaimAsync(candidate.InvoiceDocumentId);
            }
            else if (transaction != null)
            {
                await transaction.RollbackAsync();
            }
        }
    }

    private async Task<bool> TryAcquireAsync(Guid jobId, long expectedVersion, Guid leaseToken, DateTime now)
    {
        var leaseExpiresAt = now.AddSeconds(Math.Max(_settings.TimeoutSeconds + 60, 300));
        if (dbContext.Database.IsRelational())
        {
            var updated = await dbContext.DocumentProcessingJobs
                .Where(job =>
                    job.Id == jobId &&
                    job.Version == expectedVersion &&
                    job.AttemptCount < job.MaxAttempts &&
                    (((job.Status == DocumentProcessingJobStatus.Pending || job.Status == DocumentProcessingJobStatus.RetryWaiting) && job.NextAttemptAt <= now) ||
                     (job.Status == DocumentProcessingJobStatus.Processing && job.LeaseExpiresAt < now)))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(job => job.Status, DocumentProcessingJobStatus.Processing)
                    .SetProperty(job => job.AttemptCount, job => job.AttemptCount + 1)
                    .SetProperty(job => job.LeaseToken, leaseToken)
                    .SetProperty(job => job.LeaseExpiresAt, leaseExpiresAt)
                    .SetProperty(job => job.StartedAt, now)
                    .SetProperty(job => job.ProcessorVersion, ProcessorVersion)
                    .SetProperty(job => job.Version, job => job.Version + 1));
            return updated == 1;
        }

        var job = await dbContext.DocumentProcessingJobs.FindAsync(jobId);
        if (job == null || job.Version != expectedVersion || job.AttemptCount >= job.MaxAttempts ||
            !(((job.Status == DocumentProcessingJobStatus.Pending || job.Status == DocumentProcessingJobStatus.RetryWaiting) && job.NextAttemptAt <= now) ||
              (job.Status == DocumentProcessingJobStatus.Processing && job.LeaseExpiresAt < now))) return false;
        job.Status = DocumentProcessingJobStatus.Processing;
        job.AttemptCount++;
        job.LeaseToken = leaseToken;
        job.LeaseExpiresAt = leaseExpiresAt;
        job.StartedAt = now;
        job.ProcessorVersion = ProcessorVersion;
        await dbContext.SaveChangesAsync();
        return true;
    }

    private async Task ProcessLeasedAsync(Guid jobId, Guid leaseToken)
    {
        dbContext.ChangeTracker.Clear();
        var job = await dbContext.DocumentProcessingJobs.AsNoTracking()
            .Include(item => item.InvoiceDocument)!.ThenInclude(document => document!.PrimaryAttachment)
            .SingleOrDefaultAsync(item =>
                item.Id == jobId &&
                item.Status == DocumentProcessingJobStatus.Processing &&
                item.LeaseToken == leaseToken &&
                item.LeaseExpiresAt >= DateTime.UtcNow)
            ?? throw new InvalidOperationException("LeaseLost");
        var document = job.InvoiceDocument ?? throw new InvalidOperationException("DocumentMissing");
        var attachment = document.PrimaryAttachment ?? throw new InvalidOperationException("AttachmentMissing");
        var activeEvidence = document.Direction switch
        {
            InvoiceDirection.Input when document.ExpenseClaimId.HasValue => await dbContext.AttachmentLinks.AsNoTracking().AnyAsync(link =>
                link.AttachmentId == attachment.Id &&
                link.OwnerType == AttachmentOwnerType.ExpenseClaim &&
                link.OwnerId == document.ExpenseClaimId.Value.ToString() &&
                link.Category == AttachmentCategory.Invoice &&
                link.RemovedAt == null),
            InvoiceDirection.Output when document.InvoiceApplicationId.HasValue && document.SalesInvoiceIssuanceBatchId.HasValue => await dbContext.SalesInvoiceIssuanceBatches.AsNoTracking().AnyAsync(batch =>
                batch.Id == document.SalesInvoiceIssuanceBatchId.Value &&
                batch.InvoiceApplicationId == document.InvoiceApplicationId.Value &&
                (batch.Status == SalesInvoiceIssuanceBatchStatus.Recognizing ||
                 batch.Status == SalesInvoiceIssuanceBatchStatus.NeedsReview)),
            _ => false
        };
        if (!activeEvidence || attachment.DeletedAt.HasValue || attachment.StorageArea != AttachmentStorageArea.Vault)
            throw new InvalidOperationException("AttachmentUnavailable");
        var physicalPath = storageService.GetFilePhysicalPath(attachment.StoragePath, isVault: true);
        var extension = Path.GetExtension(attachment.OriginalFileName);
        OcrRecognitionResult result;
        await using (var stream = new FileStream(physicalPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var actualHash = Convert.ToHexString(await SHA256.HashDataAsync(stream)).ToLowerInvariant();
            if (!string.Equals(actualHash, attachment.Sha256, StringComparison.Ordinal))
                throw new InvalidOperationException("AttachmentIntegrityFailed");
            stream.Position = 0;
            if (string.Equals(extension, ".pdf", StringComparison.OrdinalIgnoreCase))
            {
                var signature = new byte[5];
                if (await stream.ReadAsync(signature) != signature.Length || !signature.AsSpan().SequenceEqual("%PDF-"u8))
                    throw new NotSupportedException("UnsupportedFileType");
                result = await ocrService.RecognizePdfFileAsync(physicalPath)
                    ?? throw new InvalidOperationException("OcrUnavailable");
            }
            else if (string.Equals(extension, ".ofd", StringComparison.OrdinalIgnoreCase))
            {
                result = await OfdInvoiceTextExtractor.ExtractAsync(stream, attachment.OriginalFileName);
            }
            else
            {
                throw new NotSupportedException("UnsupportedFileType");
            }
        }

        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync()
            : null;
        dbContext.ChangeTracker.Clear();
        var leasedJob = await dbContext.DocumentProcessingJobs
            .Include(item => item.InvoiceDocument)!.ThenInclude(document => document!.Extractions)
            .Include(item => item.InvoiceDocument)!.ThenInclude(document => document!.PrimaryAttachment)!.ThenInclude(attachment => attachment!.UploadedBy)
            .Include(item => item.InvoiceDocument)!.ThenInclude(document => document!.ExpenseClaim)!.ThenInclude(claim => claim!.CompanyEntity)
            .Include(item => item.InvoiceDocument)!.ThenInclude(document => document!.InvoiceApplication)!.ThenInclude(application => application!.SalesContract)!.ThenInclude(contract => contract!.SellerCompanyEntity)
            .Include(item => item.InvoiceDocument)!.ThenInclude(document => document!.InvoiceApplication)!.ThenInclude(application => application!.SalesContract)!.ThenInclude(contract => contract!.Customer)
            .Include(item => item.InvoiceDocument)!.ThenInclude(document => document!.InvoiceApplication)!.ThenInclude(application => application!.SalesInvoices)
            .SingleOrDefaultAsync(item =>
                item.Id == jobId &&
                item.Status == DocumentProcessingJobStatus.Processing &&
                item.LeaseToken == leaseToken &&
                item.LeaseExpiresAt >= DateTime.UtcNow);
        if (leasedJob?.InvoiceDocument == null)
        {
            if (transaction != null) await transaction.RollbackAsync();
            return;
        }
        var invoiceDocument = leasedJob.InvoiceDocument;
        var revision = invoiceDocument.Extractions.Count == 0 ? 1 : invoiceDocument.Extractions.Max(item => item.Revision) + 1;
        var averageConfidence = result.Items.Count == 0
            ? (decimal?)null
            : decimal.Round((decimal)result.Items.Average(item => item.Confidence), 6);
        var extraction = new DocumentExtraction
        {
            InvoiceDocumentId = invoiceDocument.Id,
            Revision = revision,
            RawResponseJson = result.JsonResult,
            PlainText = result.PlainText,
            CandidateJson = JsonSerializer.Serialize(result.Items.Select(item => new { item.Text, item.Confidence, item.PageNum })),
            ProcessorVersion = ProcessorVersion,
            AverageConfidence = averageConfidence
        };
        foreach (var candidate in InvoiceCandidateParser.Parse(extraction.Id, result.Items))
            extraction.Candidates.Add(candidate);
        dbContext.DocumentExtractions.Add(extraction);
        var canonicalized = invoiceDocument.Direction == InvoiceDirection.Output
            ? await ApplyIssuedSalesInvoiceOcrAsync(invoiceDocument, extraction.Candidates, cancellationToken: default)
            : await ApplyCanonicalOcrAsync(invoiceDocument, extraction.Candidates, cancellationToken: default);
        invoiceDocument.UpdateTime = DateTime.UtcNow;
        leasedJob.Status = DocumentProcessingJobStatus.Succeeded;
        leasedJob.LeaseToken = null;
        leasedJob.LeaseExpiresAt = null;
        leasedJob.LastError = canonicalized.Reason;
        leasedJob.CompletedAt = DateTime.UtcNow;
        await dbContext.SaveChangesAsync();
        if (canonicalized.IsConfirmed && invoiceDocument.Direction == InvoiceDirection.Input)
        {
            await InvoiceDuplicateService.AcquireDetectionLockAsync(dbContext, default);
            var detector = new InvoiceDuplicateService(dbContext, auditService, outboxService);
            await detector.DetectUnderAcquiredLockAsync(invoiceDocument.Id, null, default);
        }
        if (invoiceDocument.Direction == InvoiceDirection.Input)
        {
            var claim = await dbContext.ExpenseClaims.SingleAsync(value => value.Id == invoiceDocument.ExpenseClaimId);
            if (claim.BusinessStatus != ExpenseClaimBusinessStatus.InvoiceRecognition)
                claim.InvoiceComplianceStatus = (await ExpenseInvoiceCompliance.EvaluateAsync(dbContext, claim.Id)).Status;
            else
                claim.InvoiceComplianceStatus = ExpenseInvoiceComplianceStatus.Pending;
            claim.UpdateTime = DateTime.UtcNow;
        }
        auditService.Append("InvoiceDocument", invoiceDocument.Id.ToString(), canonicalized.IsConfirmed ? "OcrMachineConfirmed" : "OcrNeedsReview", null, metadata: new
        {
            Revision = revision,
            ResultCount = result.Items.Count,
            AverageConfidence = averageConfidence,
            ProcessorVersion,
            Reason = canonicalized.Reason
        });
        outboxService.Enqueue(canonicalized.IsConfirmed ? "InvoiceDocumentMachineConfirmed" : "InvoiceDocumentOcrNeedsReview", new
        {
            invoiceDocument.Id,
            Revision = revision,
            Reason = canonicalized.Reason
        });
        await dbContext.SaveChangesAsync();
        if (transaction != null) await transaction.CommitAsync();
        if (invoiceDocument.Direction == InvoiceDirection.Input)
        {
            await EvaluateClaimAsync(invoiceDocument.Id);
        }
        else if (billingService != null && invoiceDocument.SalesInvoiceIssuanceBatchId.HasValue)
        {
            try
            {
                await billingService.FinalizeRecognizedSalesInvoiceBatchAsync(invoiceDocument.SalesInvoiceIssuanceBatchId.Value);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Issued sales invoice batch {BatchId} could not be finalized after OCR document {InvoiceDocumentId}.", invoiceDocument.SalesInvoiceIssuanceBatchId, invoiceDocument.Id);
                auditService.Append("InvoiceDocument", invoiceDocument.Id.ToString(), "IssuedSalesInvoiceBatchFinalizationBlocked", null, metadata: new { invoiceDocument.SalesInvoiceIssuanceBatchId, ErrorCode = ErrorCode(exception) });
                outboxService.Enqueue("IssuedSalesInvoiceBatchFinalizationBlocked", new { invoiceDocument.Id, invoiceDocument.SalesInvoiceIssuanceBatchId, ErrorCode = ErrorCode(exception) });
                await dbContext.SaveChangesAsync();
            }
        }
    }


    private async Task<OcrCanonicalizationResult> ApplyIssuedSalesInvoiceOcrAsync(
        InvoiceDocument document,
        IEnumerable<InvoiceExtractionCandidate> candidates,
        CancellationToken cancellationToken)
    {
        const decimal minimumConfidence = .80m;
        var values = candidates.GroupBy(candidate => candidate.Field).ToDictionary(group => group.Key, group => group.First());
        var missing = new List<string>();
        var documentType = InvoiceDocumentType.Unknown;
        if (!values.TryGetValue(InvoiceCandidateField.DocumentType, out var typeCandidate) ||
            !Enum.TryParse<InvoiceDocumentType>(typeCandidate.NormalizedValue, out documentType) || documentType == InvoiceDocumentType.Unknown)
            missing.Add(nameof(InvoiceCandidateField.DocumentType));
        if (!values.TryGetValue(InvoiceCandidateField.InvoiceNumber, out var invoiceNumber) || string.IsNullOrWhiteSpace(invoiceNumber.NormalizedValue))
            missing.Add(nameof(InvoiceCandidateField.InvoiceNumber));
        if (!values.TryGetValue(InvoiceCandidateField.SellerTaxIdentifier, out var sellerTaxId) || string.IsNullOrWhiteSpace(sellerTaxId.NormalizedValue))
            missing.Add(nameof(InvoiceCandidateField.SellerTaxIdentifier));
        if (!values.TryGetValue(InvoiceCandidateField.BuyerTaxIdentifier, out var buyerTaxId) || string.IsNullOrWhiteSpace(buyerTaxId.NormalizedValue))
            missing.Add(nameof(InvoiceCandidateField.BuyerTaxIdentifier));
        if (!values.TryGetValue(InvoiceCandidateField.IssueDate, out var issueDate) || !issueDate.DateValue.HasValue)
            missing.Add(nameof(InvoiceCandidateField.IssueDate));
        if (!values.TryGetValue(InvoiceCandidateField.GrossAmount, out var grossAmount) || !grossAmount.DecimalValue.HasValue || grossAmount.DecimalValue <= 0)
            missing.Add(nameof(InvoiceCandidateField.GrossAmount));
        if (!values.TryGetValue(InvoiceCandidateField.Currency, out var currency) || string.IsNullOrWhiteSpace(currency.NormalizedValue))
            missing.Add(nameof(InvoiceCandidateField.Currency));
        if (!values.TryGetValue(InvoiceCandidateField.NetAmount, out var netAmount) || !netAmount.DecimalValue.HasValue)
            missing.Add(nameof(InvoiceCandidateField.NetAmount));
        if (!values.TryGetValue(InvoiceCandidateField.TaxAmount, out var taxAmount) || !taxAmount.DecimalValue.HasValue)
            missing.Add(nameof(InvoiceCandidateField.TaxAmount));
        if (!values.TryGetValue(InvoiceCandidateField.TaxRate, out var taxRate) || !taxRate.DecimalValue.HasValue)
            missing.Add(nameof(InvoiceCandidateField.TaxRate));
        if (missing.Count > 0)
            return NeedsReview("OcrRequiredFieldsMissing:" + string.Join(',', missing));
        var requiredCandidates = new[]
        {
            typeCandidate!, invoiceNumber!, sellerTaxId!, buyerTaxId!, issueDate!, grossAmount!, currency!, netAmount!, taxAmount!, taxRate!
        };
        if (requiredCandidates.Any(candidate => candidate.Confidence < minimumConfidence || candidate.PageNumber is null))
            return NeedsReview("OcrRequiredFieldConfidenceBelowThreshold");
        var application = document.InvoiceApplication;
        var contract = application?.SalesContract;
        if (application == null || contract == null || contract.SellerCompanyEntity == null || contract.Customer == null)
            return NeedsReview("IssuedInvoiceBusinessContextMissing");
        if (application.BusinessStatus != InvoiceApplicationBusinessStatus.Approved || !document.SalesInvoiceIssuanceBatchId.HasValue)
            return NeedsReview("IssuedInvoiceApplicationNotApproved");
        if (issueDate!.DateValue!.Value.Date > DateTime.UtcNow.Date)
            return NeedsReview("OcrIssueDateInFuture");
        if (!string.Equals(currency!.NormalizedValue, application.Currency, StringComparison.OrdinalIgnoreCase))
            return NeedsReview("OcrCurrencyMismatch");
        if (CompanyEntityTaxIdentifierPolicy.IsVerifiableTaxIdentifier(contract.SellerCompanyEntity.EntityCode) &&
            !string.Equals(NormalizeCompact(sellerTaxId!.NormalizedValue!), NormalizeCompact(contract.SellerCompanyEntity.EntityCode), StringComparison.Ordinal))
            return NeedsReview("IssuedInvoiceSellerTaxIdentifierMismatch");
        if (CompanyEntityTaxIdentifierPolicy.IsVerifiableTaxIdentifier(contract.Customer.TaxIdentifier) &&
            !string.Equals(NormalizeCompact(buyerTaxId!.NormalizedValue!), NormalizeCompact(contract.Customer.TaxIdentifier!), StringComparison.Ordinal))
            return NeedsReview("IssuedInvoiceBuyerTaxIdentifierMismatch");
        var recognizedInvoiceNumber = invoiceNumber!.NormalizedValue!;
        var recognizedSellerTaxIdentifier = sellerTaxId!.NormalizedValue!;
        var recognizedBuyerTaxIdentifier = buyerTaxId!.NormalizedValue!;
        var recognizedIssueDate = issueDate!.DateValue!.Value.Date;
        var recognizedNetAmount = netAmount!.DecimalValue!.Value;
        var recognizedTaxAmount = taxAmount!.DecimalValue!.Value;
        var recognizedTaxRate = taxRate!.DecimalValue!.Value;
        var recognizedGrossAmount = grossAmount!.DecimalValue!.Value;
        if (recognizedNetAmount + recognizedTaxAmount != recognizedGrossAmount ||
            recognizedTaxRate != contract.TaxRate)
            return NeedsReview("IssuedInvoiceTaxAmountsOrRateMismatch");
        var existingSalesInvoice = await dbContext.SalesInvoices.AnyAsync(invoice =>
            invoice.SellerCompanyEntityId == contract.SellerCompanyEntityId && invoice.InvoiceNo == recognizedInvoiceNumber,
            cancellationToken);
        var existingDocument = await dbContext.InvoiceDocuments.AnyAsync(invoice =>
            invoice.Id != document.Id && invoice.Direction == InvoiceDirection.Output &&
            invoice.SellerTaxIdentifier == recognizedSellerTaxIdentifier && invoice.InvoiceNumber == recognizedInvoiceNumber &&
            invoice.VerificationStatus == InvoiceVerificationStatus.MachineConfirmed,
            cancellationToken);
        if (existingSalesInvoice || existingDocument)
        {
            document.DuplicateStatus = InvoiceDuplicateStatus.IdentityDuplicate;
            return NeedsReview("IssuedInvoiceIdentityDuplicate");
        }
        if (application.SalesInvoices.Any())
            return NeedsReview("IssuedInvoiceApplicationAlreadyIssued");

        document.DocumentType = documentType;
        document.InvoiceNumber = recognizedInvoiceNumber;
        document.InvoiceCode = values.GetValueOrDefault(InvoiceCandidateField.InvoiceCode)?.NormalizedValue;
        document.SellerName = values.GetValueOrDefault(InvoiceCandidateField.SellerName)?.RawValue.Trim();
        document.SellerTaxIdentifier = recognizedSellerTaxIdentifier;
        document.BuyerTaxIdentifier = recognizedBuyerTaxIdentifier;
        document.IssueDate = recognizedIssueDate;
        document.NetAmount = recognizedNetAmount;
        document.TaxAmount = recognizedTaxAmount;
        document.TaxRate = recognizedTaxRate;
        document.TaxTreatment = OptionalTaxTreatment(values, minimumConfidence);
        document.GrossAmount = recognizedGrossAmount;
        document.Currency = currency.NormalizedValue!;
        document.ConfirmedById = null;
        document.ConfirmedByDisplayName = null;
        document.ConfirmedAt = DateTime.UtcNow;
        document.ConfirmedFileSha256 = document.FileSha256;
        document.IdentityFingerprint = InvoiceDocumentService.ComputeIdentityFingerprint(document.InvoiceCode, document.InvoiceNumber, document.SellerTaxIdentifier);
        document.DuplicateStatus = InvoiceDuplicateStatus.Clear;
        document.VerificationStatus = InvoiceVerificationStatus.MachineConfirmed;
        document.ProcessingStatus = InvoiceDocumentProcessingStatus.Confirmed;
        return new OcrCanonicalizationResult(true, null);

        OcrCanonicalizationResult NeedsReview(string reason)
        {
            document.VerificationStatus = InvoiceVerificationStatus.Pending;
            document.ProcessingStatus = InvoiceDocumentProcessingStatus.NeedsReview;
            document.ConfirmedFileSha256 = null;
            document.IdentityFingerprint = null;
            document.ConfirmedById = null;
            document.ConfirmedByDisplayName = null;
            document.ConfirmedAt = null;
            return new OcrCanonicalizationResult(false, reason);
        }
    }

    private async Task<OcrCanonicalizationResult> ApplyCanonicalOcrAsync(
        InvoiceDocument document,
        IEnumerable<InvoiceExtractionCandidate> candidates,
        CancellationToken cancellationToken)
    {
        const decimal minimumConfidence = .80m;
        var values = candidates.GroupBy(candidate => candidate.Field).ToDictionary(group => group.Key, group => group.First());
        var missing = new List<string>();
        var documentType = InvoiceDocumentType.Unknown;
        if (!values.TryGetValue(InvoiceCandidateField.DocumentType, out var typeCandidate) ||
            !Enum.TryParse<InvoiceDocumentType>(typeCandidate.NormalizedValue, out documentType) || documentType == InvoiceDocumentType.Unknown)
            missing.Add(nameof(InvoiceCandidateField.DocumentType));
        if (!values.TryGetValue(InvoiceCandidateField.InvoiceNumber, out var invoiceNumber) || string.IsNullOrWhiteSpace(invoiceNumber.NormalizedValue))
            missing.Add(nameof(InvoiceCandidateField.InvoiceNumber));
        if (!values.TryGetValue(InvoiceCandidateField.SellerTaxIdentifier, out var sellerTaxId) || string.IsNullOrWhiteSpace(sellerTaxId.NormalizedValue))
            missing.Add(nameof(InvoiceCandidateField.SellerTaxIdentifier));
        if (!values.TryGetValue(InvoiceCandidateField.IssueDate, out var issueDate) || !issueDate.DateValue.HasValue)
            missing.Add(nameof(InvoiceCandidateField.IssueDate));
        if (!values.TryGetValue(InvoiceCandidateField.GrossAmount, out var grossAmount) || !grossAmount.DecimalValue.HasValue || grossAmount.DecimalValue <= 0)
            missing.Add(nameof(InvoiceCandidateField.GrossAmount));
        if (!values.TryGetValue(InvoiceCandidateField.Currency, out var currency) || string.IsNullOrWhiteSpace(currency.NormalizedValue))
            missing.Add(nameof(InvoiceCandidateField.Currency));
        if (missing.Count > 0)
            return NeedsReview("OcrRequiredFieldsMissing:" + string.Join(',', missing));
        if (document.ExpenseItemId is null)
            return NeedsReview("ExpenseItemOwnershipMissing");
        var requiredCandidates = new[] { typeCandidate!, invoiceNumber!, sellerTaxId!, issueDate!, grossAmount!, currency! };
        if (requiredCandidates.Any(candidate => candidate.Confidence < minimumConfidence || candidate.PageNumber is null))
            return NeedsReview("OcrRequiredFieldConfidenceBelowThreshold");
        if (issueDate!.DateValue!.Value.Date > DateTime.UtcNow.Date)
            return NeedsReview("OcrIssueDateInFuture");
        if (!string.Equals(currency!.NormalizedValue, document.ExpenseClaim!.ClaimCurrency, StringComparison.OrdinalIgnoreCase))
            return NeedsReview("OcrCurrencyMismatch");
        var buyerTaxId = values.GetValueOrDefault(InvoiceCandidateField.BuyerTaxIdentifier);
        if (buyerTaxId != null && (buyerTaxId.Confidence < minimumConfidence || buyerTaxId.PageNumber is null))
            return NeedsReview("OcrBuyerTaxIdentifierConfidenceBelowThreshold");

        document.DocumentType = documentType;
        document.InvoiceNumber = invoiceNumber!.NormalizedValue;
        document.InvoiceCode = values.GetValueOrDefault(InvoiceCandidateField.InvoiceCode)?.NormalizedValue;
        document.SellerName = values.GetValueOrDefault(InvoiceCandidateField.SellerName)?.RawValue.Trim();
        document.SellerTaxIdentifier = sellerTaxId!.NormalizedValue;
        document.BuyerTaxIdentifier = buyerTaxId?.NormalizedValue;
        var recognizedGrossAmount = grossAmount!.DecimalValue!.Value;
        var recognizedNetAmount = OptionalTaxAmount(values, InvoiceCandidateField.NetAmount, minimumConfidence);
        var recognizedTaxAmount = OptionalTaxAmount(values, InvoiceCandidateField.TaxAmount, minimumConfidence);
        var recognizedTaxTreatment = OptionalTaxTreatment(values, minimumConfidence);
        var zeroTaxTreatment = recognizedTaxTreatment is InvoiceTaxTreatmentCodes.NotTaxable or
            InvoiceTaxTreatmentCodes.TaxExempt or InvoiceTaxTreatmentCodes.ZeroRated;
        if (zeroTaxTreatment)
        {
            recognizedNetAmount ??= recognizedGrossAmount;
            recognizedTaxAmount ??= 0m;
        }
        var taxAmountsAreConsistent = !recognizedNetAmount.HasValue || !recognizedTaxAmount.HasValue ||
            decimal.Round(recognizedNetAmount.Value + recognizedTaxAmount.Value, 4, MidpointRounding.AwayFromZero) == recognizedGrossAmount;
        document.IssueDate = issueDate.DateValue.Value.Date;
        document.NetAmount = taxAmountsAreConsistent ? recognizedNetAmount : null;
        document.TaxAmount = taxAmountsAreConsistent ? recognizedTaxAmount : null;
        document.TaxRate = taxAmountsAreConsistent
            ? OptionalTaxAmount(values, InvoiceCandidateField.TaxRate, minimumConfidence) ?? (zeroTaxTreatment ? 0m : null)
            : null;
        document.TaxTreatment = taxAmountsAreConsistent ? recognizedTaxTreatment : null;
        document.GrossAmount = recognizedGrossAmount;
        document.Currency = currency.NormalizedValue!;
        document.ConfirmedById = null;
        document.ConfirmedByDisplayName = null;
        document.ConfirmedAt = DateTime.UtcNow;

        if (!string.IsNullOrWhiteSpace(document.BuyerTaxIdentifier) && document.ExpenseClaim?.CompanyEntity?.EntityCode is { Length: > 0 } companyTaxId &&
            CompanyEntityTaxIdentifierPolicy.IsVerifiableTaxIdentifier(companyTaxId) &&
            !string.Equals(NormalizeCompact(document.BuyerTaxIdentifier), NormalizeCompact(companyTaxId), StringComparison.Ordinal))
            return NeedsReview("BuyerTaxIdentifierMismatch");

        var fingerprint = InvoiceDocumentService.ComputeIdentityFingerprint(document.InvoiceCode, document.InvoiceNumber!, document.SellerTaxIdentifier!);
        var blockingFileDuplicates = await InvoiceReusePolicy.FindBlockingFileDuplicatesAsync(
            dbContext, document.FileSha256, document.ExpenseClaimId ?? throw new InvalidOperationException("Expense claim is required for input invoice OCR."), document.ExpenseItemId.Value, document.Id, cancellationToken);
        var blockingIdentityDuplicates = await InvoiceReusePolicy.FindBlockingIdentityDuplicatesAsync(
            dbContext, fingerprint, document.ExpenseClaimId ?? throw new InvalidOperationException("Expense claim is required for input invoice OCR."), document.ExpenseItemId.Value, document.Id, cancellationToken);
        if (blockingFileDuplicates.Count > 0 || blockingIdentityDuplicates.Count > 0)
        {
            var duplicateStatus = blockingFileDuplicates.Count > 0
                ? InvoiceDuplicateStatus.ExactFileDuplicate
                : InvoiceDuplicateStatus.IdentityDuplicate;
            foreach (var duplicate in blockingFileDuplicates.Concat(blockingIdentityDuplicates).DistinctBy(value => value.Id))
            {
                duplicate.DuplicateStatus = duplicateStatus;
                duplicate.UpdateTime = DateTime.UtcNow;
            }
            document.ConfirmedFileSha256 = null;
            document.IdentityFingerprint = null;
            document.DuplicateStatus = duplicateStatus;
            return NeedsReview(duplicateStatus == InvoiceDuplicateStatus.ExactFileDuplicate ? "ExactFileDuplicate" : "IdentityDuplicate");
        }

        document.ConfirmedFileSha256 = document.FileSha256;
        document.IdentityFingerprint = fingerprint;
        document.DuplicateStatus = InvoiceDuplicateStatus.Clear;
        document.VerificationStatus = InvoiceVerificationStatus.MachineConfirmed;
        document.ProcessingStatus = InvoiceDocumentProcessingStatus.Confirmed;
        return new OcrCanonicalizationResult(true, null);

        OcrCanonicalizationResult NeedsReview(string reason)
        {
            document.VerificationStatus = InvoiceVerificationStatus.Pending;
            document.ProcessingStatus = InvoiceDocumentProcessingStatus.NeedsReview;
            document.ConfirmedFileSha256 = null;
            document.IdentityFingerprint = null;
            document.ConfirmedById = null;
            document.ConfirmedByDisplayName = null;
            document.ConfirmedAt = null;
            return new OcrCanonicalizationResult(false, reason);
        }
    }

    private static decimal? OptionalTaxAmount(
        IReadOnlyDictionary<InvoiceCandidateField, InvoiceExtractionCandidate> values,
        InvoiceCandidateField field,
        decimal minimumConfidence) =>
        values.GetValueOrDefault(field) is { DecimalValue: { } amount, Confidence: var confidence, PageNumber: not null } &&
        confidence >= minimumConfidence
            ? amount
            : null;

    private static string? OptionalTaxTreatment(
        IReadOnlyDictionary<InvoiceCandidateField, InvoiceExtractionCandidate> values,
        decimal minimumConfidence) =>
        values.GetValueOrDefault(InvoiceCandidateField.TaxTreatment) is { NormalizedValue: { Length: > 0 } treatment, Confidence: var confidence, PageNumber: not null } &&
        confidence >= minimumConfidence
            ? treatment
            : null;

    private static string NormalizeCompact(string value) => new(value.Normalize(NormalizationForm.FormKC)
        .Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    private sealed record OcrCanonicalizationResult(bool IsConfirmed, string? Reason);

    private static string ErrorCode(Exception exception) => exception switch
    {
        DbUpdateConcurrencyException concurrencyException => "Concurrency:" + string.Join(',', concurrencyException.Entries.Select(entry => entry.Metadata.ClrType.Name).Distinct()),
        NotSupportedException => "UnsupportedFileType",
        FileNotFoundException or DirectoryNotFoundException => "AttachmentUnavailable",
        InvalidOperationException when exception.Message is "AttachmentUnavailable" or "AttachmentMissing" or "DocumentMissing" => "AttachmentUnavailable",
        InvalidOperationException when exception.Message == "AttachmentIntegrityFailed" => "AttachmentIntegrityFailed",
        InvalidOperationException when exception.Message == "OcrUnavailable" => "OcrUnavailable",
        InvalidOperationException when exception.Message == "LeaseLost" => "LeaseLost",
        _ => exception.GetType().Name
    };

    private async Task FailLeasedAsync(Guid jobId, Guid leaseToken, string errorType)
    {
        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync()
            : null;
        dbContext.ChangeTracker.Clear();
        var job = await dbContext.DocumentProcessingJobs.Include(item => item.InvoiceDocument)
            .SingleOrDefaultAsync(item =>
                item.Id == jobId &&
                item.Status == DocumentProcessingJobStatus.Processing &&
                item.LeaseToken == leaseToken &&
                item.LeaseExpiresAt >= DateTime.UtcNow);
        if (job?.InvoiceDocument == null)
        {
            if (transaction != null) await transaction.RollbackAsync();
            return;
        }
        var terminal = job.AttemptCount >= job.MaxAttempts || errorType is "UnsupportedFileType" or "AttachmentUnavailable" or "AttachmentIntegrityFailed";
        job.Status = terminal ? DocumentProcessingJobStatus.Failed : DocumentProcessingJobStatus.RetryWaiting;
        job.NextAttemptAt = DateTime.UtcNow.AddMinutes(Math.Min(60, Math.Pow(2, Math.Max(0, job.AttemptCount - 1))));
        job.LeaseToken = null;
        job.LeaseExpiresAt = null;
        job.LastError = errorType.Length <= 1000 ? errorType : errorType[..1000];
        job.CompletedAt = terminal ? DateTime.UtcNow : null;
        job.InvoiceDocument.ProcessingStatus = terminal
            ? InvoiceDocumentProcessingStatus.Failed
            : InvoiceDocumentProcessingStatus.Queued;
        job.InvoiceDocument.UpdateTime = DateTime.UtcNow;
        auditService.Append("InvoiceDocument", job.InvoiceDocument.Id.ToString(), terminal ? "OcrFailed" : "OcrRetryScheduled", null, metadata: new
        {
            job.AttemptCount,
            job.MaxAttempts,
            ErrorType = job.LastError
        });
        outboxService.Enqueue(terminal ? "InvoiceDocumentProcessingFailed" : "InvoiceDocumentProcessingRetryScheduled", new
        {
            job.InvoiceDocument.Id,
            job.AttemptCount,
            ErrorCode = job.LastError
        });
        await dbContext.SaveChangesAsync();
        if (transaction != null) await transaction.CommitAsync();
        if (job.InvoiceDocument.Direction == InvoiceDirection.Output &&
            job.InvoiceDocument.SalesInvoiceIssuanceBatchId.HasValue && billingService != null)
        {
            await billingService.FinalizeRecognizedSalesInvoiceBatchAsync(job.InvoiceDocument.SalesInvoiceIssuanceBatchId.Value);
        }
        else
        {
            await EvaluateClaimAsync(job.InvoiceDocument.Id);
        }
    }

    private async Task EvaluateClaimAsync(Guid invoiceDocumentId)
    {
        if (ocrValidationService == null) return;
        var claimId = await dbContext.InvoiceDocuments.AsNoTracking()
            .Where(document => document.Id == invoiceDocumentId)
            .Select(document => (Guid?)document.ExpenseClaimId)
            .SingleOrDefaultAsync();
        if (claimId.HasValue)
            await ocrValidationService.EvaluateAsync(claimId.Value);
    }
}
