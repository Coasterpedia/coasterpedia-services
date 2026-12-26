namespace CoasterpediaServices.ImageFetch.Fetchers;

public record FetchResult
{
    public required byte[] Bytes { get; init; }
    public required string ContentType { get; init; }
    public required string SuggestedFileName { get; init; }
    public required string Title { get; init; }
    public string? Author { get; init; }
    public required string SourceUrl { get; init; }

    /// <summary>The same page under its other address, for finding files that link to it that way.</summary>
    public string? SourceUrlAlias { get; init; }

    /// <summary>The Cargo <c>Source</c> label (e.g. "Flickr", "Wikimedia Commons").</summary>
    public required string Source { get; init; }

    /// <summary>The Cargo <c>Licence</c> value: the canonical lowercase licence slug (e.g. "cc-by-sa-3.0-de", "cc0", "pd").</summary>
    public required string License { get; init; }

    /// <summary>The file-page notice cards, in order — source-attribution card, licence card, any
    /// extras. The gadget writes these verbatim; nothing is re-derived client-side.</summary>
    public required IReadOnlyList<string> Cards { get; init; }

    /// <summary>Pixel size of <see cref="Bytes"/>, when known.</summary>
    public int? Width { get; init; }
    public int? Height { get; init; }

    /// <summary>The photo's true size at the source, set only when <see cref="Bytes"/> is a smaller copy of it.</summary>
    public int? FullWidth { get; init; }
    public int? FullHeight { get; init; }

    /// <summary>The source described the photo but wouldn't send it, so <see cref="Bytes"/> is empty.</summary>
    public bool ImageRefused { get; init; }

    public string? Date { get; init; }
    public string? Latitude { get; init; }
    public string? Longitude { get; init; }

    /// <summary>Set when a mirror hop was chased (e.g. a Commons file mirrored from Flickr) to the origin page.</summary>
    public string? OriginUrl { get; init; }
}
