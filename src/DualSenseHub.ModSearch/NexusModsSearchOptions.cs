namespace DualSenseHub.ModSearch;

/// <summary>
/// Optional settings for <see cref="NexusModsSearchProvider"/>.
/// Search works without a credential; an optional personal API key is sent only as the
/// <c>apikey</c> header and is never stored or logged by this module.
/// Per the Nexus Mods API Acceptable Use Policy, personal keys are tolerated only for
/// personal use or testing builds; a public-facing application must be registered with
/// Nexus Mods before release. Each owner or small test-group member must use their own
/// personal key and never share one key; whether use by a circle of friends is covered
/// should be clarified with support@nexusmods.com in advance. Application-Name and
/// Application-Version identify this client on every request and must never be blank or
/// impersonate another application.
/// </summary>
public sealed class NexusModsSearchOptions
{
    public static TimeSpan DefaultRequestTimeout => TimeSpan.FromSeconds(10);

    /// <summary>
    /// Optional Nexus Mods personal API key sent as the <c>apikey</c> header.
    /// Leave null or whitespace to use the public search endpoint without a credential.
    /// </summary>
    public string? ApiKey { get; init; }

    /// <summary>
    /// Application name sent in the <c>Application-Name</c> header.
    /// Defaults to <see cref="NexusModsSearchProvider.DefaultApplicationName"/>.
    /// </summary>
    public string ApplicationName { get; init; } = NexusModsSearchProvider.DefaultApplicationName;

    /// <summary>
    /// Application version sent in the <c>Application-Version</c> header.
    /// It should reflect the current release when the application is published.
    /// Defaults to <see cref="NexusModsSearchProvider.DefaultApplicationVersion"/>.
    /// </summary>
    public string ApplicationVersion { get; init; } = NexusModsSearchProvider.DefaultApplicationVersion;

    /// <summary>
    /// Timeout for the whole provider operation (game lookup and search together),
    /// covering both response headers and body reading. Defaults to 10 seconds.
    /// </summary>
    public TimeSpan RequestTimeout { get; init; } = DefaultRequestTimeout;
}
