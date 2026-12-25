using System.Diagnostics.CodeAnalysis;
using Aiursoft.DbTools;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Entities;

[ExcludeFromCodeCoverage]
public abstract class EmployeeCenterDbContext(DbContextOptions options) : IdentityDbContext<User>(options), ICanMigrate
{
    /// <summary>
    /// Stores global system configurations as key-value pairs.
    /// </summary>
    public DbSet<GlobalSetting> GlobalSettings => Set<GlobalSetting>();

    public DbSet<CurrencyDefinition> CurrencyDefinitions => Set<CurrencyDefinition>();

    public DbSet<ExchangeRateDefinition> ExchangeRateDefinitions => Set<ExchangeRateDefinition>();

    /// <summary>
    /// Manages employee monthly salary records, including earnings, deductions, insurance contributions, and taxes.
    /// </summary>
    public DbSet<Payroll> Payrolls => Set<Payroll>();

    /// <summary>
    /// Stores public SSH keys for employees, used for server or repository access.
    /// </summary>
    public DbSet<SshKey> SshKeys => Set<SshKey>();

    /// <summary>
    /// Secure storage for shared accounts and passwords, including secrets and optional attachments.
    /// </summary>
    public DbSet<Password> Passwords => Set<Password>();

    /// <summary>
    /// Manages permissions for shared passwords, defining which users or roles can access them.
    /// </summary>
    public DbSet<PasswordShare> PasswordShares => Set<PasswordShare>();

    /// <summary>
    /// Tracks system or operational incidents, including severity, status, and post-mortem details.
    /// </summary>
    public DbSet<Incident> Incidents => Set<Incident>();

    /// <summary>
    /// Stores comments and system-generated logs related to specific incidents.
    /// </summary>
    public DbSet<IncidentComment> IncidentComments => Set<IncidentComment>();

    /// <summary>
    /// Records history of changes to users' bank account information for payroll auditing.
    /// </summary>
    public DbSet<BankCardChangeLog> BankCardChangeLogs => Set<BankCardChangeLog>();

    /// <summary>
    /// Tracks annual and sick leave allocations for employees, including carried-over leave.
    /// </summary>
    public DbSet<LeaveBalance> LeaveBalances => Set<LeaveBalance>();

    /// <summary>
    /// Manages employee leave requests, tracking dates, approval status, and reviewer details.
    /// </summary>
    public DbSet<LeaveApplication> LeaveApplications => Set<LeaveApplication>();

    /// <summary>
    /// Defines the sequence of tasks for new employee onboarding.
    /// </summary>
    public DbSet<OnboardingTask> OnboardingTasks => Set<OnboardingTask>();

    /// <summary>
    /// Tracks the progress and completion of onboarding tasks for each user.
    /// </summary>
    public DbSet<OnboardingTaskLog> OnboardingTaskLogs => Set<OnboardingTaskLog>();

    /// <summary>
    /// Stores legal entity information for the company, supporting multiple jurisdictions and tax details.
    /// </summary>
    public DbSet<CompanyEntity> CompanyEntities => Set<CompanyEntity>();

    /// <summary>
    /// Audit logs for changes made to company entity records.
    /// </summary>
    public DbSet<CompanyEntityLog> CompanyEntityLogs => Set<CompanyEntityLog>();

    /// <summary>
    /// Manages financial accounts (bank, cash, etc.) associated with company entities.
    /// </summary>
    public DbSet<FinanceAccount> FinanceAccounts => Set<FinanceAccount>();

    /// <summary>
    /// Records financial transfers between accounts, supporting multiple currencies and linked invoices.
    /// </summary>
    public DbSet<Transaction> Transactions => Set<Transaction>();

    /// <summary>
    /// Groups physical assets into categories (e.g., Laptops, Monitors).
    /// </summary>
    public DbSet<AssetCategory> AssetCategories => Set<AssetCategory>();

    /// <summary>
    /// Defines specific hardware models within an asset category.
    /// </summary>
    public DbSet<AssetModel> AssetModels => Set<AssetModel>();

    /// <summary>
    /// Stores physical locations where assets or servers can be situated.
    /// </summary>
    public DbSet<Location> Locations => Set<Location>();

    /// <summary>
    /// Tracks suppliers from whom assets or services are purchased.
    /// </summary>
    public DbSet<Vendor> Vendors => Set<Vendor>();

    /// <summary>
    /// Tracks physical hardware assets, their status, assignment, and purchase details.
    /// </summary>
    public DbSet<Asset> Assets => Set<Asset>();

    public DbSet<AssetCandidate> AssetCandidates => Set<AssetCandidate>();

    /// <summary>
    /// Audit logs for changes and movements of physical assets.
    /// </summary>
    public DbSet<AssetHistory> AssetHistories => Set<AssetHistory>();

    /// <summary>
    /// Manages non-physical assets like software licenses, domain names, or certificates.
    /// </summary>
    public DbSet<IntangibleAsset> IntangibleAssets => Set<IntangibleAsset>();

    /// <summary>
    /// Stores digital copies of company contracts and tracks their status.
    /// </summary>
    public DbSet<Contract> Contracts => Set<Contract>();

    /// <summary>
    /// Hierarchical folder structure for organizing company contracts.
    /// </summary>
    public DbSet<ContractFolder> ContractFolders => Set<ContractFolder>();

    /// <summary>
    /// Stores results from OCR processing of contract files, including plain text and structured data.
    /// </summary>
    public DbSet<ContractOcrResult> ContractOcrResults => Set<ContractOcrResult>();

    /// <summary>
    /// Defines billing relationships between entities, often linked to contracts for recurring payments.
    /// </summary>
    public DbSet<CollectionChannel> CollectionChannels => Set<CollectionChannel>();

    /// <summary>
    /// Tracks individual payment records (expected vs actual) within a collection channel.
    /// </summary>
    public DbSet<CollectionRecord> CollectionRecords => Set<CollectionRecord>();

    /// <summary>
    /// Records employee career progression, including changes in job levels and titles.
    /// </summary>
    public DbSet<PromotionHistory> PromotionHistories => Set<PromotionHistory>();

    /// <summary>
    /// Stores weekly status updates submitted by employees.
    /// </summary>
    public DbSet<WeeklyReport> WeeklyReports => Set<WeeklyReport>();

    /// <summary>
    /// Links weekly reports to specific requirements or projects to track hours spent.
    /// </summary>
    public DbSet<WeeklyReportRequirement> WeeklyReportRequirements => Set<WeeklyReportRequirement>();

    /// <summary>
    /// Simple personal note-taking space for users.
    /// </summary>
    public DbSet<Notepad> Notepads => Set<Notepad>();

    /// <summary>
    /// Stores internal documentation, guides, or technical blueprints in Markdown format.
    /// </summary>
    public DbSet<Blueprint> Blueprints => Set<Blueprint>();

    /// <summary>
    /// Hierarchical folder structure for organizing blueprints.
    /// </summary>
    public DbSet<BlueprintFolder> BlueprintFolders => Set<BlueprintFolder>();

    /// <summary>
    /// Manages project requirements or feature requests and their lifecycle.
    /// </summary>
    public DbSet<Requirement> Requirements => Set<Requirement>();

    /// <summary>
    /// Stores customers that own external or internal business projects.
    /// </summary>
    public DbSet<Customer> Customers => Set<Customer>();

    /// <summary>
    /// Stores business projects independently from GitLab repositories and requirement proposals.
    /// </summary>
    public DbSet<Project> Projects => Set<Project>();

    public DbSet<CostObject> CostObjects => Set<CostObject>();

    public DbSet<ProjectMember> ProjectMembers => Set<ProjectMember>();

    public DbSet<ProjectNode> ProjectNodes => Set<ProjectNode>();

    public DbSet<ProjectStatusHistory> ProjectStatusHistories => Set<ProjectStatusHistory>();

    public DbSet<DocumentSequence> DocumentSequences => Set<DocumentSequence>();

    public DbSet<Attachment> Attachments => Set<Attachment>();

    public DbSet<ExpenseItemEvidenceLink> ExpenseItemEvidenceLinks => Set<ExpenseItemEvidenceLink>();
    public DbSet<AttachmentLink> AttachmentLinks => Set<AttachmentLink>();

    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();

    public DbSet<LegacyMigrationBatch> LegacyMigrationBatches => Set<LegacyMigrationBatch>();

    public DbSet<LegacyMigrationRecord> LegacyMigrationRecords => Set<LegacyMigrationRecord>();

    public DbSet<LegacyMigrationFailure> LegacyMigrationFailures => Set<LegacyMigrationFailure>();

    public DbSet<LegacyCutoverMarker> LegacyCutoverMarkers => Set<LegacyCutoverMarker>();

    public DbSet<LegacyAttachmentRegistration> LegacyAttachmentRegistrations => Set<LegacyAttachmentRegistration>();

    /// <summary>
    /// Facilitates discussion on requirements with threaded comments.
    /// </summary>
    public DbSet<RequirementComment> RequirementComments => Set<RequirementComment>();

    /// <summary>
    /// Lists DNS service providers used by the company.
    /// </summary>
    public DbSet<DnsProvider> DnsProviders => Set<DnsProvider>();

    /// <summary>
    /// Infrastructure providers (Cloud, Data Center) for servers.
    /// </summary>
    public DbSet<Provider> Providers => Set<Provider>();

    /// <summary>
    /// Tracks physical or virtual servers, their network details, and ownership.
    /// </summary>
    public DbSet<Server> Servers => Set<Server>();

    /// <summary>
    /// Manages deployed services, tracking domains, protocols, and integration details.
    /// </summary>
    public DbSet<Service> Services => Set<Service>();

    /// <summary>
    /// Tracks public hostnames that intentionally redirect to a registered service.
    /// </summary>
    public DbSet<DomainAlias> DomainAliases => Set<DomainAlias>();

    /// <summary>
    /// Stores contact information and details for company customers or external partners.
    /// </summary>
    public DbSet<CustomerRelationship> CustomerRelationships => Set<CustomerRelationship>();

    /// <summary>
    /// Manages marketing channels, target audiences, and responsible managers.
    /// </summary>
    public DbSet<MarketChannel> MarketChannels => Set<MarketChannel>();

    /// <summary>
    /// Defines individual questions for surveys or feedback forms (Signals).
    /// </summary>
    public DbSet<SignalQuestion> SignalQuestions => Set<SignalQuestion>();

    /// <summary>
    /// Collections of questions organized into surveys or questionnaires.
    /// </summary>
    public DbSet<SignalQuestionnaire> SignalQuestionnaires => Set<SignalQuestionnaire>();

    /// <summary>
    /// Mapping table defining the order of questions within a questionnaire.
    /// </summary>
    public DbSet<SignalQuestionnaireQuestion> SignalQuestionnaireQuestions => Set<SignalQuestionnaireQuestion>();

    /// <summary>
    /// Stores user submissions for a specific questionnaire.
    /// </summary>
    public DbSet<SignalResponse> SignalResponses => Set<SignalResponse>();

