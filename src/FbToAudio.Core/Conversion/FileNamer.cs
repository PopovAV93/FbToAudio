using System.Text;
using System.Text.RegularExpressions;

namespace FbToAudio.Core.Conversion;

public static partial class FileNamer
{
    private const int MaxPartLength = 60;

    /// <summary>Builds "01_Глава_1_Название.mp3"; numbers are zero-padded so players sort files correctly.</summary>
    public static string Build(int number, int totalFiles, string chapterName, string baseName, AudioFormat format)
    {
        var width = Math.Max(2, totalFiles.ToString().Length);
        var parts = new[] { number.ToString().PadLeft(width, '0'), Sanitize(chapterName), Sanitize(baseName) }
            .Where(p => p.Length > 0);
        return string.Join("_", parts) + format.Extension();
    }

    public static string Sanitize(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
            builder.Append(char.IsLetterOrDigit(c) || c == '-' ? c : '_');

        var result = UnderscoreRunRegex().Replace(builder.ToString(), "_").Trim('_');
        return result.Length <= MaxPartLength ? result : result[..MaxPartLength].TrimEnd('_');
    }

    [GeneratedRegex("_{2,}")]
    private static partial Regex UnderscoreRunRegex();
}
