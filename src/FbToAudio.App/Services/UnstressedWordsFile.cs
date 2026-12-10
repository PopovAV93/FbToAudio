using System.IO;
using FbToAudio.Core.Text;

namespace FbToAudio.App.Services;

/// <summary>
/// A book's list of words without stress in the replacement dictionary format. The user marks stress
/// right in the file, so existing lines are never rewritten; only words not listed yet are appended.
/// </summary>
public static class UnstressedWordsFile
{
    /// <returns>Number of words added.</returns>
    public static int Update(string path, string bookTitle, IReadOnlyList<KeyValuePair<string, int>> words)
    {
        var exists = File.Exists(path);
        var known = exists ? ReplacementDictionary.ParseKeys(File.ReadAllText(path)) : new HashSet<string>();
        var added = words.Where(w => !known.Contains(w.Key)).ToList();
        if (exists && added.Count == 0)
            return 0;

        var lines = new List<string>();
        if (!exists)
        {
            lines.Add($"# Слова книги «{bookTitle}», которых нет в словаре Vosk: без ударения модель читает их ровно.");
            lines.Add("# Поставьте \"+\" перед ударной гласной (крамбулон = крамб+улон) и сохраните файл. Правила");
            lines.Add("# применяются при прослушивании и конвертации вместе со словарём замен. Строки без \"+\" ничего не меняют.");
        }
        else
        {
            lines.Add("");
            lines.Add($"# Новые слова, {DateTime.Now:dd.MM.yyyy}");
        }
        foreach (var group in added.GroupBy(w => w.Value))
        {
            lines.Add("");
            lines.Add($"# встречается: {group.Key}");
            lines.AddRange(group.Select(w => $"{w.Key} = {w.Key}"));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.AppendAllLines(path, lines);
        return added.Count;
    }
}
