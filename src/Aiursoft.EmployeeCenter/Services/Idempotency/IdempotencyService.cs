using System.Security.Cryptography;
using System.Text;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Idempotency;

public class IdempotencyService(EmployeeCenterDbContext dbContext) : IScopedDependency
{
    public async Task<IdempotencyAcquisition> BeginAsync(
        string scope,
        string key,
        string actorId,
        string requestPayload,
        TimeSpan lifetime,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (lifetime <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime));
        }

        var requestHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(requestPayload))).ToLowerInvariant();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var existing = await dbContext.IdempotencyRecords
                .SingleOrDefaultAsync(record => record.Scope == scope && record.Key == key, cancellationToken);
            if (existing != null)
            {
                if (existing.ExpiresAt <= DateTime.UtcNow)
                {
                    var deleted = await dbContext.IdempotencyRecords
                        .Where(record => record.Id == existing.Id && record.Version == existing.Version)
                        .ExecuteDeleteAsync(cancellationToken);
                    dbContext.ChangeTracker.Clear();
                    if (deleted == 1)
                    {
                        continue;
                    }
                    continue;
                }
                ValidateSameRequest(existing, actorId, requestHash);
                return new IdempotencyAcquisition(existing, Acquired: false, LeaseToken: null);
            }

            var record = new IdempotencyRecord
            {
                Scope = scope,
                Key = key,
                ActorId = actorId,
                RequestHash = requestHash,
                ExpiresAt = DateTime.UtcNow.Add(lifetime)
            };
            dbContext.IdempotencyRecords.Add(record);
            try
            {
                await dbContext.SaveChangesAsync(cancellationToken);
                return new IdempotencyAcquisition(record, Acquired: true, LeaseToken: record.LeaseToken);
            }
            catch (DbUpdateException) when (attempt < 2)
            {
                dbContext.ChangeTracker.Clear();
            }
        }

        throw new InvalidOperationException("Unable to acquire the idempotency key.");
    }

    public async Task CompleteAsync(
        IdempotencyAcquisition acquisition,
        string responseJson,
        CancellationToken cancellationToken = default)
    {
        if (!acquisition.Acquired || !acquisition.LeaseToken.HasValue)
        {
            throw new InvalidOperationException("Only the request that acquired the idempotency key can complete it.");
        }
        var updated = await dbContext.IdempotencyRecords
            .Where(record =>
                record.Id == acquisition.Record.Id &&
                record.LeaseToken == acquisition.LeaseToken.Value &&
                record.Status == IdempotencyStatus.Processing)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(record => record.Status, IdempotencyStatus.Completed)
                .SetProperty(record => record.ResponseJson, responseJson)
                .SetProperty(record => record.CompletedAt, DateTime.UtcNow)
                .SetProperty(record => record.Version, record => record.Version + 1), cancellationToken);
        dbContext.ChangeTracker.Clear();
        if (updated != 1)
        {
            throw new DbUpdateConcurrencyException("The idempotency lease is no longer valid.");
        }
    }

    private static void ValidateSameRequest(IdempotencyRecord existing, string actorId, string requestHash)
    {
        if (existing.ActorId != actorId || existing.RequestHash != requestHash)
        {
            throw new InvalidOperationException("The idempotency key was already used for a different request.");
        }
    }
}
