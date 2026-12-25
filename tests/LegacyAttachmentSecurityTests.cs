using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.EmployeeCenter.Services.LegacyMigration;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Caching.Memory;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class LegacyAttachmentSecurityTests
{
    [TestMethod]
    public async Task RegistrarRejectsSymlinkEscapeWhenSupported()
    {
        var root = Path.Combine(Environment.CurrentDirectory, "test-artifacts", $"symlink-{Guid.NewGuid():N}");
        var approved = Path.Combine(root, "approved");
        var outside = Path.Combine(root, "outside");
        var storageRoot = Path.Combine(root, "storage");
        Directory.CreateDirectory(approved);
        Directory.CreateDirectory(outside);
        await File.WriteAllTextAsync(Path.Combine(outside, "secret.pdf"), "outside");
        var link = Path.Combine(approved, "escape");
        try { Directory.CreateSymbolicLink(link, outside); }
        catch (Exception exception) when (exception is PlatformNotSupportedException or UnauthorizedAccessException or IOException)
        {
            Directory.Delete(root, recursive: true);
            Assert.Inconclusive("Symbolic links are not supported in this test environment.");
            return;
        }
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        await using var db = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:Path"] = storageRoot }).Build();
        var storage = new StorageService(new FeatureFoldersProvider(new StorageRootPathProvider(configuration)),
            new FileLockProvider(new MemoryCache(new MemoryCacheOptions())), new EphemeralDataProtectionProvider(), configuration);
        var registrar = new LegacyAttachmentRegistrar(db, storage);
        var actor = new User { Id = "symlink-actor", UserName = "symlink-actor", DisplayName = "Symlink Actor", AvatarRelativePath = User.DefaultAvatarPath };
        var result = await registrar.ValidateOrRegisterAsync(new LegacyAttachmentCandidate("EmployeeCenterLegacy", "Reimbursement", "1", "InvoicePath",
            Path.Combine("escape", "secret.pdf"), AttachmentOwnerType.ExpenseClaim, Guid.NewGuid().ToString(), AttachmentCategory.Invoice), [approved], actor, false);
        Assert.AreEqual("ATTACHMENT_SYMLINK_ESCAPE", result.ErrorCode);
        Directory.Delete(root, recursive: true);
    }
}
