using System.Text;
using FbToAudio.Core.Books;

namespace FbToAudio.Tests;

public class Fb2ParserTests
{
    private static Book Parse(string body, string extraBodies = "", string encoding = "utf-8")
    {
        var xml = $"""
            <?xml version="1.0" encoding="{encoding}"?>
            <FictionBook xmlns="http://www.gribuser.ru/xml/fictionbook/2.0" xmlns:l="http://www.w3.org/1999/xlink">
              <description>
                <title-info>
                  <author><first-name>Евгений</first-name><last-name>Капба</last-name></author>
                  <book-title>Космос. Today</book-title>
                </title-info>
              </description>
              <body>{body}</body>
              {extraBodies}
            </FictionBook>
            """;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Fb2Parser.Parse(new MemoryStream(Encoding.GetEncoding(encoding).GetBytes(xml)));
    }

    [Fact]
    public void Reads_title_and_authors()
    {
        var book = Parse("<section><title><p>Глава 1</p></title><p>Текст.</p></section>");

        Assert.Equal("Космос. Today", book.Title);
        Assert.Equal(["Евгений Капба"], book.Authors);
    }

    [Fact]
    public void Everything_before_first_titled_section_goes_to_preface()
    {
        var book = Parse("""
            <title><p>Евгений Капба</p><p>Космос. Today</p></title>
            <epigraph><p>Все герои вымышлены.</p></epigraph>
            <section><p>Место действия: параллельный мир.</p></section>
            <section><title><p>Глава 1</p><p>Все не то, чем кажется</p></title><p>Десантный бот дрожал.</p></section>
            <section><title><p>Глава 2. Пустырь</p></title><p>Бегом!</p></section>
            """);

        Assert.Collection(book.Chapters,
            preface =>
            {
                Assert.True(preface.IsPreface);
                Assert.Equal(1, preface.Number);
                Assert.Equal("Предисловие", preface.ShortName);
                Assert.Equal(
                    ["Евгений Капба", "Космос. Today", "Все герои вымышлены.", "Место действия: параллельный мир."],
                    preface.Blocks.Select(b => b.Text));
            },
            first =>
            {
                Assert.Equal(2, first.Number);
                Assert.Equal("Глава 1", first.ShortName);
                Assert.Equal("Глава 1. Все не то, чем кажется", first.FullTitle);
                Assert.Equal([BlockKind.Title, BlockKind.Title, BlockKind.Paragraph], first.Blocks.Select(b => b.Kind));
            },
            second =>
            {
                Assert.Equal(3, second.Number);
                Assert.Equal("Глава 2", second.ShortName);
            });
    }

    [Fact]
    public void No_preface_when_book_starts_with_chapter()
    {
        var book = Parse("<section><title><p>Пролог</p></title><p>Начало.</p></section>");

        var chapter = Assert.Single(book.Chapters);
        Assert.False(chapter.IsPreface);
        Assert.Equal(1, chapter.Number);
        Assert.Equal("Пролог", chapter.ShortName);
    }

    [Fact]
    public void Part_heading_is_read_at_start_of_its_first_chapter()
    {
        var book = Parse("""
            <section>
              <title><p>Часть первая</p></title>
              <epigraph><p>Эпиграф части.</p></epigraph>
              <section><title><p>Глава 1</p></title><p>Один.</p></section>
              <section><title><p>Глава 2</p></title><p>Два.</p></section>
            </section>
            <section>
              <title><p>Часть вторая</p></title>
              <section><title><p>Глава 3</p></title><p>Три.</p></section>
            </section>
            """);

        Assert.Equal(["Глава 1", "Глава 2", "Глава 3"], book.Chapters.Select(c => c.ShortName));
        Assert.Equal(["Часть первая", "Эпиграф части.", "Глава 1", "Один."], book.Chapters[0].Blocks.Select(b => b.Text));
        Assert.Equal(["Глава 2", "Два."], book.Chapters[1].Blocks.Select(b => b.Text));
        Assert.Equal(["Часть вторая", "Глава 3", "Три."], book.Chapters[2].Blocks.Select(b => b.Text));
    }

    [Fact]
    public void Untitled_section_after_chapter_is_appended_to_it()
    {
        var book = Parse("""
            <section><title><p>Глава 1</p></title><p>Один.</p></section>
            <section><p>Продолжение.</p></section>
            """);

        var chapter = Assert.Single(book.Chapters);
        Assert.Equal(["Глава 1", "Один.", "Продолжение."], chapter.Blocks.Select(b => b.Text));
    }

    [Fact]
    public void Notes_body_and_note_links_are_skipped()
    {
        var book = Parse(
            """<section><title><p>Глава 1</p></title><p>Слово<a l:href="#n1" type="note">[1]</a> в тексте.</p></section>""",
            """<body name="notes"><section id="n1"><title><p>1</p></title><p>Сноска.</p></section></body>""");

        var chapter = Assert.Single(book.Chapters);
        Assert.Equal("Слово в тексте.", chapter.Blocks[^1].Text);
    }

    [Fact]
    public void Reads_poems_epigraphs_and_emphasis()
    {
        var book = Parse("""
            <section>
              <title><p>Глава 1</p></title>
              <epigraph><p>Эпиграф.</p><text-author>Автор</text-author></epigraph>
              <poem><stanza><v>Строка один</v><v>Строка два</v></stanza></poem>
              <p>Очень <emphasis>важный</emphasis> текст.</p>
            </section>
            """);

        Assert.Equal(
            [(BlockKind.Title, "Глава 1"), (BlockKind.Epigraph, "Эпиграф."), (BlockKind.Epigraph, "Автор"),
             (BlockKind.PoemLine, "Строка один"), (BlockKind.PoemLine, "Строка два"), (BlockKind.Paragraph, "Очень важный текст.")],
            book.Chapters[0].Blocks.Select(b => (b.Kind, b.Text)));
    }

    [Fact]
    public void Reads_windows_1251_files()
    {
        var book = Parse("<section><title><p>Глава 1</p></title><p>Ёжик в тумане.</p></section>", encoding: "windows-1251");

        Assert.Equal("Ёжик в тумане.", book.Chapters[0].Blocks[^1].Text);
    }

    [Theory]
    [InlineData("Глава 1. Все не то, чем кажется", "Глава 1")]
    [InlineData("ГЛАВА XII", "ГЛАВА XII")]
    [InlineData("Глава первая", "Глава первая")]
    [InlineData("Часть 2: Возвращение", "Часть 2")]
    [InlineData("Пролог", "Пролог")]
    [InlineData("Эпилог. Десять лет спустя", "Эпилог")]
    [InlineData("Очень длинное название главы без всяких знаков препинания вообще", "Очень длинное название главы без всяких")]
    public void Short_name_keeps_heading_and_number(string title, string expected) =>
        Assert.Equal(expected, Fb2Parser.ShortName(title));
}
