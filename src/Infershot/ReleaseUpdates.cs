using System.Net.Http;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace Infershot;

internal static class ReleaseUpdates
{
    private const string Repository = "inferixon/infertools-infershot";
    private const int NoPackageIdentity = 15700;

    internal static bool IsUnpackaged()
    {
        uint length = 0;
        return GetCurrentPackageFullName(ref length, 0) == NoPackageIdentity;
    }

    internal static async Task<AvailableUpdate?> CheckAsync(Version installed, CancellationToken cancellationToken)
    {
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(8),
            MaxResponseContentBufferSize = 1024 * 1024
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("InferShot");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        using var response = await client.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest", cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;
        var release = await response.Content.ReadFromJsonAsync<Release>(cancellationToken).ConfigureAwait(false);
        return Evaluate(release, installed);
    }

    internal static AvailableUpdate? Evaluate(Release? release, Version installed)
    {
        if (release is not { Draft: false, Prerelease: false, Tag: { Length: > 1 } tag } ||
            tag[0] != 'v' || !Version.TryParse(tag.AsSpan(1), out var version) ||
            version.Revision != -1 || !string.Equals(tag[1..], version.ToString(), StringComparison.Ordinal))
            return null;

        var expectedInstaller = $"Infershot-Setup-{version}-x64.exe";
        if (Normalize(version) <= Normalize(installed) || release.Assets?.Any(asset =>
                asset?.State == "uploaded" && string.Equals(asset.Name, expectedInstaller, StringComparison.OrdinalIgnoreCase)) != true)
            return null;

        return new AvailableUpdate(version, new Uri($"https://github.com/{Repository}/releases/tag/{tag}"));
    }

    private static Version Normalize(Version version) => new(version.Major, version.Minor, Math.Max(0, version.Build));

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int GetCurrentPackageFullName(ref uint length, nint packageFullName);

    internal sealed record Release(
        [property: JsonPropertyName("tag_name")] string? Tag,
        bool? Draft,
        bool? Prerelease,
        Asset?[]? Assets);

    internal sealed record Asset(string? Name, string? State);
    internal sealed record AvailableUpdate(Version Version, Uri Page);
}
