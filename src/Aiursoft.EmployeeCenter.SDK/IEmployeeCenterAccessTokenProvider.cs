namespace Aiursoft.EmployeeCenter.SDK;

public interface IEmployeeCenterAccessTokenProvider
{
    ValueTask<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default);
}

public sealed class EmptyEmployeeCenterAccessTokenProvider : IEmployeeCenterAccessTokenProvider
{
    public ValueTask<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<string?>(null);
}
