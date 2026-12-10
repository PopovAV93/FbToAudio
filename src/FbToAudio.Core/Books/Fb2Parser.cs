using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace FbToAudio.Core.Books;

public static partial class Fb2Parser
{
    public const string PrefaceName = "Предисловие";

    static Fb2Parser() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static Book Load(string path)
    {
        if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var archive = ZipFile.OpenRead(path);
            var entry = archive.Entries.FirstOrDefault(e => e.FullName.EndsWith(".fb2", StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException("В архиве нет файла .fb2");
            using var zipStream = entry.Open();
            return Parse(zipStream);
        }

        using var stream = File.OpenRead(path);
        return Parse(stream);
    }

    public static Book Parse(Stream stream)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore };
        using var reader = XmlReader.Create(stream, settings);
        return Parse(XDocument.Load(reader));
    }

    public static Book Parse(XDocument document)
    {
        var root = document.Root ?? throw new InvalidDataException("Пустой документ FB2");
        var titleInfo = root.Child("description")?.Child("title-info");
        var title = Clean(titleInfo?.Child("book-title")?.Value ?? "");
        var authors = titleInfo?.Children("author").Select(AuthorName).Where(a => a.Length > 0).ToList() ?? [];

        var body = root.Children("body").FirstOrDefault(b => b.Attribute("name") is null)
            ?? root.Children("body").FirstOrDefault()
            ?? throw new InvalidDataException("В FB2 нет элемента <body>");

        var builder = new ChapterBuilder();
        builder.VisitBody(body);
        return new Book(title.Length > 0 ? title : "Без названия", authors, builder.Build());
    }

    internal static string ShortName(string firstTitleLine)
    {
        var match = NumberedHeadingRegex().Match(firstTitleLine);
        if (match.Success)
            return $"{match.Groups["kind"].Value} {match.Groups["number"].Value}";

        var cut = firstTitleLine.IndexOfAny(['.', ':', '!', '?']);
        var name = cut > 0 ? firstTitleLine[..cut] : firstTitleLine;
        return name.Length <= 40 ? name.Trim() : name[..40].Trim();
    }

    private static string AuthorName(XElement author) =>
        Clean(string.Join(" ", new[] { "first-name", "middle-name", "last-name" }
            .Select(n => author.Child(n)?.Value)
            .Where(v => !string.IsNullOrWhiteSpace(v))));

    internal static string Clean(string text) => WhitespaceRegex().Replace(text, " ").Trim();

    private static XElement? Child(this XElement element, string name) =>
        element.Elements().FirstOrDefault(e => e.Name.LocalName == name);

    private static IEnumerable<XElement> Children(this XElement element, string name) =>
        element.Elements().Where(e => e.Name.LocalName == name);

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"^(?<kind>глава|часть|книга|том)\s+(?<number>[\p{L}\d]+)", RegexOptions.IgnoreCase)]
    private static partial Regex NumberedHeadingRegex();

    private sealed class ChapterBuilder
    {
        private readonly List<Block> _preface = [];
        private readonly List<(string ShortName, string FullTitle, List<Block> Blocks)> _chapters = [];
        private readonly List<Block> _pendingHeading = [];

        public void VisitBody(XElement body)
        {
            foreach (var element in body.Elements())
            {
                if (element.Name.LocalName == "section")
                    VisitSection(element);
                else
                    AddContent(element, _chapters.Count == 0 ? _preface : _chapters[^1].Blocks);
            }
        }

        public IReadOnlyList<Chapter> Build()
        {
            if (_pendingHeading.Count > 0)
                (_chapters.Count == 0 ? _preface : _chapters[^1].Blocks).AddRange(_pendingHeading);

            var result = new List<Chapter>();
            if (_preface.Any(b => b.Text.Length > 0))
                result.Add(new Chapter(1, PrefaceName, PrefaceName, true, _preface));

            foreach (var (shortName, fullTitle, blocks) in _chapters)
                result.Add(new Chapter(result.Count + 1, shortName, fullTitle, false, blocks));
            return result;
        }

        private void VisitSection(XElement section)
        {
            var hasSubsections = section.Elements().Any(e => e.Name.LocalName == "section");
            if (hasSubsections)
            {
                var seenSubsection = false;
                foreach (var element in section.Elements())
                {
                    if (element.Name.LocalName == "section")
                    {
                        seenSubsection = true;
                        VisitSection(element);
                    }
                    else
                    {
                        AddContent(element, seenSubsection && _chapters.Count > 0 ? _chapters[^1].Blocks : _pendingHeading);
                    }
                }
                return;
            }

            var titleLines = TitleLines(section);
            if (titleLines.Count == 0)
            {
                var target = _chapters.Count == 0 ? _preface : _chapters[^1].Blocks;
                FlushPendingHeading(target);
                foreach (var element in section.Elements())
                    AddContent(element, target);
                return;
            }

            var blocks = new List<Block>();
            FlushPendingHeading(blocks);
            foreach (var element in section.Elements())
                AddContent(element, blocks);
            _chapters.Add((ShortName(titleLines[0]), string.Join(". ", titleLines), blocks));
        }

        private void FlushPendingHeading(List<Block> target)
        {
            target.AddRange(_pendingHeading);
            _pendingHeading.Clear();
        }

        private static List<string> TitleLines(XElement section) =>
            section.Elements().FirstOrDefault(e => e.Name.LocalName == "title") is { } title
                ? title.Elements().Where(e => e.Name.LocalName == "p").Select(Text).Where(t => t.Length > 0).ToList()
                : [];

        private static void AddContent(XElement element, List<Block> target)
        {
            switch (element.Name.LocalName)
            {
                case "title":
                    AddParagraphs(element, BlockKind.Title, target);
                    break;
                case "subtitle":
                    Add(target, BlockKind.Subtitle, Text(element));
                    break;
                case "epigraph":
                    foreach (var child in element.Elements())
                    {
                        if (child.Name.LocalName == "poem")
                            AddPoem(child, target, BlockKind.Epigraph);
                        else if (child.Name.LocalName is "p" or "text-author")
                            Add(target, BlockKind.Epigraph, Text(child));
                    }
                    break;
                case "p":
                    Add(target, BlockKind.Paragraph, Text(element));
                    break;
                case "poem":
                    AddPoem(element, target, BlockKind.PoemLine);
                    break;
                case "cite":
                    foreach (var child in element.Elements())
                    {
                        if (child.Name.LocalName == "poem")
                            AddPoem(child, target, BlockKind.PoemLine);
                        else if (child.Name.LocalName is "p" or "subtitle" or "text-author")
                            Add(target, BlockKind.Paragraph, Text(child));
                    }
                    break;
            }
        }

        private static void AddParagraphs(XElement element, BlockKind kind, List<Block> target)
        {
            foreach (var p in element.Elements().Where(e => e.Name.LocalName == "p"))
                Add(target, kind, Text(p));
        }

        private static void AddPoem(XElement poem, List<Block> target, BlockKind lineKind)
        {
            foreach (var element in poem.Descendants())
            {
                switch (element.Name.LocalName)
                {
                    case "title":
                        AddParagraphs(element, BlockKind.Title, target);
                        break;
                    case "v":
                        Add(target, lineKind, Text(element));
                        break;
                    case "text-author":
                        Add(target, BlockKind.Epigraph, Text(element));
                        break;
                }
            }
        }

        private static void Add(List<Block> target, BlockKind kind, string text)
        {
            if (text.Length > 0)
                target.Add(new Block(kind, text));
        }

        private static string Text(XElement element)
        {
            var builder = new StringBuilder();
            AppendText(element, builder);
            return Clean(builder.ToString());
        }

        private static void AppendText(XElement element, StringBuilder builder)
        {
            foreach (var node in element.Nodes())
            {
                switch (node)
                {
                    case XText text:
                        builder.Append(text.Value);
                        break;
                    case XElement child when IsNoteLink(child):
                        break;
                    case XElement child:
                        AppendText(child, builder);
                        break;
                }
            }
        }

        private static bool IsNoteLink(XElement element) =>
            element.Name.LocalName == "a"
            && element.Attributes().Any(a => a.Name.LocalName == "type" && a.Value == "note");
    }
}
