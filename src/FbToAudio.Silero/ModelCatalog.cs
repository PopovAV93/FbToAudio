using System.Text.RegularExpressions;

namespace FbToAudio.Silero;

/// <summary>The Russian Silero TTS line pinned by this app, and newer ids from the public catalog.</summary>
public static partial class ModelCatalog
{
    public const string CurrentId = "v5_6_ru";

    public static readonly Uri CatalogUri = new("https://raw.githubusercontent.com/snakers4/silero-models/master/models.yml");

    public static string CurrentDisplayVersion
    {
        get
        {
            var current = Parse(CurrentId);
            return DisplayVersion(current.Major, current.Minor);
        }
    }

    public static string? FindNewerDisplayVersion(string catalogYaml)
    {
        var current = Parse(CurrentId);
        (int Major, int Minor)? best = null;
        foreach (Match match in RussianTtsId().Matches(catalogYaml))
        {
            var major = int.Parse(match.Groups[1].Value);
            var minor = match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : 0;
            if (major < current.Major || (major == current.Major && minor <= current.Minor))
                continue;
            if (best is null || major > best.Value.Major || (major == best.Value.Major && minor > best.Value.Minor))
                best = (major, minor);
        }

        return best is null ? null : DisplayVersion(best.Value.Major, best.Value.Minor);
    }

    public static async Task<string?> FindNewerDisplayVersionAsync(CancellationToken cancellationToken)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        using var response = await client.GetAsync(CatalogUri, cancellationToken);
        response.EnsureSuccessStatusCode();
        var yaml = await response.Content.ReadAsStringAsync(cancellationToken);
        return FindNewerDisplayVersion(yaml);
    }

    public static string DisplayVersion(int major, int minor) => minor == 0 ? $"v{major}" : $"v{major}.{minor}";

    private static (int Major, int Minor) Parse(string id)
    {
        var match = RussianTtsId().Match(id);
        if (!match.Success)
            throw new ArgumentException($"Not a Russian Silero TTS id: {id}", nameof(id));
        return (int.Parse(match.Groups[1].Value), match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : 0);
    }

    [GeneratedRegex(@"(?<![\w])v(\d+)(?:_(\d+))?_ru(?![\w])")]
    private static partial Regex RussianTtsId();
}
