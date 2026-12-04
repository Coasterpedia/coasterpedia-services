using Hangfire.Dashboard;

namespace CoasterpediaServices.InternalApi.Auth;

/// <summary>
/// Lets a dashboard request through only with a valid Cloudflare Access token.
/// The Cf-Access-Authenticated-User-Email header alone proves nothing: anything that reaches
/// the container without passing through Access can set it.
/// </summary>
public class CloudflareAccessAuthorizationFilter(CloudflareAccessTokenValidator validator) : IDashboardAsyncAuthorizationFilter
{
    public Task<bool> AuthorizeAsync(DashboardContext context)
    {
        var http = context.GetHttpContext();
        return validator.ValidateAsync(http.Request.Headers["Cf-Access-Jwt-Assertion"].ToString(), http.RequestAborted);
    }
}
