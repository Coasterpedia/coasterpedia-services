namespace CoasterpediaServices.InternalApi.Options;

/// <summary>
/// The Cloudflare Access application in front of services.coasterpedia.net.
/// Neither value is secret: Access publishes the team's signing keys, and the AUD tag only
/// names the application a token was issued for.
/// </summary>
public record CloudflareAccessOptions
{
    /// <summary>The team domain, e.g. coasterpedia.cloudflareaccess.com.</summary>
    public string TeamDomain { get; init; } = "";

    /// <summary>The Access application's AUD tag.</summary>
    public string Audience { get; init; } = "";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(TeamDomain) && !string.IsNullOrWhiteSpace(Audience);
}
