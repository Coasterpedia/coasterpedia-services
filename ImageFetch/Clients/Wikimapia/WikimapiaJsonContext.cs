using System.Text.Json.Serialization;

namespace CoasterpediaServices.ImageFetch.Clients.Wikimapia;

// Refit 17+ needs type metadata for generated clients; reflection JSON is no longer a silent fallback.
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(WikimapiaPlaceResponse))]
internal partial class WikimapiaJsonContext : JsonSerializerContext;
