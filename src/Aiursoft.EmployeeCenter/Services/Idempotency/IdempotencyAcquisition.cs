using Aiursoft.EmployeeCenter.Entities;

namespace Aiursoft.EmployeeCenter.Services.Idempotency;

public sealed record IdempotencyAcquisition(
    IdempotencyRecord Record,
    bool Acquired,
    Guid? LeaseToken);
