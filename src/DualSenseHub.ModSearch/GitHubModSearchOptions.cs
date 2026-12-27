namespace DualSenseHub.ModSearch;

/// <summary>
/// Optional settings for <see cref="GitHubModSearchProvider"/>.
/// No token is required: GitHub's public search API works unauthenticated with lower rate limits.
/// An optional token only raises the limits and is never stored or logged by this module.
/// </summary>
public sealed class GitHubModSearchOptions
{
    public static TimeSpan DefaultRequestTimeout => TimeSpan.FromSeconds(10);

    /// <summary>
    /// Optional GitHub token sent as a Bearer authorization header. Leave null for anonymous access.
    /// </summary>
    public string? AccessToken { get; init; }

    /// <summary>
    /// Per-request timeout covering both response headers and body reading. Defaults to 10 seconds.
    /// </summary>
    public TimeSpan RequestTimeout { get; init; } = DefaultRequestTimeout;
}
