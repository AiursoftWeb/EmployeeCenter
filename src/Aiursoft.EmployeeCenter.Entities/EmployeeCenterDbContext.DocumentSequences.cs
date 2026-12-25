using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Entities;

public abstract partial class EmployeeCenterDbContext
{
    private void PrepareDocumentSequences()
    {
        ChangeTracker.DetectChanges();
        foreach (var entry in ChangeTracker.Entries<DocumentSequence>()
                     .Where(entry => entry.State == EntityState.Modified))
        {
            entry.Entity.Version = checked(entry.Property(sequence => sequence.Version).OriginalValue + 1);
        }
    }
}
