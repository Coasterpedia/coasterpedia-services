using System.Security.Cryptography;
using CoasterpediaServices.InternalApi.Auth;
using CoasterpediaServices.InternalApi.Options;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Tokens;
using Xunit;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace CoasterpediaServices.InternalApi.Tests;

public class CloudflareAccessTokenValidatorTests
{
    private const string TeamDomain = "coasterpedia.cloudflareaccess.com";
    private const string Audience = "services-aud";

    private static readonly CloudflareAccessOptions Configured = new() { TeamDomain = TeamDomain, Audience = Audience };

    private readonly SigningKey _key = new("key-1");

    [Fact]
    public async Task AcceptsATokenFromAccess()
    {
        Assert.True(await Check(Validator(Keys(_key)), Token(_key)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("alex@example.com")]
    [InlineData("not.a.jwt")]
    public async Task RefusesAMissingOrMalformedToken(string? token)
    {
        Assert.False(await Check(Validator(Keys(_key)), token));
    }

    [Fact]
    public async Task RefusesATokenForAnotherApplication()
    {
        Assert.False(await Check(Validator(Keys(_key)), Token(_key, audience: "api-aud")));
    }

    [Fact]
    public async Task RefusesATokenFromAnotherTeam()
    {
        Assert.False(await Check(Validator(Keys(_key)), Token(_key, issuer: "https://someone-else.cloudflareaccess.com")));
    }

    [Fact]
    public async Task RefusesAnExpiredToken()
    {
        var expired = Token(_key, expires: DateTime.UtcNow.AddMinutes(-10));
        Assert.False(await Check(Validator(Keys(_key)), expired));
    }

    [Fact]
    public async Task RefusesATokenSignedWithAnotherKeyUnderTheSameKid()
    {
        var forger = new SigningKey(_key.Id);
        Assert.False(await Check(Validator(Keys(_key)), Token(forger)));
    }

    [Fact]
    public async Task RefusesAnUnsignedToken()
    {
        var unsigned = new JsonWebTokenHandler().CreateToken(Descriptor(signing: null));
        Assert.False(await Check(Validator(Keys(_key)), unsigned));
    }

    [Fact]
    public async Task RefusesEverythingWhenUnconfigured()
    {
        var validator = new CloudflareAccessTokenValidator(
            MsOptions.Create(new CloudflareAccessOptions()), Keys(_key), NullLogger<CloudflareAccessTokenValidator>.Instance);
        Assert.False(await Check(validator, Token(_key)));
    }

    [Fact]
    public async Task FetchesNewKeysOnceWhenAccessHasRotated()
    {
        var rotated = new SigningKey("key-2");
        var keys = new FakeKeys(Set(_key), Set(_key, rotated));

        Assert.True(await Check(Validator(keys), Token(rotated)));
        Assert.Equal(1, keys.Refreshes);
    }

    private static Task<bool> Check(CloudflareAccessTokenValidator validator, string? token) =>
        validator.ValidateAsync(token, TestContext.Current.CancellationToken);

    private static CloudflareAccessTokenValidator Validator(IConfigurationManager<JsonWebKeySet> keys) =>
        new(MsOptions.Create(Configured), keys, NullLogger<CloudflareAccessTokenValidator>.Instance);

    private static FakeKeys Keys(params SigningKey[] keys) => new(Set(keys));

    private static JsonWebKeySet Set(params SigningKey[] keys)
    {
        var set = new JsonWebKeySet();
        foreach (var key in keys)
        {
            set.Keys.Add(key.Public);
        }
        return set;
    }

    private static string Token(SigningKey key, string? audience = null, string? issuer = null, DateTime? expires = null) =>
        new JsonWebTokenHandler().CreateToken(Descriptor(
            new SigningCredentials(key.Private, SecurityAlgorithms.RsaSha256), audience, issuer, expires));

    private static SecurityTokenDescriptor Descriptor(
        SigningCredentials? signing, string? audience = null, string? issuer = null, DateTime? expires = null)
    {
        var exp = expires ?? DateTime.UtcNow.AddHours(1);
        return new SecurityTokenDescriptor
        {
            Issuer = issuer ?? $"https://{TeamDomain}",
            Audience = audience ?? Audience,
            IssuedAt = exp.AddHours(-2),
            NotBefore = exp.AddHours(-2),
            Expires = exp,
            Claims = new Dictionary<string, object> { ["email"] = "alex@example.com" },
            SigningCredentials = signing,
        };
    }

    private sealed class SigningKey
    {
        public SigningKey(string id)
        {
            var rsa = RSA.Create(2048);
            Id = id;
            Private = new RsaSecurityKey(rsa) { KeyId = id };
            Public = JsonWebKeyConverter.ConvertFromRSASecurityKey(new RsaSecurityKey(rsa.ExportParameters(false)) { KeyId = id });
            Public.Use = "sig";
            Public.Alg = SecurityAlgorithms.RsaSha256;
        }

        public string Id { get; }
        public RsaSecurityKey Private { get; }
        public JsonWebKey Public { get; }
    }

    /// <summary>Serves each key set in turn, moving on at every refresh.</summary>
    private sealed class FakeKeys(params JsonWebKeySet[] sets) : IConfigurationManager<JsonWebKeySet>
    {
        public int Refreshes { get; private set; }

        public Task<JsonWebKeySet> GetConfigurationAsync(CancellationToken cancel) =>
            Task.FromResult(sets[Math.Min(Refreshes, sets.Length - 1)]);

        public void RequestRefresh() => Refreshes++;
    }
}