    /// <summary>
    /// Stores individual answers within a user's questionnaire submission.
    /// </summary>
    public DbSet<SignalQuestionResponse> SignalQuestionResponses => Set<SignalQuestionResponse>();

    /// <summary>
    /// Overrides default holiday rules (e.g., marking weekends as work days).
    /// </summary>
    public DbSet<AdjustedHoliday> AdjustedHolidays => Set<AdjustedHoliday>();

    /// <summary>
    /// Manages employee expense reimbursement requests and their approval status.
    /// </summary>
    public DbSet<Reimbursement> Reimbursements => Set<Reimbursement>();

    public DbSet<ExpenseClaim> ExpenseClaims => Set<ExpenseClaim>();

    public DbSet<ExpenseItem> ExpenseItems => Set<ExpenseItem>();

    public DbSet<ExpenseCostAllocation> ExpenseCostAllocations => Set<ExpenseCostAllocation>();

    public DbSet<ExpenseApprovalTask> ExpenseApprovalTasks => Set<ExpenseApprovalTask>();

    public DbSet<ExpenseClaimStatusHistory> ExpenseClaimStatusHistories => Set<ExpenseClaimStatusHistory>();

    public DbSet<ExpenseInvoiceValidationIssue> ExpenseInvoiceValidationIssues => Set<ExpenseInvoiceValidationIssue>();

    public DbSet<ExpenseTransportDetail> ExpenseTransportDetails => Set<ExpenseTransportDetail>();

    public DbSet<ExpenseLodgingDetail> ExpenseLodgingDetails => Set<ExpenseLodgingDetail>();

    public DbSet<ExpenseMealDetail> ExpenseMealDetails => Set<ExpenseMealDetail>();

    public DbSet<ExpensePrivateCarDetail> ExpensePrivateCarDetails => Set<ExpensePrivateCarDetail>();

    public DbSet<ExpenseFuelDetail> ExpenseFuelDetails => Set<ExpenseFuelDetail>();

    public DbSet<ExpenseTollDetail> ExpenseTollDetails => Set<ExpenseTollDetail>();

    public DbSet<ExpenseParkingDetail> ExpenseParkingDetails => Set<ExpenseParkingDetail>();

    public DbSet<ExpenseRideHailingDetail> ExpenseRideHailingDetails => Set<ExpenseRideHailingDetail>();

    public DbSet<ExpenseDetailDefinition> ExpenseDetailDefinitions => Set<ExpenseDetailDefinition>();

    public DbSet<ExpenseDetailValue> ExpenseDetailValues => Set<ExpenseDetailValue>();

    public DbSet<ExpenseStandard> ExpenseStandards => Set<ExpenseStandard>();

    public DbSet<ExpenseStandardEvaluation> ExpenseStandardEvaluations => Set<ExpenseStandardEvaluation>();

    public DbSet<ExpenseNoInvoiceException> ExpenseNoInvoiceExceptions => Set<ExpenseNoInvoiceException>();

    public DbSet<SalesContract> SalesContracts => Set<SalesContract>();

    public DbSet<InvoicePlan> InvoicePlans => Set<InvoicePlan>();

    public DbSet<InvoiceApplication> InvoiceApplications => Set<InvoiceApplication>();
    public DbSet<SalesInvoiceIssuanceBatch> SalesInvoiceIssuanceBatches => Set<SalesInvoiceIssuanceBatch>();
    public DbSet<InvoiceApplicationLine> InvoiceApplicationLines => Set<InvoiceApplicationLine>();
    public DbSet<InvoiceApprovalTask> InvoiceApprovalTasks => Set<InvoiceApprovalTask>();

    public DbSet<SalesInvoice> SalesInvoices => Set<SalesInvoice>();

    public DbSet<Receivable> Receivables => Set<Receivable>();

    public DbSet<Receipt> Receipts => Set<Receipt>();

    public DbSet<ReceiptAllocation> ReceiptAllocations => Set<ReceiptAllocation>();

    public DbSet<ProjectBudget> ProjectBudgets => Set<ProjectBudget>();

    public DbSet<ProjectBudgetCommitment> ProjectBudgetCommitments => Set<ProjectBudgetCommitment>();

    public DbSet<ProjectCost> ProjectCosts => Set<ProjectCost>();

    public DbSet<Payment> Payments => Set<Payment>();

    public DbSet<PaymentAllocation> PaymentAllocations => Set<PaymentAllocation>();

    public DbSet<PaymentApprovalTask> PaymentApprovalTasks => Set<PaymentApprovalTask>();

    public DbSet<InvoiceDocument> InvoiceDocuments => Set<InvoiceDocument>();

    public DbSet<DocumentProcessingJob> DocumentProcessingJobs => Set<DocumentProcessingJob>();

    public DbSet<DocumentExtraction> DocumentExtractions => Set<DocumentExtraction>();

    public DbSet<InvoiceAllocation> InvoiceAllocations => Set<InvoiceAllocation>();

    public DbSet<InvoiceExtractionCandidate> InvoiceExtractionCandidates => Set<InvoiceExtractionCandidate>();

    public DbSet<InvoiceConfirmationRecord> InvoiceConfirmationRecords => Set<InvoiceConfirmationRecord>();

    public DbSet<InvoiceDuplicateCandidate> InvoiceDuplicateCandidates => Set<InvoiceDuplicateCandidate>();

    public DbSet<InvoiceDuplicateDetectionLock> InvoiceDuplicateDetectionLocks => Set<InvoiceDuplicateDetectionLock>();

    public DbSet<Supplier> Suppliers => Set<Supplier>();

    public DbSet<PurchaseContract> PurchaseContracts => Set<PurchaseContract>();

    public DbSet<SupplierInvoice> SupplierInvoices => Set<SupplierInvoice>();

    public DbSet<SupplierInvoicePreparation> SupplierInvoicePreparations => Set<SupplierInvoicePreparation>();
    public DbSet<SupplierInvoiceExtraction> SupplierInvoiceExtractions => Set<SupplierInvoiceExtraction>();

    public DbSet<PurchaseContractPaymentMilestone> PurchaseContractPaymentMilestones => Set<PurchaseContractPaymentMilestone>();
    public DbSet<SupplierPrepayment> SupplierPrepayments => Set<SupplierPrepayment>();
    public DbSet<SupplierPrepaymentApprovalTask> SupplierPrepaymentApprovalTasks => Set<SupplierPrepaymentApprovalTask>();
    public DbSet<SupplierAdvanceOffset> SupplierAdvanceOffsets => Set<SupplierAdvanceOffset>();

    public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();

    public DbSet<PurchaseOrderLine> PurchaseOrderLines => Set<PurchaseOrderLine>();

    public DbSet<PurchaseOrderAllocation> PurchaseOrderAllocations => Set<PurchaseOrderAllocation>();

    public DbSet<PurchaseOrderApprovalTask> PurchaseOrderApprovalTasks => Set<PurchaseOrderApprovalTask>();

    public DbSet<DeliveryAcceptance> DeliveryAcceptances => Set<DeliveryAcceptance>();

    public DbSet<DeliveryAcceptanceLine> DeliveryAcceptanceLines => Set<DeliveryAcceptanceLine>();

    public DbSet<PurchaseOrderDeliveryClaim> PurchaseOrderDeliveryClaims => Set<PurchaseOrderDeliveryClaim>();

    public DbSet<DeliveryAcceptanceApprovalTask> DeliveryAcceptanceApprovalTasks => Set<DeliveryAcceptanceApprovalTask>();

    public DbSet<Payable> Payables => Set<Payable>();

    public DbSet<PaymentSettlement> PaymentSettlements => Set<PaymentSettlement>();

    /// <summary>
    /// Stores results from OCR processing of transaction attachments (Invoices, MT103s, Payment Vouchers).
    /// </summary>
    public DbSet<TransactionOcrResult> TransactionOcrResults => Set<TransactionOcrResult>();

    /// <summary>
    /// Stores uploaded audio recordings that are transcribed to text via the ASR service.
    /// </summary>
    public DbSet<Audio> Audios => Set<Audio>();

    public DbSet<AudioFileDeletion> AudioFileDeletions => Set<AudioFileDeletion>();

    public DbSet<AudioShare> AudioShares => Set<AudioShare>();

    /// <summary>
    /// Stores plain-text transcripts produced by the ASR service for audio recordings.
    /// </summary>
    public DbSet<AudioAsrResult> AudioAsrResults => Set<AudioAsrResult>();

    public DbSet<AudioAsrSegment> AudioAsrSegments => Set<AudioAsrSegment>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<ContractOcrResult>()
            .HasIndex(r => r.ContractId)
            .IsUnique();

