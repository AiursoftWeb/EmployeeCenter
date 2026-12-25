namespace Aiursoft.EmployeeCenter.Entities;

public interface IConcurrencyVersioned
{
    long Version { get; set; }
}
