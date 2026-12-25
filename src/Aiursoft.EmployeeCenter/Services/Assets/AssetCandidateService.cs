using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Assets;

public class AssetCandidateService(
    EmployeeCenterDbContext dbContext,
    AuditService auditService,
    OutboxService outboxService) : IScopedDependency
{
    public async Task ResolveAsync(
        Guid candidateId,
        AssetCandidateStatus resolution,
        string reason,
        User actor,
        CancellationToken cancellationToken = default)
    {
        if (resolution is not (AssetCandidateStatus.ConfirmedForRegistration or AssetCandidateStatus.NotAnAsset))
            throw new ArgumentOutOfRangeException(nameof(resolution));
        if (string.IsNullOrWhiteSpace(reason))
            throw new InvalidOperationException("A resolution reason is required.");

        var candidate = await dbContext.AssetCandidates.SingleOrDefaultAsync(item => item.Id == candidateId, cancellationToken);
        var legacyLowercaseId = false;
        if (candidate == null && dbContext.Database.IsSqlite())
        {
            candidate = await dbContext.AssetCandidates
                .FromSqlInterpolated($"SELECT * FROM AssetCandidates WHERE Id = {candidateId.ToString()} COLLATE NOCASE")
                .SingleOrDefaultAsync(cancellationToken);
            legacyLowercaseId = candidate != null;
        }
        if (candidate == null) throw new KeyNotFoundException("Asset candidate not found.");
        if (candidate.Status != AssetCandidateStatus.Pending)
        {
            if (candidate.Status == resolution && candidate.ResolvedById == actor.Id && candidate.ResolutionReason == reason.Trim())
                return;
            throw new InvalidOperationException("Asset candidate has already been resolved.");
        }

        if (legacyLowercaseId)
        {
            var updated = await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE AssetCandidates SET Id = {candidateId.ToString().ToUpperInvariant()} WHERE Id = {candidateId.ToString().ToLowerInvariant()} AND Status = {(int)AssetCandidateStatus.Pending}",
                cancellationToken);
            if (updated != 1) throw new InvalidOperationException("Asset candidate has already been resolved.");
        }

        candidate.Status = resolution;
        candidate.ResolutionReason = reason.Trim();
        candidate.ResolvedById = actor.Id;
        candidate.ResolvedByDisplayName = actor.DisplayName;
        candidate.ResolvedAt = DateTime.UtcNow;
        auditService.Append("AssetCandidate", candidate.Id.ToString(), "Resolved", actor,
            before: new { Status = AssetCandidateStatus.Pending },
            after: new { candidate.Status, candidate.ResolutionReason, candidate.ResolvedAt },
            metadata: new { candidate.AcceptanceNo, candidate.PurchaseOrderNo, candidate.AcceptedAmount, candidate.Currency });
        outboxService.Enqueue("AssetCandidateResolved", new { candidate.Id, candidate.Status, candidate.AcceptanceNo, candidate.PurchaseOrderNo }, candidate.Id.ToString());
        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
