using System.Net;
using System.Net.Http.Headers;
using CoasterpediaServices.ImageFetch.Auth;
using CoasterpediaServices.ImageFetch.Clients.Commons;
using CoasterpediaServices.ImageFetch.Clients.Flickr;
using CoasterpediaServices.ImageFetch.Clients.Geograph;
using CoasterpediaServices.ImageFetch.Clients.GeographDe;
using CoasterpediaServices.ImageFetch.Clients.Wikimapia;
using CoasterpediaServices.ImageFetch.Clients.YouTube;
using CoasterpediaServices.ImageFetch.Fetchers;
using CoasterpediaServices.ImageFetch.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Refit;

namespace CoasterpediaServices.ImageFetch;

public static class ImageFetchServiceCollectionExtensions
{
    private const string UserAgent = "CoasterpediaImageFetch/1.0 (https://coasterpedia.net)";

    public static IServiceCollection AddImageFetch(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<FlickrConfig>()
            .Bind(configuration.GetSection(nameof(FlickrConfig)))
            .ValidateOnStart();

        services.AddOptions<CommonsConfig>()
            .Bind(configuration.GetSection(nameof(CommonsConfig)))
            .ValidateOnStart();

        services.AddOptions<GeographConfig>()
            .Bind(configuration.GetSection(nameof(GeographConfig)))
            .ValidateOnStart();

        services.AddOptions<WikimapiaConfig>()
            .Bind(configuration.GetSection(nameof(WikimapiaConfig)))
            .ValidateOnStart();

        services.AddOptions<GeographDeConfig>()
            .Bind(configuration.GetSection(nameof(GeographDeConfig)));

        var commonsConfig = configuration.GetRequiredSection(nameof(CommonsConfig)).Get<CommonsConfig>()
                             ?? throw new InvalidOperationException("CommonsConfig configuration is missing");

        var geographConfig = configuration.GetRequiredSection(nameof(GeographConfig)).Get<GeographConfig>()
                              ?? throw new InvalidOperationException("GeographConfig configuration is missing");

        services.AddRefitGeneratedClient<IGeographClient>(RefitSettings.ForJsonContext(GeographJsonContext.Default))
            .ConfigureHttpClient(c =>
            {
                c.BaseAddress = new Uri("https://api.geograph.org.uk");
                c.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
                c.DefaultRequestHeaders.Add("X-Api-Key", geographConfig.ApiKey);
            });

        services.AddRefitGeneratedClient<IWikimapiaClient>(RefitSettings.ForJsonContext(WikimapiaJsonContext.Default))
            .ConfigureHttpClient(c =>
            {
                c.BaseAddress = new Uri("http://api.wikimapia.org");
                c.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
            });

        services.AddRefitGeneratedClient<IFlickrClient>(RefitSettings.ForJsonContext(FlickrJsonContext.Default))
            .ConfigureHttpClient(c =>
            {
                c.BaseAddress = new Uri("https://api.flickr.com");
                c.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
            });

        var youTubeConfig = configuration.GetSection(nameof(YouTubeConfig)).Get<YouTubeConfig>() ?? new YouTubeConfig();
        services.AddRefitGeneratedClient<IYouTubeClient>(RefitSettings.ForJsonContext(YouTubeJsonContext.Default))
            .ConfigureHttpClient(c =>
            {
                c.BaseAddress = new Uri("https://www.googleapis.com");
                c.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
                c.DefaultRequestHeaders.Add("X-Goog-Api-Key", youTubeConfig.ApiKey);
            });

        services.AddHttpClient<CommonsClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.All
            })
            .ConfigureHttpClient(c =>
            {
                c.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
                c.DefaultRequestHeaders.Referrer = new Uri("https://coasterpedia.net");
                c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", commonsConfig.AccessToken);
            });
        services.AddSingleton<CommonsSiteAccessor>();

        services.AddSingleton<FlickrLicenseCache>();

        services.AddHttpClient<GeographFetcher>()
            .ConfigureHttpClient(c =>
            {
                c.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
                c.DefaultRequestHeaders.Add("X-Api-Key", geographConfig.ApiKey);
            });
        services.AddTransient<ISourceFetcher>(sp => sp.GetRequiredService<GeographFetcher>());

        // Geograph Deutschland: no Refit client — the endpoint is read as XML, because the site's
        // JSON encoder corrupts every umlaut. The API key is read from options by both the client
        // and GeographDeFetcher; the image server 403s keyless downloads, so it is required in practice.
        services.AddHttpClient<IGeographDeClient, GeographDeClient>()
            .ConfigureHttpClient(c =>
            {
                c.BaseAddress = new Uri("https://geo.hlipp.de");
                c.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
            });

        services.AddHttpClient<GeographDeFetcher>()
            .ConfigureHttpClient(c => c.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent));
        services.AddTransient<ISourceFetcher>(sp => sp.GetRequiredService<GeographDeFetcher>());

        services.AddHttpClient<FlickrFetcher>()
            .ConfigureHttpClient(c => c.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent));
        services.AddTransient<ISourceFetcher>(sp => sp.GetRequiredService<FlickrFetcher>());

        services.AddTransient<CommonsFetcher>();
        services.AddTransient<ISourceFetcher>(sp => sp.GetRequiredService<CommonsFetcher>());

        services.AddHttpClient<WikimapiaFetcher>()
            .ConfigureHttpClient(c => c.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent));
        services.AddTransient<ISourceFetcher>(sp => sp.GetRequiredService<WikimapiaFetcher>());

        services.AddTransient<ISourceFetcher, YouTubeFetcher>();

        services.AddSingleton<ImageFetchDispatcher>();

        services.AddTransient<FlickrAlbumFetcher>();
        services.AddTransient<ICollectionFetcher>(sp => sp.GetRequiredService<FlickrAlbumFetcher>());

        services.AddTransient<CommonsCategoryFetcher>();
        services.AddTransient<ICollectionFetcher>(sp => sp.GetRequiredService<CommonsCategoryFetcher>());

        services.AddTransient<WikimapiaCollectionFetcher>();
        services.AddTransient<ICollectionFetcher>(sp => sp.GetRequiredService<WikimapiaCollectionFetcher>());

        services.AddSingleton<ImageFetchCollectionDispatcher>();

        // No cookie jar: the endpoint controls exactly which cookie header is forwarded, per request.
        services.AddHttpClient("WikiUserInfoGate")
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                UseCookies = false,
                AllowAutoRedirect = false
            })
            .ConfigureHttpClient(c => c.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent));

        services.AddScoped<SameOriginCsrfFilter>();
        services.AddScoped<WikiUserInfoGateFilter>();

        return services;
    }
}
