using System.Globalization;
using Aiursoft.AgentKit;
using Aiursoft.EmployeeCenter.Authorization;
using Newtonsoft.Json.Linq;

namespace Aiursoft.EmployeeCenter.Services.Agent.Tools;

public abstract class EmployeeCenterAgentToolBase(EmployeeCenterAgentActor actor) : IAgentTool
{
    protected EmployeeCenterAgentActor Actor { get; } = actor;

    public abstract ToolDefinition Definition { get; }

    public async ValueTask<JToken> ExecuteAsync(JToken arguments, CancellationToken cancellationToken)
    {
        // Second line of defense: every tool re-verifies base and module permissions on execution.
        Actor.EnsurePermission(AppPermissionNames.CanChatWithAi);
        EnsureAuthorized();
        var args = arguments as JObject ?? new JObject();
        return await ExecuteAuthorizedAsync(args, cancellationToken);
    }

    protected virtual void EnsureAuthorized()
    {
    }

    protected abstract Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken);

    protected static JObject ObjectSchema(
        Dictionary<string, JObject>? properties = null,
        string[]? required = null)
    {
        var props = new JObject();
        if (properties != null)
        {
            foreach (var (key, value) in properties)
            {
                props[key] = value;
            }
        }

        var schema = new JObject
        {
            ["type"] = "object",
            ["properties"] = props,
            ["additionalProperties"] = false
        };

        if (required is { Length: > 0 })
        {
            schema["required"] = JArray.FromObject(required);
        }

        return schema;
    }

    protected static JObject StringParam(string description) => new()
    {
        ["type"] = "string",
        ["description"] = description
    };

    protected static JObject IntegerParam(string description) => new()
    {
        ["type"] = "integer",
        ["description"] = description
    };

    protected static JObject BooleanParam(string description) => new()
    {
        ["type"] = "boolean",
        ["description"] = description
    };

    protected static string? ReadString(JObject args, string name)
    {
        var token = args[name];
        if (token is null || token.Type == JTokenType.Null)
        {
            return null;
        }

        var value = token.Type == JTokenType.String ? token.Value<string>() : token.ToString();
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    protected const int MaxPage = 10_000;

    protected static int? ReadInt(JObject args, string name)
    {
        var token = args[name];
        if (token is null || token.Type == JTokenType.Null)
        {
            return null;
        }

        if (token.Type == JTokenType.Integer)
        {
            return int.TryParse(token.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var intValue)
                ? intValue
                : null;
        }

        return int.TryParse(token.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    protected static bool? ReadBool(JObject args, string name)
    {
        var token = args[name];
        if (token is null || token.Type == JTokenType.Null)
        {
            return null;
        }

        if (token.Type == JTokenType.Boolean)
        {
            return token.Value<bool>();
        }

        return bool.TryParse(token.ToString(), out var parsed) ? parsed : null;
    }

    protected static DateTime? ReadUtcDate(JObject args, string name)
    {
        var raw = ReadString(args, name);
        if (raw is null)
        {
            return null;
        }

        return DateTime.TryParse(
            raw,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : null;
    }

    protected static int ReadLimit(JObject args, int defaultValue = 20, int maxValue = 50)
    {
        var raw = ReadInt(args, "limit") ?? defaultValue;
        return Math.Clamp(raw, 1, maxValue);
    }

    protected static int ReadPage(JObject args) => Math.Clamp(ReadInt(args, "page") ?? 1, 1, MaxPage);

    protected static string Truncate(string? value, int maxLength = 2000)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value.Length <= maxLength
            ? value
            : value[..maxLength] + "...(truncated)";
    }

    protected static string? MaskBankAccount(string? bankAccount)
    {
        if (string.IsNullOrWhiteSpace(bankAccount))
        {
            return null;
        }

        var trimmed = bankAccount.Trim();
        return trimmed.Length <= 4
            ? "****"
            : $"****{trimmed[^4..]}";
    }

    protected static string BuildSnippet(string? text, string? keyword, int maxLength = 400)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        if (string.IsNullOrWhiteSpace(keyword))
        {
            return Truncate(text.Trim(), maxLength);
        }

        var index = text.IndexOf(keyword, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            return Truncate(text.Trim(), maxLength);
        }

        var start = Math.Max(0, index - maxLength / 3);
        var length = Math.Min(maxLength, text.Length - start);
        var prefix = start > 0 ? "..." : string.Empty;
        var suffix = start + length < text.Length ? "..." : string.Empty;
        return prefix + text.Substring(start, length).Trim() + suffix;
    }

    protected static JObject ErrorResult(string error) => new()
    {
        ["error"] = error
    };
}
