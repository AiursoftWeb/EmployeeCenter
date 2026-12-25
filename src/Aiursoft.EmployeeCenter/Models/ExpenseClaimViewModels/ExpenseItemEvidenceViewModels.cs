using System.ComponentModel.DataAnnotations;
using Aiursoft.EmployeeCenter.Entities;

namespace Aiursoft.EmployeeCenter.Models.ExpenseClaimViewModels;

public class RegisterExpenseEvidenceViewModel : AddExpenseAttachmentViewModel
{
    [Range(1, long.MaxValue)] public long ExpenseItemId { get; set; }
    [Required, MaxLength(255)] public string OriginalFileName { get; set; } = string.Empty;
}

public class LinkExpenseEvidenceViewModel
{
    [Range(1, long.MaxValue)] public long ExpenseItemId { get; set; }
    public List<long> ClaimLinkIds { get; set; } = [];
    public bool UseAsInvoice { get; set; }
}

public sealed record ExpenseEvidenceFile(AttachmentLink ClaimLink, InvoiceDocument? Invoice, long? EvidenceId, InvoiceAllocation? Allocation);

public sealed record ExpenseItemEvidenceViewModel(ExpenseClaimDetailsViewModel ClaimModel, ExpenseItem Item)
{
    public IReadOnlyList<ExpenseEvidenceFile> Files => ClaimModel.EvidenceByItem.GetValueOrDefault(Item.Id) ?? [];

    private IReadOnlyList<ExpenseEvidenceFile> InvoiceFiles => Files
        .Where(file => file.ClaimLink.Category == AttachmentCategory.Invoice)
        .GroupBy(file => file.ClaimLink.AttachmentId)
        .Select(group => group.First())
        .ToArray();

    public int InvoiceCount => InvoiceFiles.Count;
    public int SupportingFileCount => Files
        .Where(file => file.ClaimLink.Category != AttachmentCategory.Invoice)
        .Select(file => file.ClaimLink.AttachmentId)
        .Distinct()
        .Count();
    public int ProblemInvoiceCount => InvoiceFiles.Count(file => file.Invoice is { } invoice &&
        (invoice.VerificationStatus == InvoiceVerificationStatus.Invalid ||
         invoice.DuplicateStatus is InvoiceDuplicateStatus.ExactFileDuplicate or InvoiceDuplicateStatus.IdentityDuplicate or InvoiceDuplicateStatus.PossibleDuplicate ||
         invoice.ProcessingStatus is InvoiceDocumentProcessingStatus.Failed or InvoiceDocumentProcessingStatus.Unsupported or InvoiceDocumentProcessingStatus.NeedsReview));
    public int AwaitingConfirmationInvoiceCount => InvoiceFiles.Count(file => file.Invoice == null ||
        (file.Invoice.VerificationStatus != InvoiceVerificationStatus.MachineConfirmed &&
         file.Invoice.VerificationStatus != InvoiceVerificationStatus.Invalid &&
         file.Invoice.ProcessingStatus is not InvoiceDocumentProcessingStatus.Failed and not InvoiceDocumentProcessingStatus.Unsupported and not InvoiceDocumentProcessingStatus.NeedsReview));
    public int ConfirmedInvoiceCount => InvoiceFiles.Count(file => file.Invoice is { } invoice &&
        invoice.VerificationStatus == InvoiceVerificationStatus.MachineConfirmed &&
        invoice.DuplicateStatus == InvoiceDuplicateStatus.Clear &&
        invoice.ProcessingStatus == InvoiceDocumentProcessingStatus.Confirmed);
    public int AllocatedInvoiceCount => ConfirmedInvoiceCount;
    public IReadOnlyList<ExpenseEvidenceFile> ConfirmedInvoiceFiles => InvoiceFiles.Where(file => file.Invoice is { } invoice &&
        invoice.VerificationStatus == InvoiceVerificationStatus.MachineConfirmed &&
        invoice.DuplicateStatus == InvoiceDuplicateStatus.Clear &&
        invoice.ProcessingStatus == InvoiceDocumentProcessingStatus.Confirmed).ToArray();
}
public sealed record ExpenseEvidencePickerViewModel(ExpenseClaimDetailsViewModel ClaimModel, ExpenseItem Item);
public sealed record ExistingExpenseEvidencePickerViewModel(ExpenseClaimDetailsViewModel ClaimModel, ExpenseItem Item);
