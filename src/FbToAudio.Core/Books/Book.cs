namespace FbToAudio.Core.Books;

public sealed record Book(string Title, IReadOnlyList<string> Authors, IReadOnlyList<Chapter> Chapters)
{
    public string AuthorsDisplay => string.Join(", ", Authors);
}

public sealed record Chapter(int Number, string ShortName, string FullTitle, bool IsPreface, IReadOnlyList<Block> Blocks)
{
    public int CharCount => Blocks.Sum(b => b.Text.Length);
}

public enum BlockKind
{
    Title,
    Subtitle,
    Epigraph,
    Paragraph,
    PoemLine,
}

public sealed record Block(BlockKind Kind, string Text);
