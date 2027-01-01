using System.Text.Json.Serialization;

namespace CoasterpediaServices.ImageFetch.Clients.YouTube;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(YouTubeVideosResponse))]
internal partial class YouTubeJsonContext : JsonSerializerContext;
