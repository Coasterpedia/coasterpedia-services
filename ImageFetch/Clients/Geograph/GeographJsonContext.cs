using System.Text.Json.Serialization;

namespace CoasterpediaServices.ImageFetch.Clients.Geograph;

// Refit 17+ needs type metadata for generated clients; reflection JSON is no longer a silent fallback.
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(GeographResponse))]
internal partial class GeographJsonContext : JsonSerializerContext;
