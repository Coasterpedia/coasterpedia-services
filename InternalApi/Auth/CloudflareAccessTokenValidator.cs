using CoasterpediaServices.InternalApi.Options;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Tokens;

namespace CoasterpediaServices.InternalApi.Auth;

/// <summary>
/// Checks the Cf-Access-Jwt-Assertion token Access adds to every request it lets through:
/// signed by the team's key, issued by the team, for this application, and in date.
/// Fails closed when unconfigured.
/// </summary>
public sealed class CloudflareAccessTokenValidator(
    IOptions<CloudflareAccessOptions> options,
    IConfigurationManager<JsonWebKeySet> signingKeys,
    ILogger<CloudflareAccessTokenValidator> logger)
{
    private readonly CloudflareAccessOptions _options = options.Value;
    private readonly JsonWebTokenHandler _handler = new();

    public async Task<bool> ValidateAsync(string? token, CancellationToken cancel = default)
    {
        if (!_options.IsConfigured)
        {
            logger.LogWarning("CloudflareAccess is not configured, so every Access token is refused");
            return false;
        }

        if (string.IsNullOrEmpty(token))
        {
            return false;
        }

        var result = await ValidateWithCurrentKeysAsync(token, cancel);

        // Access rotates its key every six weeks. An unknown kid asks for a fresh key set;
        // ConfigurationManager refetches at most once per RefreshInterval, so forged kids can't flood it.
        if (result.Exception is SecurityTokenSignatureKeyNotFoundException)
        {
            signingKeys.RequestRefresh();
            result = await ValidateWithCurrentKeysAsync(token, cancel);
        }

        if (!result.IsValid)
        {
            logger.LogInformation("Refused a Cloudflare Access token: {Reason}", result.Exception?.GetType().Name);
        }

        return result.IsValid;
    }

    private async Task<TokenValidationResult> ValidateWithCurrentKeysAsync(string token, CancellationToken cancel)
    {
        JsonWebKeySet keys;
        try
        {
            keys = await signingKeys.GetConfigurationAsync(cancel);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError(e, "Couldn't fetch the Cloudflare Access signing keys");
            return new TokenValidationResult { IsValid = false, Exception = e };
        }

        return await _handler.ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = $"https://{_options.TeamDomain}",
            ValidAudience = _options.Audience,
            IssuerSigningKeys = keys.GetSigningKeys(),
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.FromMinutes(1),
        });
    }
}

public static class CloudflareAccessExtensions
{
    public static IServiceCollection AddCloudflareAccess(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<CloudflareAccessOptions>()
            .Bind(configuration.GetSection("CloudflareAccess"));

        services.AddSingleton<IConfigurationManager<JsonWebKeySet>>(sp =>
        {
            var teamDomain = sp.GetRequiredService<IOptions<CloudflareAccessOptions>>().Value.TeamDomain;
            return new ConfigurationManager<JsonWebKeySet>(
                $"https://{teamDomain}/cdn-cgi/access/certs",
                new JsonWebKeySetRetriever(),
                new HttpDocumentRetriever { RequireHttps = true });
        });

        services.AddSingleton<CloudflareAccessTokenValidator>();
        return services;
    }

    private sealed class JsonWebKeySetRetriever : IConfigurationRetriever<JsonWebKeySet>
    {
        public async Task<JsonWebKeySet> GetConfigurationAsync(string address, IDocumentRetriever retriever, CancellationToken cancel)
            => new(await retriever.GetDocumentAsync(address, cancel));
    }
}
