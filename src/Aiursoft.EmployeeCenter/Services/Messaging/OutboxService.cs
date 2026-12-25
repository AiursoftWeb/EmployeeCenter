using System.Text.Json;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.Scanner.Abstractions;

namespace Aiursoft.EmployeeCenter.Services.Messaging;

public class OutboxService(EmployeeCenterDbContext dbContext) : IScopedDependency
{
    public OutboxMessage Enqueue(string type, object payload, string? correlationId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentNullException.ThrowIfNull(payload);

        var message = new OutboxMessage
        {
            Type = type,
            PayloadJson = JsonSerializer.Serialize(payload),
            CorrelationId = correlationId
        };
        dbContext.OutboxMessages.Add(message);
        return message;
    }
}
