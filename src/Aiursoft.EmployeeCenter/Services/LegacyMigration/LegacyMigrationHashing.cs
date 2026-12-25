using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Aiursoft.EmployeeCenter.Services.LegacyMigration;

public static class LegacyMigrationJson
{
    public const int MaxInputBytes = 1024 * 1024;
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web);

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}

public static class LegacyMigrationHashing
{
    public static string Fingerprint(object source) => Sha256(JsonSerializer.Serialize(source, LegacyMigrationJson.Options));
    public static string ConfigHash(object config) => Fingerprint(config);
    public static string SafeJson(object value) => JsonSerializer.Serialize(value, LegacyMigrationJson.Options);
    public static string Sha256(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}
