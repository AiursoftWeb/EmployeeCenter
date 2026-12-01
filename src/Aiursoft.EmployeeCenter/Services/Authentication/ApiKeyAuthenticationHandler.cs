using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.EmployeeCenter.Entities;
using EFCoreSecondLevelCacheInterceptor;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Aiursoft.EmployeeCenter.Services.Authentication;

public sealed class ApiKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    EmployeeCenterDbContext db,
    UserManager<User> userManager,
    IUserClaimsPrincipalFactory<User> principalFactory)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "PersonalApiKey";
    public const string TokenPrefix = "empl_";
    internal const string PersonalKeyIdProperty = "EmployeeCenterPersonalKeyId";

    public static string GenerateRawKey() =>
        TokenPrefix + Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    public static string HashKey(string rawKey) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawKey)));

    public static string? ReadToken(HttpRequest request)
    {
        if (!AuthenticationHeaderValue.TryParse(request.Headers.Authorization, out var header) ||
            !header.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) ||
            header.Parameter is not { } token)
        {
            return null;
        }

        token = token.Trim();
        return token.StartsWith(TokenPrefix, StringComparison.Ordinal) ? token : null;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var token = ReadToken(Request);
        if (token == null)
        {
            return AuthenticateResult.NoResult();
        }

        if (token.Length != TokenPrefix.Length + 64 ||
            !token[TokenPrefix.Length..].All(char.IsAsciiHexDigit))
        {
            return AuthenticateResult.Fail("Invalid personal API key.");
        }

        var now = DateTime.UtcNow;
        var hash = HashKey(token);

        // Credential revocation must take effect immediately without waiting for second-level cache expiry.
        var key = await db.PersonalApiKeys
            .AsNoTracking()
            .NotCacheable()
            .SingleOrDefaultAsync(k => k.KeyHash == hash, Context.RequestAborted);
        if (key == null || key.ExpirationTime <= now)
        {
            return AuthenticateResult.Fail("Invalid or expired personal API key.");
        }

        var user = await userManager.FindByIdAsync(key.UserId);
        if (user == null || await userManager.IsLockedOutAsync(user))
        {
            return AuthenticateResult.Fail("The API key owner is unavailable.");
        }

        if (!await RecordUsageAsync(key.Id, now, Context.RequestAborted))
        {
            return AuthenticateResult.Fail("Invalid or expired personal API key.");
        }

        // Rebuild current user, role, and permission claims on every request; keys carry no permission snapshot.
        var generatedPrincipal = await principalFactory.CreateAsync(user);
        var sourceIdentity = generatedPrincipal.Identities.First();
        var identity = new ClaimsIdentity(
            sourceIdentity.Claims,
            Scheme.Name,
            sourceIdentity.NameClaimType,
            sourceIdentity.RoleClaimType);

        var properties = new AuthenticationProperties();
        properties.Items[PersonalKeyIdProperty] = key.Id.ToString();
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), properties, Scheme.Name));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties) =>
        WriteProtocolAsync(Code.WrongKey, "The personal API key is missing, invalid, expired, or revoked.");

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties) =>
        WriteProtocolAsync(Code.Unauthorized, "Your account does not have permission to perform this operation.");

    private async Task<bool> RecordUsageAsync(int keyId, DateTime now, CancellationToken cancellationToken)
    {
        if (db.Database.IsRelational())
        {
            var updated = await db.PersonalApiKeys
                .Where(k => k.Id == keyId && k.ExpirationTime > now)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(k => k.TotalUses, k => k.TotalUses + 1)
                    .SetProperty(k => k.LastUsedAt, k => k.LastUsedAt == null || k.LastUsedAt < now ? now : k.LastUsedAt),
                    cancellationToken);
            return updated == 1;
        }

        var tracked = await db.PersonalApiKeys
            .SingleOrDefaultAsync(k => k.Id == keyId && k.ExpirationTime > now, cancellationToken);
        if (tracked == null)
        {
            return false;
        }

        tracked.TotalUses += 1;
        if (tracked.LastUsedAt == null || tracked.LastUsedAt < now)
        {
            tracked.LastUsedAt = now;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
    }

    private Task WriteProtocolAsync(Code code, string message)
    {
        Response.Headers.CacheControl = "no-store";
        return Context.Protocol(new AiurResponse { Code = code, Message = message })
            .ExecuteResultAsync(new ActionContext(Context, new RouteData(), new ActionDescriptor()));
    }
}
