using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.Data.Sqlite;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class ProjectConcurrencyTests
{
    [TestMethod]
    public async Task RequirementStatusChangeConflictsWithProjectLink()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteContext>()
            .UseSqlite(connection)
            .Options;

        int requirementId;
        int projectId;
        await using (var setup = new SqliteContext(options))
        {
            await setup.Database.EnsureCreatedAsync();
            var user = new User { Id = "conversion-user", UserName = "conversion-user", DisplayName = "Conversion User", AvatarRelativePath = User.DefaultAvatarPath };
            var customer = new Customer { Code = "CONVERSION-CUSTOMER", LegalName = "Conversion Customer", CompanyEntity = new CompanyEntity { CompanyName = "Test Customer Company", EntityCode = $"TEST-CUSTOMER-{Guid.NewGuid():N}", CustomerCode = $"TEST-CUSTOMER-{Guid.NewGuid():N}", CanBeCustomer = true, IsActive = true } };
            var project = new Project { Code = "PRJ-2026-8001", Name = "Conversion Target", Type = ProjectType.Internal, Customer = customer };
            var requirement = new Requirement { Title = "Concurrent conversion", Content = "Content", SubmitterId = user.Id, Status = RequirementStatus.Approved };
            setup.AddRange(user, project, requirement);
            await setup.SaveChangesAsync();
            requirementId = requirement.Id;
            projectId = project.Id;
        }

        await using var statusContext = new SqliteContext(options);
        await using var linkContext = new SqliteContext(options);
        var statusRequirement = await statusContext.Requirements.SingleAsync(item => item.Id == requirementId);
        var linkRequirement = await linkContext.Requirements.SingleAsync(item => item.Id == requirementId);

        statusRequirement.Status = RequirementStatus.Rejected;
        await statusContext.SaveChangesAsync();

        linkRequirement.ProjectId = projectId;
        await Assert.ThrowsExactlyAsync<DbUpdateConcurrencyException>(() => linkContext.SaveChangesAsync());
    }

    [TestMethod]
    public async Task StaleDocumentSequenceUpdateIsRejected()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteContext>()
            .UseSqlite(connection)
            .Options;

        await using (var setup = new SqliteContext(options))
        {
            await setup.Database.EnsureCreatedAsync();
            setup.DocumentSequences.Add(new DocumentSequence
            {
                DocumentType = "Project",
                Year = 2026,
                CurrentValue = 0
            });
            await setup.SaveChangesAsync();
        }

        await using var first = new SqliteContext(options);
        await using var second = new SqliteContext(options);
        var firstSequence = await first.DocumentSequences.SingleAsync();
        var staleSequence = await second.DocumentSequences.SingleAsync();

        firstSequence.CurrentValue++;
        await first.SaveChangesAsync();
        Assert.AreEqual(1, firstSequence.Version);

        staleSequence.CurrentValue++;
        await Assert.ThrowsExactlyAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
    }
}