        builder.Entity<Reimbursement>(entity =>
        {
            entity.HasOne(item => item.Submitter).WithMany()
                .HasForeignKey(item => item.SubmitterId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(item => item.ReviewedBy).WithMany()
                .HasForeignKey(item => item.ReviewedById).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<CollectionChannel>(entity =>
        {
            entity.HasOne(item => item.Payer).WithMany()
                .HasForeignKey(item => item.PayerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(item => item.Payee).WithMany()
                .HasForeignKey(item => item.PayeeId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(item => item.Contract).WithMany(item => item.CollectionChannels)
                .HasForeignKey(item => item.ContractId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<CollectionRecord>(entity =>
        {
            entity.HasOne(item => item.Channel).WithMany(item => item.Records)
                .HasForeignKey(item => item.ChannelId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<TransactionOcrResult>()
            .HasIndex(r => new { r.TransactionId, r.AttachmentType })
            .IsUnique();

        builder.Entity<CurrencyDefinition>(entity =>
        {
            entity.Property(currency => currency.Code).HasMaxLength(10);
            entity.Property(currency => currency.Version).IsConcurrencyToken();
            entity.HasIndex(currency => new { currency.IsActive, currency.DisplayOrder, currency.Code });
        });

        builder.Entity<ExchangeRateDefinition>(entity =>
        {
            entity.HasIndex(rate => new { rate.FromCurrencyCode, rate.ToCurrencyCode, rate.EffectiveFrom }).IsUnique();
            entity.HasIndex(rate => new { rate.FromCurrencyCode, rate.ToCurrencyCode, rate.IsActive, rate.EffectiveFrom });
            entity.Property(rate => rate.Rate).HasPrecision(19, 8);
            entity.Property(rate => rate.Version).IsConcurrencyToken();
            entity.HasOne(rate => rate.FromCurrency).WithMany(currency => currency.RatesFrom)
                .HasForeignKey(rate => rate.FromCurrencyCode).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(rate => rate.ToCurrency).WithMany(currency => currency.RatesTo)
                .HasForeignKey(rate => rate.ToCurrencyCode).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<CompanyEntity>(entity =>
        {
            entity.HasIndex(company => company.CustomerCode).IsUnique();
        });

        builder.Entity<Customer>(entity =>
        {
            entity.HasIndex(customer => customer.Code).IsUnique();
            entity.HasIndex(customer => customer.CompanyEntityId).IsUnique();
            entity.Property(customer => customer.Version).IsConcurrencyToken();
            entity.HasOne(customer => customer.CompanyEntity)
                .WithOne(company => company.Customer)
                .HasForeignKey<Customer>(customer => customer.CompanyEntityId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<Project>(entity =>
        {
            entity.HasIndex(project => project.Code).IsUnique();
            entity.Property(project => project.BudgetAmount).HasPrecision(19, 4);
            entity.Property(project => project.Version).IsConcurrencyToken();
            entity.HasOne(project => project.Customer)
                .WithMany(customer => customer.Projects)
                .HasForeignKey(project => project.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(project => project.OwningCompanyEntity)
                .WithMany()
                .HasForeignKey(project => project.OwningCompanyEntityId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(project => project.Manager)
                .WithMany()
                .HasForeignKey(project => project.ManagerId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(project => project.CreatedBy)
                .WithMany()
                .HasForeignKey(project => project.CreatedById)
                .OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<CostObject>(entity =>
        {
            entity.HasIndex(costObject => costObject.Code).IsUnique();
            entity.HasIndex(costObject => costObject.ProjectId).IsUnique();
            entity.Property(costObject => costObject.Version).IsConcurrencyToken();
            entity.HasOne(costObject => costObject.Project)
                .WithOne(project => project.CostObject)
                .HasForeignKey<CostObject>(costObject => costObject.ProjectId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(costObject => costObject.CompanyEntity)
                .WithMany()
                .HasForeignKey(costObject => costObject.CompanyEntityId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<ProjectMember>(entity =>
        {
            entity.HasIndex(member => new { member.ProjectId, member.UserId }).IsUnique();
            entity.HasOne(member => member.Project)
                .WithMany(project => project.Members)
                .HasForeignKey(member => member.ProjectId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(member => member.User)
                .WithMany()
                .HasForeignKey(member => member.UserId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<ProjectNode>(entity =>
        {
            entity.HasIndex(node => new { node.ProjectId, node.Sequence }).IsUnique();
            entity.Property(node => node.ProgressWeight).HasPrecision(5, 2);
            entity.Property(node => node.CompletionPercentage).HasPrecision(5, 2);
            entity.Property(node => node.Version).IsConcurrencyToken();
            entity.HasOne(node => node.Project)
                .WithMany(project => project.Nodes)
                .HasForeignKey(node => node.ProjectId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(node => node.Owner)
                .WithMany()
                .HasForeignKey(node => node.OwnerId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<ProjectStatusHistory>(entity =>
        {
            entity.HasIndex(history => new { history.ProjectId, history.ChangedAt });
            entity.HasOne(history => history.Project)
                .WithMany(project => project.StatusHistory)
                .HasForeignKey(history => history.ProjectId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(history => history.ChangedBy)
                .WithMany()
                .HasForeignKey(history => history.ChangedById)
                .OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<DocumentSequence>(entity =>
        {
            entity.HasIndex(sequence => new { sequence.DocumentType, sequence.Year }).IsUnique();
            entity.Property(sequence => sequence.Version).IsConcurrencyToken();
        });

        builder.Entity<Attachment>(entity =>
        {
            entity.HasIndex(attachment => new { attachment.StorageArea, attachment.StoragePath }).IsUnique();
            entity.HasIndex(attachment => attachment.Sha256);
            entity.HasIndex(attachment => new { attachment.ScanStatus, attachment.CreatedAt });
            entity.Property(attachment => attachment.Version).IsConcurrencyToken();
            entity.HasOne(attachment => attachment.UploadedBy)
                .WithMany()
                .HasForeignKey(attachment => attachment.UploadedById)
                .OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<ExpenseItemEvidenceLink>(entity =>
        {
            entity.HasIndex(link => new { link.ExpenseItemId, link.AttachmentLinkId }).IsUnique();
            entity.Property(link => link.Version).IsConcurrencyToken();
            entity.HasOne(link => link.ExpenseItem).WithMany().HasForeignKey(link => link.ExpenseItemId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(link => link.AttachmentLink).WithMany().HasForeignKey(link => link.AttachmentLinkId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(link => link.CreatedBy).WithMany().HasForeignKey(link => link.CreatedById).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<AttachmentLink>(entity =>
        {
            entity.HasIndex(link => new { link.AttachmentId, link.OwnerType, link.OwnerId, link.Category }).IsUnique();
            entity.HasIndex(link => new { link.OwnerType, link.OwnerId, link.RemovedAt });
            entity.HasOne(link => link.Attachment)
                .WithMany(attachment => attachment.Links)
                .HasForeignKey(link => link.AttachmentId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(link => link.CreatedBy)
                .WithMany()
                .HasForeignKey(link => link.CreatedById)
                .OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<AuditEntry>(entity =>
        {
            entity.HasIndex(audit => new { audit.TargetType, audit.TargetId, audit.OccurredAt });
            entity.HasIndex(audit => audit.CorrelationId);
        });

        builder.Entity<OutboxMessage>(entity =>
        {
            entity.HasIndex(message => new { message.ProcessedAt, message.NextAttemptAt, message.OccurredAt });
            entity.Property(message => message.Version).IsConcurrencyToken();
        });

        builder.Entity<IdempotencyRecord>(entity =>
        {
            entity.HasIndex(record => new { record.Scope, record.Key }).IsUnique();
            entity.HasIndex(record => record.ExpiresAt);
            entity.Property(record => record.Version).IsConcurrencyToken();
        });

        builder.Entity<LegacyMigrationBatch>(entity =>
        {
            entity.HasIndex(batch => new { batch.SourceKind, batch.CreationTime });
            entity.HasIndex(batch => new { batch.Status, batch.UpdateTime });
            entity.HasIndex(batch => batch.ExecutionLease).IsUnique();
            entity.Property(batch => batch.Version).IsConcurrencyToken();
            entity.HasOne(batch => batch.Operator).WithMany()
                .HasForeignKey(batch => batch.OperatorId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(batch => batch.LeaseRevokedBy).WithMany()
                .HasForeignKey(batch => batch.LeaseRevokedById).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<LegacyMigrationRecord>(entity =>
        {
            entity.HasIndex(record => record.SuccessfulIdentity).IsUnique();
            entity.HasIndex(record => new { record.SourceSystem, record.SourceType, record.LegacyId });
            entity.HasIndex(record => new { record.BatchId, record.Outcome });
            entity.Property(record => record.Version).IsConcurrencyToken();
            entity.HasOne(record => record.Batch).WithMany(batch => batch.Records)
                .HasForeignKey(record => record.BatchId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(record => record.SupersededByRecord).WithMany()
                .HasForeignKey(record => record.SupersededByRecordId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(record => record.ResolvedBy).WithMany()
                .HasForeignKey(record => record.ResolvedById).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<LegacyMigrationFailure>(entity =>
        {
            entity.HasIndex(failure => new { failure.BatchId, failure.ErrorCode });
            entity.HasIndex(failure => new { failure.SourceSystem, failure.SourceType, failure.LegacyId });
            entity.HasOne(failure => failure.Batch).WithMany(batch => batch.Failures)
                .HasForeignKey(failure => failure.BatchId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(failure => failure.Record).WithMany(record => record.Failures)
                .HasForeignKey(failure => failure.RecordId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(failure => failure.SupersededByRecord).WithMany()
                .HasForeignKey(failure => failure.SupersededByRecordId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(failure => failure.ResolvedBy).WithMany()
                .HasForeignKey(failure => failure.ResolvedById).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<LegacyCutoverMarker>(entity =>
        {
            entity.Property(marker => marker.Version).IsConcurrencyToken();
            entity.HasOne(marker => marker.FinalizedBy).WithMany()
                .HasForeignKey(marker => marker.FinalizedById).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<LegacyAttachmentRegistration>(entity =>
        {
            entity.HasIndex(registration => new
            {
                registration.SourceSystem,
                registration.SourceType,
                registration.LegacyId,
                registration.SourceField
            }).IsUnique();
            entity.HasIndex(registration => registration.FileSha256);
            entity.HasOne(registration => registration.Attachment).WithMany()
                .HasForeignKey(registration => registration.AttachmentId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<ExpenseClaim>(entity =>
        {
            entity.HasIndex(claim => claim.ClaimNo).IsUnique();
            entity.HasIndex(claim => new { claim.LegacySource, claim.LegacyId }).IsUnique();
            entity.HasIndex(claim => new { claim.SubmitterId, claim.CreationTime });
            entity.HasIndex(claim => new { claim.BusinessStatus, claim.UpdateTime });
            entity.HasIndex(claim => new { claim.LegacySource, claim.LegacyId }).IsUnique();
            entity.Property(claim => claim.SubmittedTotal).HasPrecision(19, 4);
            entity.Property(claim => claim.ApprovedTotal).HasPrecision(19, 4);
            entity.Property(claim => claim.Version).IsConcurrencyToken();
            entity.HasOne(claim => claim.Submitter)
                .WithMany()
                .HasForeignKey(claim => claim.SubmitterId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(claim => claim.CompanyEntity)
                .WithMany()
                .HasForeignKey(claim => claim.CompanyEntityId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(claim => claim.PaidBy)
                .WithMany()
                .HasForeignKey(claim => claim.PaidById)
                .OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<ExpenseInvoiceValidationIssue>(entity =>
        {
            entity.HasIndex(issue => new { issue.ExpenseClaimId, issue.DetectedAt });
            entity.HasIndex(issue => issue.ExpenseItemId);
            entity.HasIndex(issue => issue.InvoiceDocumentId);
            entity.Property(issue => issue.ExpectedAmount).HasPrecision(19, 4);
            entity.Property(issue => issue.RecognizedAmount).HasPrecision(19, 4);
            entity.HasOne(issue => issue.ExpenseClaim).WithMany(claim => claim.InvoiceValidationIssues)
                .HasForeignKey(issue => issue.ExpenseClaimId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(issue => issue.ExpenseItem).WithMany()
                .HasForeignKey(issue => issue.ExpenseItemId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(issue => issue.InvoiceDocument).WithMany()
                .HasForeignKey(issue => issue.InvoiceDocumentId).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<ExpenseItem>(entity =>
        {
            entity.HasIndex(item => new { item.ExpenseClaimId, item.Sequence }).IsUnique();
            entity.HasIndex(item => new { item.ExpenseClaimId, item.IsDeleted });
            entity.HasIndex(item => item.CostObjectId);
            entity.Property(item => item.OriginalAmount).HasPrecision(19, 4);
            entity.Property(item => item.ExchangeRate).HasPrecision(19, 8);
            entity.Property(item => item.ReimbursableAmount).HasPrecision(19, 4);
            entity.Property(item => item.ApprovedAmount).HasPrecision(19, 4);
            entity.Property(item => item.Version).IsConcurrencyToken();
            entity.HasOne(item => item.ExpenseClaim)
                .WithMany(claim => claim.Items)
                .HasForeignKey(item => item.ExpenseClaimId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(item => item.PaidBy)
                .WithMany()
                .HasForeignKey(item => item.PaidById)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(item => item.CostObject)
                .WithMany()
                .HasForeignKey(item => item.CostObjectId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<ExpenseTransportDetail>(entity =>
        {
            entity.HasOne(detail => detail.ExpenseItem).WithOne(item => item.TransportDetail)
                .HasForeignKey<ExpenseTransportDetail>(detail => detail.ExpenseItemId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ExpenseLodgingDetail>(entity =>
        {
            entity.HasOne(detail => detail.ExpenseItem).WithOne(item => item.LodgingDetail)
                .HasForeignKey<ExpenseLodgingDetail>(detail => detail.ExpenseItemId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ExpenseMealDetail>(entity =>
        {
            entity.HasOne(detail => detail.ExpenseItem).WithOne(item => item.MealDetail)
                .HasForeignKey<ExpenseMealDetail>(detail => detail.ExpenseItemId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ExpensePrivateCarDetail>(entity =>
        {
            entity.Property(detail => detail.DistanceKm).HasPrecision(19, 4);
            entity.Property(detail => detail.RatePerKm).HasPrecision(19, 4);
            entity.HasOne(detail => detail.ExpenseItem).WithOne(item => item.PrivateCarDetail)
                .HasForeignKey<ExpensePrivateCarDetail>(detail => detail.ExpenseItemId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ExpenseFuelDetail>(entity =>
        {
            entity.Property(detail => detail.TaxRate).HasPrecision(9, 6);
            entity.Property(detail => detail.DistanceKm).HasPrecision(19, 4);
            entity.HasOne(detail => detail.ExpenseItem).WithOne(item => item.FuelDetail)
                .HasForeignKey<ExpenseFuelDetail>(detail => detail.ExpenseItemId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ExpenseTollDetail>(entity =>
        {
            entity.HasOne(detail => detail.ExpenseItem).WithOne(item => item.TollDetail)
                .HasForeignKey<ExpenseTollDetail>(detail => detail.ExpenseItemId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ExpenseParkingDetail>(entity =>
        {
            entity.HasOne(detail => detail.ExpenseItem).WithOne(item => item.ParkingDetail)
                .HasForeignKey<ExpenseParkingDetail>(detail => detail.ExpenseItemId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ExpenseRideHailingDetail>(entity =>
        {
            entity.Property(detail => detail.DistanceKm).HasPrecision(19, 4);
            entity.HasOne(detail => detail.ExpenseItem).WithOne(item => item.RideHailingDetail)
                .HasForeignKey<ExpenseRideHailingDetail>(detail => detail.ExpenseItemId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ExpenseDetailDefinition>(entity =>
        {
            entity.HasIndex(definition => new { definition.CompanyEntityId, definition.CategoryCode, definition.Key, definition.EffectiveFrom }).IsUnique();
            entity.HasIndex(definition => new { definition.CompanyEntityId, definition.CategoryCode, definition.IsActive });
            entity.Property(definition => definition.Version).IsConcurrencyToken();
            entity.HasOne(definition => definition.CompanyEntity).WithMany()
                .HasForeignKey(definition => definition.CompanyEntityId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<ExpenseDetailValue>(entity =>
        {
            entity.HasIndex(value => new { value.ExpenseItemId, value.DefinitionId }).IsUnique();
            entity.Property(value => value.DecimalValue).HasPrecision(19, 4);
            entity.Property(value => value.Version).IsConcurrencyToken();
            entity.HasOne(value => value.ExpenseItem).WithMany(item => item.DetailValues)
                .HasForeignKey(value => value.ExpenseItemId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(value => value.Definition).WithMany(definition => definition.Values)
                .HasForeignKey(value => value.DefinitionId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<ExpenseStandard>(entity =>
        {
            entity.HasIndex(standard => new { standard.CompanyEntityId, standard.CategoryCode, standard.Currency, standard.EffectiveFrom, standard.RuleVersion }).IsUnique();
            entity.HasIndex(standard => new { standard.CompanyEntityId, standard.CategoryCode, standard.Currency, standard.IsActive });
            entity.Property(standard => standard.LimitAmount).HasPrecision(19, 4);
            entity.Property(standard => standard.Version).IsConcurrencyToken();
            entity.HasOne(standard => standard.CompanyEntity).WithMany()
                .HasForeignKey(standard => standard.CompanyEntityId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<ExpenseStandardEvaluation>(entity =>
        {
            entity.HasIndex(evaluation => new { evaluation.ExpenseClaimId, evaluation.EvaluationBatchId });
            entity.Property(evaluation => evaluation.UnitCount).HasPrecision(19, 4);
            entity.Property(evaluation => evaluation.LimitAmount).HasPrecision(19, 4);
            entity.Property(evaluation => evaluation.AllowedAmount).HasPrecision(19, 4);
            entity.Property(evaluation => evaluation.ActualAmount).HasPrecision(19, 4);
            entity.HasOne(evaluation => evaluation.ExpenseClaim).WithMany(claim => claim.StandardEvaluations)
                .HasForeignKey(evaluation => evaluation.ExpenseClaimId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(evaluation => evaluation.ExpenseItem).WithMany(item => item.StandardEvaluations)
                .HasForeignKey(evaluation => evaluation.ExpenseItemId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(evaluation => evaluation.ExpenseStandard).WithMany()
                .HasForeignKey(evaluation => evaluation.ExpenseStandardId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<ExpenseNoInvoiceException>(entity =>
        {
            entity.HasIndex(exception => exception.ExpenseItemId).IsUnique();
            entity.HasIndex(exception => new { exception.Status, exception.RequestedAt });
            entity.Property(exception => exception.Version).IsConcurrencyToken();
            entity.HasOne(exception => exception.ExpenseItem).WithOne(item => item.NoInvoiceException)
                .HasForeignKey<ExpenseNoInvoiceException>(exception => exception.ExpenseItemId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(exception => exception.RequestedBy).WithMany()
                .HasForeignKey(exception => exception.RequestedById).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(exception => exception.ReviewedBy).WithMany()
                .HasForeignKey(exception => exception.ReviewedById).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<ExpenseCostAllocation>(entity =>
        {
            entity.HasIndex(allocation => new { allocation.ExpenseItemId, allocation.CostObjectId }).IsUnique();
            entity.Property(allocation => allocation.Amount).HasPrecision(19, 4);
            entity.Property(allocation => allocation.Version).IsConcurrencyToken();
            entity.HasOne(allocation => allocation.ExpenseItem)
                .WithMany(item => item.CostAllocations)
                .HasForeignKey(allocation => allocation.ExpenseItemId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(allocation => allocation.CostObject)
                .WithMany()
                .HasForeignKey(allocation => allocation.CostObjectId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<ExpenseApprovalTask>(entity =>
        {
            entity.HasIndex(task => new { task.ExpenseClaimId, task.Attempt, task.StepType, task.ProjectId }).IsUnique();
            entity.HasIndex(task => new { task.AssigneeUserId, task.Status, task.CreationTime });
            entity.HasIndex(task => new { task.RequiredPermission, task.Status, task.CreationTime });
            entity.Property(task => task.Version).IsConcurrencyToken();
            entity.HasOne(task => task.ExpenseClaim)
                .WithMany(claim => claim.ApprovalTasks)
                .HasForeignKey(task => task.ExpenseClaimId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(task => task.Project)
                .WithMany()
                .HasForeignKey(task => task.ProjectId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(task => task.AssigneeUser)
                .WithMany()
                .HasForeignKey(task => task.AssigneeUserId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(task => task.ActedBy)
                .WithMany()
                .HasForeignKey(task => task.ActedById)
                .OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<ExpenseClaimStatusHistory>(entity =>
        {
            entity.HasIndex(history => new { history.ExpenseClaimId, history.OccurredAt });
            entity.HasOne(history => history.ExpenseClaim)
                .WithMany(claim => claim.StatusHistory)
                .HasForeignKey(history => history.ExpenseClaimId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<SalesContract>(entity =>
        {
            entity.HasIndex(contract => new { contract.SellerCompanyEntityId, contract.ContractNo }).IsUnique();
            entity.HasIndex(contract => new { contract.ProjectId, contract.Status });
            entity.Property(contract => contract.ContractAmount).HasPrecision(19, 4);
            entity.Property(contract => contract.TaxRate).HasPrecision(9, 6);
            entity.Property(contract => contract.Version).IsConcurrencyToken();
            entity.Property(contract => contract.FinancialVersion).IsConcurrencyToken();
            entity.HasOne(contract => contract.Project).WithMany()
                .HasForeignKey(contract => contract.ProjectId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(contract => contract.SellerCompanyEntity).WithMany()
                .HasForeignKey(contract => contract.SellerCompanyEntityId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(contract => contract.Customer).WithMany()
                .HasForeignKey(contract => contract.CustomerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(contract => contract.ArchiveContract).WithMany()
                .HasForeignKey(contract => contract.ArchiveContractId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(contract => contract.Owner).WithMany()
                .HasForeignKey(contract => contract.OwnerId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(contract => contract.CreatedBy).WithMany()
                .HasForeignKey(contract => contract.CreatedById).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<InvoicePlan>(entity =>
        {
            entity.HasIndex(plan => new { plan.SalesContractId, plan.Sequence }).IsUnique();
            entity.Property(plan => plan.PlannedAmount).HasPrecision(19, 4);
            entity.Property(plan => plan.Version).IsConcurrencyToken();
            entity.HasOne(plan => plan.SalesContract).WithMany(contract => contract.InvoicePlans)
                .HasForeignKey(plan => plan.SalesContractId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(plan => plan.ProjectNode).WithMany()
                .HasForeignKey(plan => plan.ProjectNodeId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<InvoiceApplication>(entity =>
        {
            entity.HasIndex(application => application.ApplicationNo).IsUnique();
            entity.HasIndex(application => new { application.SalesContractId, application.BusinessStatus });
            entity.HasIndex(application => new { application.ApplicantId, application.CreationTime });
            entity.Property(application => application.RequestedAmount).HasPrecision(19, 4);
            entity.Property(application => application.Version).IsConcurrencyToken();
            entity.HasOne(application => application.SalesContract).WithMany(contract => contract.InvoiceApplications)
                .HasForeignKey(application => application.SalesContractId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(application => application.InvoicePlan).WithMany(plan => plan.InvoiceApplications)
                .HasForeignKey(application => application.InvoicePlanId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(application => application.Applicant).WithMany()
                .HasForeignKey(application => application.ApplicantId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(application => application.IssuedInvoiceBatchSubmittedBy).WithMany()
                .HasForeignKey(application => application.IssuedInvoiceBatchSubmittedById).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(application => application.IssuedInvoiceAcknowledgedBy).WithMany()
                .HasForeignKey(application => application.IssuedInvoiceAcknowledgedById).OnDelete(DeleteBehavior.SetNull);
            entity.HasIndex(application => new { application.ApplicantId, application.BusinessStatus, application.IssuedInvoiceAcknowledgedAt });
        });

        builder.Entity<SalesInvoiceIssuanceBatch>(entity =>
        {
            entity.HasIndex(batch => batch.InvoiceApplicationId).IsUnique();
            entity.HasIndex(batch => new { batch.Status, batch.SubmittedAt });
            entity.Property(batch => batch.ExpectedGrossAmount).HasPrecision(19, 4);
            entity.Property(batch => batch.RecognizedGrossAmount).HasPrecision(19, 4);
            entity.Property(batch => batch.Version).IsConcurrencyToken();
            entity.HasOne(batch => batch.InvoiceApplication).WithMany(application => application.IssuanceBatches)
                .HasForeignKey(batch => batch.InvoiceApplicationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(batch => batch.SubmittedBy).WithMany()
                .HasForeignKey(batch => batch.SubmittedById).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<InvoiceApplicationLine>(entity =>
        {
            entity.HasIndex(line => new { line.InvoiceApplicationId, line.Sequence }).IsUnique();
            entity.Property(line => line.Quantity).HasPrecision(19, 6);
            entity.Property(line => line.UnitPrice).HasPrecision(19, 4);
            entity.Property(line => line.TaxRate).HasPrecision(9, 6);
            entity.Property(line => line.NetAmount).HasPrecision(19, 4);
            entity.Property(line => line.TaxAmount).HasPrecision(19, 4);
            entity.Property(line => line.GrossAmount).HasPrecision(19, 4);
            entity.HasOne(line => line.InvoiceApplication).WithMany(application => application.Lines)
                .HasForeignKey(line => line.InvoiceApplicationId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<InvoiceApprovalTask>(entity =>
        {
            entity.HasIndex(task => new { task.InvoiceApplicationId, task.Attempt, task.StepType }).IsUnique();
            entity.HasIndex(task => new { task.AssigneeUserId, task.Status, task.CreationTime });
            entity.HasIndex(task => new { task.RequiredPermission, task.Status, task.CreationTime });
            entity.Property(task => task.Version).IsConcurrencyToken();
            entity.HasOne(task => task.InvoiceApplication).WithMany(application => application.ApprovalTasks)
                .HasForeignKey(task => task.InvoiceApplicationId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(task => task.AssigneeUser).WithMany()
                .HasForeignKey(task => task.AssigneeUserId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(task => task.ActedBy).WithMany()
                .HasForeignKey(task => task.ActedById).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<SalesInvoice>(entity =>
        {
            entity.HasIndex(invoice => new { invoice.SellerCompanyEntityId, invoice.InvoiceNo }).IsUnique();
            entity.HasIndex(invoice => invoice.IssuedInvoiceAttachmentId).IsUnique();
            entity.HasIndex(invoice => invoice.IssuedInvoiceDocumentId).IsUnique();
            entity.HasIndex(invoice => new { invoice.InvoiceApplicationId, invoice.Status });
            entity.HasIndex(invoice => new { invoice.SalesContractId, invoice.Status });
            entity.Property(invoice => invoice.NetAmount).HasPrecision(19, 4);
            entity.Property(invoice => invoice.TaxAmount).HasPrecision(19, 4);
            entity.Property(invoice => invoice.GrossAmount).HasPrecision(19, 4);
            entity.Property(invoice => invoice.Version).IsConcurrencyToken();
            entity.HasOne(invoice => invoice.SalesContract).WithMany(contract => contract.SalesInvoices)
                .HasForeignKey(invoice => invoice.SalesContractId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(invoice => invoice.InvoiceApplication).WithMany(application => application.SalesInvoices)
                .HasForeignKey(invoice => invoice.InvoiceApplicationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(invoice => invoice.SellerCompanyEntity).WithMany()
                .HasForeignKey(invoice => invoice.SellerCompanyEntityId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(invoice => invoice.Customer).WithMany()
                .HasForeignKey(invoice => invoice.CustomerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(invoice => invoice.IssuedBy).WithMany()
                .HasForeignKey(invoice => invoice.IssuedById).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(invoice => invoice.IssuedInvoiceAttachment).WithMany()
                .HasForeignKey(invoice => invoice.IssuedInvoiceAttachmentId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(invoice => invoice.IssuedInvoiceDocument).WithMany()
                .HasForeignKey(invoice => invoice.IssuedInvoiceDocumentId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<Receivable>(entity =>
        {
            entity.HasIndex(receivable => receivable.SalesInvoiceId).IsUnique();
            entity.HasIndex(receivable => new { receivable.LegacySource, receivable.LegacyId }).IsUnique();
            entity.HasIndex(receivable => new { receivable.ProjectId, receivable.Status, receivable.DueDate });
            entity.HasIndex(receivable => new { receivable.LegacySource, receivable.LegacyId }).IsUnique();
            entity.Property(receivable => receivable.OriginalAmount).HasPrecision(19, 4);
            entity.Property(receivable => receivable.SettledAmount).HasPrecision(19, 4);
            entity.Property(receivable => receivable.Version).IsConcurrencyToken();
            entity.HasOne(receivable => receivable.SalesInvoice).WithOne(invoice => invoice.Receivable)
                .HasForeignKey<Receivable>(receivable => receivable.SalesInvoiceId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(receivable => receivable.Project).WithMany()
                .HasForeignKey(receivable => receivable.ProjectId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(receivable => receivable.Customer).WithMany()
                .HasForeignKey(receivable => receivable.CustomerId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<Receipt>(entity =>
        {
            entity.HasIndex(receipt => receipt.ReceiptNo).IsUnique();
            entity.HasIndex(receipt => new { receipt.LegacySource, receipt.LegacyId }).IsUnique();
            entity.HasIndex(receipt => receipt.LedgerTransactionId).IsUnique();
            entity.HasIndex(receipt => new { receipt.CompanyEntityId, receipt.Status, receipt.ReceivedAt });
            entity.HasIndex(receipt => receipt.BankReference);
            entity.HasIndex(receipt => new { receipt.LegacySource, receipt.LegacyId }).IsUnique();
            entity.Property(receipt => receipt.Amount).HasPrecision(19, 4);
            entity.Property(receipt => receipt.Version).IsConcurrencyToken();
            entity.Property(receipt => receipt.AllocationVersion).IsConcurrencyToken();
            entity.HasOne(receipt => receipt.CompanyEntity).WithMany()
                .HasForeignKey(receipt => receipt.CompanyEntityId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(receipt => receipt.Customer).WithMany()
                .HasForeignKey(receipt => receipt.CustomerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(receipt => receipt.FinanceAccount).WithMany()
                .HasForeignKey(receipt => receipt.FinanceAccountId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(receipt => receipt.LedgerTransaction).WithOne()
                .HasForeignKey<Receipt>(receipt => receipt.LedgerTransactionId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(receipt => receipt.CreatedBy).WithMany()
                .HasForeignKey(receipt => receipt.CreatedById).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(receipt => receipt.ConfirmedBy).WithMany()
                .HasForeignKey(receipt => receipt.ConfirmedById).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<ReceiptAllocation>(entity =>
        {
            entity.HasIndex(allocation => new { allocation.ReceiptId, allocation.ReceivableId }).IsUnique();
            entity.HasIndex(allocation => new { allocation.ReceivableId, allocation.Status });
            entity.Property(allocation => allocation.Amount).HasPrecision(19, 4);
            entity.Property(allocation => allocation.Version).IsConcurrencyToken();
            entity.HasOne(allocation => allocation.Receipt).WithMany(receipt => receipt.Allocations)
                .HasForeignKey(allocation => allocation.ReceiptId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(allocation => allocation.Receivable).WithMany()
                .HasForeignKey(allocation => allocation.ReceivableId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(allocation => allocation.AllocatedBy).WithMany()
                .HasForeignKey(allocation => allocation.AllocatedById).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<ProjectBudget>(entity =>
        {
            entity.HasIndex(budget => new { budget.ProjectId, budget.VersionNumber }).IsUnique();
            entity.HasIndex(budget => new { budget.ProjectId, budget.Status });
            entity.Property(budget => budget.Amount).HasPrecision(19, 4);
            entity.Property(budget => budget.Version).IsConcurrencyToken();
            entity.Property(budget => budget.FinancialVersion).IsConcurrencyToken();
            entity.HasOne(budget => budget.Project).WithMany()
                .HasForeignKey(budget => budget.ProjectId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(budget => budget.CreatedBy).WithMany()
                .HasForeignKey(budget => budget.CreatedById).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<ProjectBudgetCommitment>(entity =>
        {
            entity.HasIndex(commitment => new { commitment.ProjectBudgetId, commitment.SourceType, commitment.SourceId, commitment.SourceLineId }).IsUnique();
            entity.Property(commitment => commitment.Amount).HasPrecision(19, 4);
            entity.Property(commitment => commitment.Version).IsConcurrencyToken();
            entity.HasOne(commitment => commitment.ProjectBudget).WithMany(budget => budget.Commitments)
                .HasForeignKey(commitment => commitment.ProjectBudgetId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<ProjectCost>(entity =>
        {
            entity.HasIndex(cost => new { cost.SourceType, cost.SourceId, cost.SourceLineId }).IsUnique();
            entity.HasIndex(cost => new { cost.ProjectId, cost.Status, cost.CostDate });
            entity.Property(cost => cost.Amount).HasPrecision(19, 4);
            entity.Property(cost => cost.BaseAmount).HasPrecision(19, 4);
            entity.Property(cost => cost.ExchangeRate).HasPrecision(19, 8);
            entity.Property(cost => cost.Version).IsConcurrencyToken();
            entity.HasOne(cost => cost.Project).WithMany()
                .HasForeignKey(cost => cost.ProjectId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(cost => cost.CostObject).WithMany()
                .HasForeignKey(cost => cost.CostObjectId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(cost => cost.ReversalOf).WithMany()
                .HasForeignKey(cost => cost.ReversalOfId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<Payment>(entity =>
        {
            entity.HasIndex(payment => payment.PaymentNo).IsUnique();
            entity.HasIndex(payment => payment.ExpenseClaimId).IsUnique();
            entity.HasIndex(payment => payment.LedgerTransactionId).IsUnique();
            entity.HasIndex(payment => new { payment.BusinessStatus, payment.CreationTime });
            entity.Property(payment => payment.Amount).HasPrecision(19, 4);
            entity.Property(payment => payment.Purpose).HasDefaultValue(PaymentPurpose.DirectProject);
            entity.HasOne(payment => payment.EvidenceSubmittedBy).WithMany()
                .HasForeignKey(payment => payment.EvidenceSubmittedById).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<User>().WithMany()
                .HasForeignKey(payment => payment.ExecutionExceptionResolvedById).OnDelete(DeleteBehavior.SetNull);
            entity.Property(payment => payment.Version).IsConcurrencyToken();
            entity.Property(payment => payment.SettlementVersion).IsConcurrencyToken();
            entity.HasOne(payment => payment.CompanyEntity).WithMany()
                .HasForeignKey(payment => payment.CompanyEntityId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(payment => payment.ExpenseClaim).WithOne()
                .HasForeignKey<Payment>(payment => payment.ExpenseClaimId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(payment => payment.Supplier).WithMany()
                .HasForeignKey(payment => payment.SupplierId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(payment => payment.PayeeUser).WithMany()
                .HasForeignKey(payment => payment.PayeeUserId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(payment => payment.LedgerTransaction).WithOne()
                .HasForeignKey<Payment>(payment => payment.LedgerTransactionId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(payment => payment.RequestedBy).WithMany()
                .HasForeignKey(payment => payment.RequestedById).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(payment => payment.ExecutedBy).WithMany()
                .HasForeignKey(payment => payment.ExecutedById).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<PaymentAllocation>(entity =>
        {
            entity.HasIndex(allocation => new { allocation.PaymentId, allocation.CostObjectId }).IsUnique();
            entity.HasIndex(allocation => new { allocation.CostObjectId, allocation.PaymentId });
            entity.Property(allocation => allocation.Amount).HasPrecision(19, 4);
            entity.Property(allocation => allocation.Version).IsConcurrencyToken();
            entity.HasOne(allocation => allocation.Payment).WithMany(payment => payment.Allocations)
                .HasForeignKey(allocation => allocation.PaymentId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(allocation => allocation.CostObject).WithMany()
                .HasForeignKey(allocation => allocation.CostObjectId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<PaymentApprovalTask>(entity =>
        {
            entity.HasIndex(task => new { task.PaymentId, task.Attempt, task.StepType, task.ProjectId }).IsUnique();
            entity.HasIndex(task => new { task.AssigneeUserId, task.Status, task.CreationTime });
            entity.HasIndex(task => new { task.RequiredPermission, task.Status, task.CreationTime });
            entity.Property(task => task.Version).IsConcurrencyToken();
            entity.HasOne(task => task.Payment).WithMany(payment => payment.ApprovalTasks)
                .HasForeignKey(task => task.PaymentId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(task => task.Project).WithMany()
                .HasForeignKey(task => task.ProjectId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(task => task.AssigneeUser).WithMany()
                .HasForeignKey(task => task.AssigneeUserId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(task => task.ActedBy).WithMany()
                .HasForeignKey(task => task.ActedById).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<InvoiceDocument>(entity =>
        {
            entity.HasIndex(document => document.PrimaryAttachmentId).IsUnique();
            // Returned, withdrawn, and explicitly unlinked invoices retain immutable OCR audit data
            // but may be reused by a later claim. Reuse policy enforces active-claim exclusivity.
            entity.HasIndex(document => document.ConfirmedFileSha256);
            entity.HasIndex(document => document.IdentityFingerprint);
            entity.HasIndex(document => document.FileSha256);
            entity.HasIndex(document => document.ExpenseItemId);
            entity.HasIndex(document => new { document.ExpenseClaimId, document.ProcessingStatus });
            entity.HasIndex(document => new { document.InvoiceApplicationId, document.ProcessingStatus });
            entity.HasIndex(document => new { document.SalesInvoiceIssuanceBatchId, document.ProcessingStatus });
            entity.Property(document => document.DocumentFormat).HasDefaultValue(InvoiceDocumentFormat.Other);
            entity.Property(document => document.NetAmount).HasPrecision(19, 4);
            entity.Property(document => document.TaxAmount).HasPrecision(19, 4);
            entity.Property(document => document.TaxRate).HasPrecision(9, 6);
            entity.Property(document => document.GrossAmount).HasPrecision(19, 4);
            entity.Property(document => document.Version).IsConcurrencyToken();
            entity.Property(document => document.AllocationVersion).IsConcurrencyToken();
            entity.HasOne(document => document.ExpenseClaim).WithMany()
                .HasForeignKey(document => document.ExpenseClaimId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(document => document.InvoiceApplication).WithMany()
                .HasForeignKey(document => document.InvoiceApplicationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(document => document.SalesInvoiceIssuanceBatch).WithMany(batch => batch.Documents)
                .HasForeignKey(document => document.SalesInvoiceIssuanceBatchId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(document => document.OperationallyRemovedBy).WithMany()
                .HasForeignKey(document => document.OperationallyRemovedById).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(document => document.ExpenseItem).WithMany(item => item.InvoiceDocuments)
                .HasForeignKey(document => document.ExpenseItemId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(document => document.PrimaryAttachment).WithOne()
                .HasForeignKey<InvoiceDocument>(document => document.PrimaryAttachmentId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(document => document.ConfirmedBy).WithMany()
                .HasForeignKey(document => document.ConfirmedById).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<DocumentProcessingJob>(entity =>
        {
            entity.HasIndex(job => job.InvoiceDocumentId).IsUnique();
            entity.HasIndex(job => new { job.Status, job.NextAttemptAt, job.LeaseExpiresAt });
            entity.Property(job => job.Version).IsConcurrencyToken();
            entity.HasOne(job => job.InvoiceDocument).WithOne(document => document.ProcessingJob)
                .HasForeignKey<DocumentProcessingJob>(job => job.InvoiceDocumentId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<DocumentExtraction>(entity =>
        {
            entity.HasIndex(extraction => new { extraction.InvoiceDocumentId, extraction.Revision }).IsUnique();
            entity.Property(extraction => extraction.AverageConfidence).HasPrecision(9, 6);
            entity.HasOne(extraction => extraction.InvoiceDocument).WithMany(document => document.Extractions)
                .HasForeignKey(extraction => extraction.InvoiceDocumentId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<InvoiceExtractionCandidate>(entity =>
        {
            entity.HasIndex(candidate => new { candidate.DocumentExtractionId, candidate.Field });
            entity.Property(candidate => candidate.DecimalValue).HasPrecision(19, 4);
            entity.Property(candidate => candidate.Confidence).HasPrecision(9, 6);
            entity.HasOne(candidate => candidate.DocumentExtraction).WithMany(extraction => extraction.Candidates)
                .HasForeignKey(candidate => candidate.DocumentExtractionId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<InvoiceConfirmationRecord>(entity =>
        {
            entity.HasIndex(record => new { record.InvoiceDocumentId, record.ConfirmedAt });
            entity.Property(record => record.CandidateGrossAmount).HasPrecision(19, 4);
            entity.Property(record => record.ConfirmedGrossAmount).HasPrecision(19, 4);
            entity.HasOne(record => record.InvoiceDocument).WithMany(document => document.ConfirmationRecords)
                .HasForeignKey(record => record.InvoiceDocumentId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<InvoiceDuplicateCandidate>(entity =>
        {
            entity.HasIndex(candidate => new { candidate.FirstDocumentId, candidate.SecondDocumentId }).IsUnique();
            entity.HasIndex(candidate => new { candidate.Disposition, candidate.DetectedAt });
            entity.Property(candidate => candidate.Score).HasPrecision(5, 4);
            entity.Property(candidate => candidate.Version).IsConcurrencyToken();
            entity.HasOne(candidate => candidate.FirstDocument).WithMany(document => document.DuplicateCandidatesAsFirst)
                .HasForeignKey(candidate => candidate.FirstDocumentId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(candidate => candidate.SecondDocument).WithMany(document => document.DuplicateCandidatesAsSecond)
                .HasForeignKey(candidate => candidate.SecondDocumentId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(candidate => candidate.ReviewedBy).WithMany()
                .HasForeignKey(candidate => candidate.ReviewedById).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<InvoiceDuplicateDetectionLock>().HasData(new InvoiceDuplicateDetectionLock());

        builder.Entity<InvoiceAllocation>(entity =>
        {
            entity.HasIndex(allocation => new { allocation.InvoiceDocumentId, allocation.ExpenseItemId }).IsUnique();
            entity.HasIndex(allocation => new { allocation.ExpenseItemId, allocation.Status });
            entity.Property(allocation => allocation.Amount).HasPrecision(19, 4);
            entity.Property(allocation => allocation.Version).IsConcurrencyToken();
            entity.HasOne(allocation => allocation.InvoiceDocument).WithMany(document => document.Allocations)
                .HasForeignKey(allocation => allocation.InvoiceDocumentId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(allocation => allocation.ExpenseItem).WithMany()
                .HasForeignKey(allocation => allocation.ExpenseItemId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(allocation => allocation.AllocatedBy).WithMany()
                .HasForeignKey(allocation => allocation.AllocatedById).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<Supplier>(entity =>
        {
            entity.HasIndex(supplier => supplier.Code).IsUnique();
            entity.HasIndex(supplier => supplier.TaxIdentifier);
            entity.Property(supplier => supplier.Version).IsConcurrencyToken();
        });

        builder.Entity<PurchaseContract>(entity =>
        {
            entity.HasIndex(contract => new { contract.BuyerCompanyEntityId, contract.ContractNo }).IsUnique();
            entity.Property(contract => contract.ExternalContractNo).HasMaxLength(100);
            entity.HasIndex(contract => new { contract.ProjectId, contract.Status });
            entity.Property(contract => contract.ContractAmount).HasPrecision(19, 4);
            entity.Property(contract => contract.Version).IsConcurrencyToken();
            entity.Property(contract => contract.FinancialVersion).IsConcurrencyToken();
            entity.HasOne(contract => contract.Project).WithMany()
                .HasForeignKey(contract => contract.ProjectId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(contract => contract.BuyerCompanyEntity).WithMany()
                .HasForeignKey(contract => contract.BuyerCompanyEntityId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(contract => contract.Supplier).WithMany()
                .HasForeignKey(contract => contract.SupplierId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(contract => contract.ArchiveContract).WithMany()
                .HasForeignKey(contract => contract.ArchiveContractId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(contract => contract.CreatedBy).WithMany()
                .HasForeignKey(contract => contract.CreatedById).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<Asset>(entity =>
        {
            entity.HasIndex(asset => asset.AssetTag).IsUnique();
            entity.HasIndex(asset => asset.AssetCandidateId).IsUnique();
            entity.HasOne(asset => asset.AssetCandidate).WithOne()
                .HasForeignKey<Asset>(asset => asset.AssetCandidateId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<AssetCandidate>(entity =>
        {
            entity.HasIndex(candidate => new { candidate.DeliveryAcceptanceId, candidate.PurchaseOrderLineId, candidate.Status }).IsUnique();
            entity.HasIndex(candidate => new { candidate.Status, candidate.CreatedAt });
            entity.Property(candidate => candidate.AcceptedAmount).HasPrecision(19, 4);
            entity.Property(candidate => candidate.AcceptedQuantity).HasPrecision(19, 6);
        });

        builder.Entity<SupplierInvoiceExtraction>(entity =>
        {
            entity.HasIndex(item => new { item.PurchaseOrderId, item.AttachmentId }).IsUnique();
            entity.Property(item => item.GrossAmount).HasPrecision(19, 4);
            entity.HasOne(item => item.PurchaseOrder).WithMany().HasForeignKey(item => item.PurchaseOrderId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(item => item.Attachment).WithMany().HasForeignKey(item => item.AttachmentId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<SupplierInvoicePreparation>(entity =>
        {
            entity.HasIndex(item => item.AttachmentId).IsUnique();
            entity.HasIndex(item => new { item.SupplierId, item.InvoiceNumber }).IsUnique();
            entity.HasIndex(item => item.PurchaseOrderId);
            entity.Property(item => item.GrossAmount).HasPrecision(19, 4);
            entity.HasOne(item => item.PurchaseOrder).WithMany().HasForeignKey(item => item.PurchaseOrderId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(item => item.Supplier).WithMany().HasForeignKey(item => item.SupplierId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(item => item.Attachment).WithMany().HasForeignKey(item => item.AttachmentId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(item => item.PreparedBy).WithMany().HasForeignKey(item => item.PreparedById).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<SupplierInvoice>(entity =>
        {
            entity.HasIndex(invoice => invoice.AttachmentId).IsUnique();
            entity.HasIndex(invoice => new { invoice.SupplierId, invoice.InvoiceNumber }).IsUnique();
            entity.HasIndex(invoice => invoice.PurchaseOrderId);
            entity.Property(invoice => invoice.GrossAmount).HasPrecision(19, 4);
            entity.HasOne(invoice => invoice.PurchaseOrder).WithMany()
                .HasForeignKey(invoice => invoice.PurchaseOrderId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(invoice => invoice.Supplier).WithMany()
                .HasForeignKey(invoice => invoice.SupplierId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(invoice => invoice.Attachment).WithMany()
                .HasForeignKey(invoice => invoice.AttachmentId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(invoice => invoice.RegisteredBy).WithMany()
                .HasForeignKey(invoice => invoice.RegisteredById).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<FinanceAccount>().HasIndex(account => new { account.CompanyEntityId, account.Currency })
            .IsUnique().HasFilter("IsSupplierAdvanceAccount = 1");
        builder.Entity<PurchaseContractPaymentMilestone>(entity =>
        {
            entity.HasIndex(item => new { item.PurchaseContractId, item.PurchaseOrderId });
            entity.Property(item => item.Amount).HasPrecision(19, 4);
            entity.Property(item => item.Version).IsConcurrencyToken();
            entity.HasOne(item => item.PurchaseContract).WithMany().HasForeignKey(item => item.PurchaseContractId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(item => item.PurchaseOrder).WithMany().HasForeignKey(item => item.PurchaseOrderId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<SupplierPrepayment>(entity =>
        {
            entity.HasIndex(item => item.MilestoneId).IsUnique();
            entity.HasIndex(item => item.LedgerTransactionId).IsUnique();
            entity.Property(item => item.Amount).HasPrecision(19, 4);
            entity.Property(item => item.OffsetAmount).HasPrecision(19, 4);
            entity.Property(item => item.Version).IsConcurrencyToken();
            entity.HasOne(item => item.Milestone).WithMany().HasForeignKey(item => item.MilestoneId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(item => item.AdvanceAccount).WithMany().HasForeignKey(item => item.AdvanceAccountId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(item => item.LedgerTransaction).WithOne().HasForeignKey<SupplierPrepayment>(item => item.LedgerTransactionId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<SupplierPrepaymentApprovalTask>(entity =>
        {
            entity.HasIndex(item => new { item.PrepaymentId, item.Step }).IsUnique();
            entity.Property(item => item.Version).IsConcurrencyToken();
            entity.HasOne(item => item.Prepayment).WithMany().HasForeignKey(item => item.PrepaymentId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<SupplierAdvanceOffset>(entity =>
        {
            entity.HasIndex(item => new { item.PrepaymentId, item.PayableId, item.Status });
            entity.HasIndex(item => item.LedgerTransactionId).IsUnique();
            entity.Property(item => item.Amount).HasPrecision(19, 4);
            entity.Property(item => item.Version).IsConcurrencyToken();
            entity.HasOne(item => item.Prepayment).WithMany().HasForeignKey(item => item.PrepaymentId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(item => item.Payable).WithMany().HasForeignKey(item => item.PayableId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(item => item.LedgerTransaction).WithOne().HasForeignKey<SupplierAdvanceOffset>(item => item.LedgerTransactionId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<PurchaseOrder>(entity =>
        {
            entity.HasIndex(order => new { order.BuyerCompanyEntityId, order.OrderNo }).IsUnique();
            entity.HasIndex(order => new { order.BusinessStatus, order.CreationTime });
            entity.Property(order => order.TotalAmount).HasPrecision(19, 4);
            entity.Property(order => order.Version).IsConcurrencyToken();
            entity.Property(order => order.ReceivingVersion).IsConcurrencyToken();
            entity.HasOne(order => order.PurchaseContract).WithMany(contract => contract.PurchaseOrders)
                .HasForeignKey(order => order.PurchaseContractId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(order => order.BuyerCompanyEntity).WithMany()
                .HasForeignKey(order => order.BuyerCompanyEntityId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(order => order.Supplier).WithMany()
                .HasForeignKey(order => order.SupplierId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(order => order.RequestedBy).WithMany()
                .HasForeignKey(order => order.RequestedById).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<PurchaseOrderLine>(entity =>
        {
            entity.HasIndex(line => new { line.PurchaseOrderId, line.Sequence }).IsUnique();
            entity.Property(line => line.Quantity).HasPrecision(19, 6);
            entity.Property(line => line.UnitPrice).HasPrecision(19, 4);
            entity.Property(line => line.GrossAmount).HasPrecision(19, 4);
            entity.Property(line => line.AcceptedAmount).HasPrecision(19, 4);
            entity.Property(line => line.Version).IsConcurrencyToken();
            entity.HasOne(line => line.PurchaseOrder).WithMany(order => order.Lines)
                .HasForeignKey(line => line.PurchaseOrderId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<PurchaseOrderAllocation>(entity =>
        {
            entity.HasIndex(allocation => new { allocation.PurchaseOrderLineId, allocation.CostObjectId }).IsUnique();
            entity.Property(allocation => allocation.Amount).HasPrecision(19, 4);
            entity.Property(allocation => allocation.Version).IsConcurrencyToken();
            entity.HasOne(allocation => allocation.PurchaseOrderLine).WithMany(line => line.Allocations)
                .HasForeignKey(allocation => allocation.PurchaseOrderLineId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(allocation => allocation.CostObject).WithMany()
                .HasForeignKey(allocation => allocation.CostObjectId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<PurchaseOrderApprovalTask>(entity =>
        {
            entity.HasIndex(task => new { task.PurchaseOrderId, task.Attempt, task.StepType, task.ProjectId }).IsUnique();
            entity.HasIndex(task => new { task.AssigneeUserId, task.Status, task.CreationTime });
            entity.HasIndex(task => new { task.RequiredPermission, task.Status, task.CreationTime });
            entity.Property(task => task.Version).IsConcurrencyToken();
            entity.HasOne(task => task.PurchaseOrder).WithMany(order => order.ApprovalTasks)
                .HasForeignKey(task => task.PurchaseOrderId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(task => task.Project).WithMany()
                .HasForeignKey(task => task.ProjectId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(task => task.AssigneeUser).WithMany()
                .HasForeignKey(task => task.AssigneeUserId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(task => task.ActedBy).WithMany()
                .HasForeignKey(task => task.ActedById).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<DeliveryAcceptance>(entity =>
        {
            entity.HasIndex(acceptance => acceptance.AcceptanceNo).IsUnique();
            entity.HasIndex(acceptance => new { acceptance.PurchaseOrderId, acceptance.Status, acceptance.AcceptedAt });
            entity.Property(acceptance => acceptance.Amount).HasPrecision(19, 4);
            entity.Property(acceptance => acceptance.Version).IsConcurrencyToken();
            entity.Property(acceptance => acceptance.ReceivingVersion).IsConcurrencyToken();
            entity.HasOne(acceptance => acceptance.PurchaseOrder).WithMany(order => order.Acceptances)
                .HasForeignKey(acceptance => acceptance.PurchaseOrderId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(acceptance => acceptance.AcceptedBy).WithMany()
                .HasForeignKey(acceptance => acceptance.AcceptedById).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(acceptance => acceptance.SubmittedBy).WithMany()
                .HasForeignKey(acceptance => acceptance.SubmittedById).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<PurchaseOrderDeliveryClaim>(entity =>
        {
            entity.Property(claim => claim.Version).IsConcurrencyToken();
            entity.HasIndex(claim => claim.HeldDeliveryAcceptanceId);
            entity.HasOne(claim => claim.PurchaseOrderLine).WithMany()
                .HasForeignKey(claim => claim.PurchaseOrderLineId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(claim => claim.HeldDeliveryAcceptance).WithMany()
                .HasForeignKey(claim => claim.HeldDeliveryAcceptanceId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<DeliveryAcceptanceApprovalTask>(entity =>
        {
            entity.HasIndex(task => new { task.DeliveryAcceptanceId, task.Attempt, task.StepType, task.ProjectId }).IsUnique();
            entity.HasIndex(task => new { task.AssigneeUserId, task.Status, task.CreationTime });
            entity.HasIndex(task => new { task.RequiredPermission, task.Status, task.CreationTime });
            entity.Property(task => task.Version).IsConcurrencyToken();
            entity.HasOne(task => task.DeliveryAcceptance).WithMany(acceptance => acceptance.ApprovalTasks)
                .HasForeignKey(task => task.DeliveryAcceptanceId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(task => task.Project).WithMany().HasForeignKey(task => task.ProjectId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(task => task.AssigneeUser).WithMany().HasForeignKey(task => task.AssigneeUserId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(task => task.ActedBy).WithMany().HasForeignKey(task => task.ActedById).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<DeliveryAcceptanceLine>(entity =>
        {
            entity.HasIndex(line => new { line.DeliveryAcceptanceId, line.PurchaseOrderLineId }).IsUnique();
            entity.Property(line => line.AcceptedAmount).HasPrecision(19, 4);
            entity.Property(line => line.ReceivedQuantity).HasPrecision(19, 6);
            entity.HasOne(line => line.DeliveryAcceptance).WithMany(acceptance => acceptance.Lines)
                .HasForeignKey(line => line.DeliveryAcceptanceId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(line => line.PurchaseOrderLine).WithMany()
                .HasForeignKey(line => line.PurchaseOrderLineId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<Payable>(entity =>
        {
            entity.HasIndex(payable => payable.DeliveryAcceptanceId).IsUnique();
            entity.HasIndex(payable => new { payable.SupplierId, payable.Status, payable.DueDate });
            entity.Property(payable => payable.OriginalAmount).HasPrecision(19, 4);
            entity.Property(payable => payable.SettledAmount).HasPrecision(19, 4);
            entity.Property(payable => payable.Version).IsConcurrencyToken();
            entity.HasOne(payable => payable.DeliveryAcceptance).WithOne(acceptance => acceptance.Payable)
                .HasForeignKey<Payable>(payable => payable.DeliveryAcceptanceId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(payable => payable.BuyerCompanyEntity).WithMany()
                .HasForeignKey(payable => payable.BuyerCompanyEntityId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(payable => payable.Supplier).WithMany()
                .HasForeignKey(payable => payable.SupplierId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<PaymentSettlement>(entity =>
        {
            entity.HasIndex(settlement => new { settlement.PaymentId, settlement.PayableId }).IsUnique();
            entity.HasIndex(settlement => new { settlement.PayableId, settlement.Status });
            entity.Property(settlement => settlement.Amount).HasPrecision(19, 4);
            entity.Property(settlement => settlement.Version).IsConcurrencyToken();
            entity.HasOne(settlement => settlement.Payment).WithMany(payment => payment.Settlements)
                .HasForeignKey(settlement => settlement.PaymentId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(settlement => settlement.Payable).WithMany(payable => payable.Settlements)
                .HasForeignKey(settlement => settlement.PayableId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<Requirement>(entity =>
        {
            entity.HasIndex(requirement => requirement.ProjectId);
            entity.Property(requirement => requirement.Status).IsConcurrencyToken();
            entity.Property(requirement => requirement.ProjectId).IsConcurrencyToken();
            entity.HasOne(requirement => requirement.Project)
                .WithMany(project => project.Requirements)
                .HasForeignKey(requirement => requirement.ProjectId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(requirement => requirement.ConvertedBy)
                .WithMany()
                .HasForeignKey(requirement => requirement.ConvertedById)
                .OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<Audio>()
            .HasOne(a => a.Owner)
            .WithMany()
            .HasForeignKey(a => a.OwnerId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.Entity<Audio>()
            .HasIndex(a => a.FilePath);

        builder.Entity<Audio>()
            .HasIndex(a => a.PendingFilePath)
            .IsUnique();

        builder.Entity<Audio>()
            .HasIndex(a => new { a.MediaStatus, a.MediaProcessingStartedTime });

        builder.Entity<Audio>()
            .HasIndex(a => new { a.MediaStatus, a.CreateTime });

        builder.Entity<AudioFileDeletion>(entity =>
        {
            entity.HasIndex(deletion => new { deletion.IsDeadLetter, deletion.NextAttemptTime });
        });

        builder.Entity<AudioAsrResult>()
            .HasOne(r => r.Audio)
            .WithOne(a => a.AsrResult)
            .HasForeignKey<AudioAsrResult>(r => r.AudioId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Entity<AudioAsrResult>()
            .Property(result => result.TranscriptRevision)
            .IsConcurrencyToken();

        builder.Entity<AudioAsrResult>()
            .Property(result => result.CreateTime)
            .IsConcurrencyToken();

        builder.Entity<AudioAsrSegment>(entity =>
        {
            entity.HasKey(segment => new { segment.AudioId, segment.SegmentIndex });
            entity.HasOne(segment => segment.Audio)
                .WithMany(audio => audio.AsrSegments)
                .HasForeignKey(segment => segment.AudioId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<Audio>()
            .Property(audio => audio.AsrProcessingToken)
            .IsConcurrencyToken();

        builder.Entity<Audio>()
            .Property(audio => audio.MediaProcessingToken)
            .IsConcurrencyToken();

        builder.Entity<AudioShare>(entity =>
        {
            entity.HasOne(s => s.SharedWithUser)
                .WithMany()
                .HasForeignKey(s => s.SharedWithUserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(s => s.SharedWithRole)
                .WithMany()
                .HasForeignKey(s => s.SharedWithRoleId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(s => new { s.AudioId, s.SharedWithUserId }).IsUnique();
            entity.HasIndex(s => new { s.AudioId, s.SharedWithRoleId }).IsUnique();
            entity.ToTable(t => t.HasCheckConstraint(
                "CK_AudioShares_ExactlyOneRecipient",
                "(SharedWithUserId IS NOT NULL AND SharedWithRoleId IS NULL) OR (SharedWithUserId IS NULL AND SharedWithRoleId IS NOT NULL)"));
        });

        builder.Entity<ContractFolder>()
            .HasIndex(f => new { f.ParentFolderId, f.Name })
            .IsUnique();

        builder.Entity<BlueprintFolder>()
            .HasIndex(f => new { f.ParentFolderId, f.Name })
            .IsUnique();

        builder.Entity<DomainAlias>(entity =>
        {
            entity.HasIndex(alias => alias.Domain).IsUnique();
            entity.Property(alias => alias.Type)
                .HasDefaultValue(DomainAliasType.HttpRedirect);
            entity.HasOne(alias => alias.TargetService)
                .WithMany(service => service.DomainAliases)
                .HasForeignKey(alias => alias.TargetServiceId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<Service>()
            .Property(service => service.IsAvailabilityAuditEnabled)
            .HasDefaultValue(true);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        IncrementConcurrencyVersions();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override async Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default)
    {
        await CreateAssetCandidatesForNewAcceptancesAsync(cancellationToken);
        IncrementConcurrencyVersions();
        return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private async Task CreateAssetCandidatesForNewAcceptancesAsync(CancellationToken cancellationToken)
    {
        var finalizedAcceptances = ChangeTracker.Entries<DeliveryAcceptance>()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified)
            .Where(entry => entry.Entity.Status == DeliveryAcceptanceStatus.Approved &&
                (entry.State == EntityState.Added || entry.Property(item => item.Status).OriginalValue != DeliveryAcceptanceStatus.Approved))
            .Select(entry => entry.Entity)
            .ToList();
        foreach (var orderId in finalizedAcceptances.Select(acceptance => acceptance.PurchaseOrderId).Distinct())
        {
            var order = await PurchaseOrders
                .Include(item => item.BuyerCompanyEntity)
                .Include(item => item.Supplier)
                .Include(item => item.Lines)
                .SingleAsync(item => item.Id == orderId, cancellationToken);
            if (order.BusinessStatus != PurchaseOrderBusinessStatus.Accepted) continue;

            var finalizedBatches = finalizedAcceptances
                .Where(acceptance => acceptance.PurchaseOrderId == order.Id)
                .ToList();
            var financeAcceptanceId = ChangeTracker.Entries<Payable>()
                .Where(entry => entry.Entity.DeliveryAcceptanceId != Guid.Empty &&
                    finalizedBatches.Any(acceptance => acceptance.Id == entry.Entity.DeliveryAcceptanceId))
                .Select(entry => entry.Entity.DeliveryAcceptanceId)
                .FirstOrDefault();
            var financeAcceptance = finalizedBatches.SingleOrDefault(acceptance => acceptance.Id == financeAcceptanceId)
                ?? finalizedBatches.OrderByDescending(acceptance => acceptance.ApprovedAt).First();
            var finalizedLines = finalizedBatches
                .SelectMany(acceptance => acceptance.Lines)
                .Select(line => new { line.PurchaseOrderLineId, line.ReceivedQuantity, line.AcceptedAmount })
                .ToList();
            if (finalizedLines.Count == 0)
                finalizedLines = await DeliveryAcceptanceLines.AsNoTracking()
                    .Where(line => line.DeliveryAcceptance!.PurchaseOrderId == order.Id &&
                        line.DeliveryAcceptance.Status == DeliveryAcceptanceStatus.Approved)
                    .Select(line => new { line.PurchaseOrderLineId, line.ReceivedQuantity, line.AcceptedAmount })
                    .ToListAsync(cancellationToken);

            foreach (var receiptLine in finalizedLines.GroupBy(line => line.PurchaseOrderLineId))
            {
                var line = order.Lines.Single(item => item.Id == receiptLine.Key);
                if (await AssetCandidates.AnyAsync(candidate => candidate.PurchaseOrderLineId == line.Id, cancellationToken))
                    continue;
                var candidate = new AssetCandidate
                {
                    DeliveryAcceptanceId = financeAcceptance.Id,
                    AcceptanceNo = financeAcceptance.AcceptanceNo,
                    PurchaseOrderId = order.Id,
                    PurchaseOrderNo = order.OrderNo,
                    PurchaseOrderLineId = line.Id,
                    PurchaseOrderLineSequence = line.Sequence,
                    Description = line.Description,
                    Specification = line.Specification,
                    BuyerCompanyName = order.BuyerCompanyEntity!.CompanyName,
                    SupplierName = order.Supplier!.LegalName,
                    Currency = order.Currency,
                    AcceptedAmount = receiptLine.Sum(item => item.AcceptedAmount),
                    AcceptedQuantity = receiptLine.Sum(item => item.ReceivedQuantity),
                    AcceptedAt = financeAcceptance.AcceptedAt
                };
                AssetCandidates.Add(candidate);
                AuditEntries.Add(new AuditEntry
                {
                    TargetType = "AssetCandidate",
                    TargetId = candidate.Id.ToString(),
                    Action = "CreatedFromDeliveryAcceptance",
                    ActorId = financeAcceptance.AcceptedById,
                    ActorDisplayName = financeAcceptance.AcceptedByDisplayName,
                    AfterJson = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        candidate.AcceptanceNo, candidate.PurchaseOrderNo, candidate.PurchaseOrderLineSequence,
                        candidate.AcceptedAmount, candidate.AcceptedQuantity, candidate.Currency
                    })
                });
                OutboxMessages.Add(new OutboxMessage
                {
                    Type = "AssetCandidateCreated",
                    PayloadJson = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        candidate.Id, candidate.DeliveryAcceptanceId, candidate.PurchaseOrderId,
                        candidate.PurchaseOrderLineId, candidate.AcceptedAmount, candidate.Currency
                    }),
                    CorrelationId = candidate.Id.ToString()
                });
            }
        }
    }

    private void IncrementConcurrencyVersions()
    {
        if (ChangeTracker.Entries<AuditEntry>().Any(entry => entry.State is EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("Audit entries are append-only and cannot be modified or deleted.");
        }
        if (ChangeTracker.Entries<AssetCandidate>().Any(entry => entry.State == EntityState.Deleted) ||
            ChangeTracker.Entries<DocumentExtraction>().Any(entry => entry.State is EntityState.Modified or EntityState.Deleted) ||
            ChangeTracker.Entries<InvoiceConfirmationRecord>().Any(entry => entry.State is EntityState.Modified or EntityState.Deleted) ||
            ChangeTracker.Entries<ExpenseStandardEvaluation>().Any(entry => entry.State is EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("Asset candidates cannot be deleted; extraction, confirmation, and expense evaluation records are append-only.");
        }

        foreach (var entry in ChangeTracker.Entries<IConcurrencyVersioned>()
                     .Where(entry => entry.State == EntityState.Modified))
        {
            entry.Entity.Version = entry.Property(versioned => versioned.Version).OriginalValue + 1;
        }
    }

    public virtual Task MigrateAsync(CancellationToken cancellationToken) =>
        Database.MigrateAsync(cancellationToken);

    public virtual Task<bool> CanConnectAsync() =>
        Database.CanConnectAsync();
}
