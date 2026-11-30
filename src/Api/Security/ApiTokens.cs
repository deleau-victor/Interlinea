using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Api.Security;

/// <summary>
/// Two bearer tokens, read from configuration: <c>Tokens:User</c> for the search routes,
/// <c>Tokens:Worker</c> for the worker's. A token that is not configured lets no one in.
/// </summary>
internal sealed class ApiTokensHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IConfiguration configuration)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "ApiTokens";
    public const string UserPolicy = "User";
    public const string WorkerPolicy = "Worker";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? header = Request.Headers.Authorization.ToString();
        if (string.IsNullOrEmpty(header) || !header.StartsWith("Bearer ", StringComparison.Ordinal))
            return Task.FromResult(AuthenticateResult.NoResult());

        string presented = header["Bearer ".Length..];
        string? role = Matches(presented, configuration["Tokens:User"]) ? UserPolicy
            : Matches(presented, configuration["Tokens:Worker"]) ? WorkerPolicy
            : null;
        if (role is null)
            return Task.FromResult(AuthenticateResult.Fail("Unknown token."));

        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], SchemeName);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }

    /// <summary>Constant time, so that the comparison does not tell how much of a guess was right.</summary>
    private static bool Matches(string presented, string? expected) =>
        !string.IsNullOrEmpty(expected)
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(expected));
}

internal static class ApiTokens
{
    public static IServiceCollection AddApiTokens(this IServiceCollection services)
    {
        services.AddAuthentication(ApiTokensHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, ApiTokensHandler>(ApiTokensHandler.SchemeName, null);
        services.AddAuthorizationBuilder()
            .AddPolicy(ApiTokensHandler.UserPolicy, policy => policy.RequireRole(ApiTokensHandler.UserPolicy))
            .AddPolicy(ApiTokensHandler.WorkerPolicy, policy => policy.RequireRole(ApiTokensHandler.WorkerPolicy));
        return services;
    }
}
