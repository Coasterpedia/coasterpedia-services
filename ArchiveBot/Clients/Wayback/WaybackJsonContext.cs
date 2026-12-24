using System.Text.Json.Serialization;

namespace CoasterpediaServices.ArchiveBot.Clients.Wayback;

// Refit 17+ needs type metadata for generated clients; reflection JSON is no longer a silent fallback.
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(List<List<string>>))]
internal partial class WaybackJsonContext : JsonSerializerContext;
