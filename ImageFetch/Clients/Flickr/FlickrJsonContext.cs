using System.Text.Json.Serialization;

namespace CoasterpediaServices.ImageFetch.Clients.Flickr;

// Refit 17+ needs type metadata for generated clients; reflection JSON is no longer a silent fallback.
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(FlickrPhotoInfoEnvelope))]
[JsonSerializable(typeof(FlickrPhotoSizesEnvelope))]
[JsonSerializable(typeof(FlickrLicensesEnvelope))]
[JsonSerializable(typeof(FlickrPhotosetPhotosEnvelope))]
internal partial class FlickrJsonContext : JsonSerializerContext;
