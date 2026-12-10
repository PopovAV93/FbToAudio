using FbToAudio.Silero;

namespace FbToAudio.Tests;

public class ModelCatalogTests
{
    [Fact]
    public void Current_line_is_not_reported_as_newer()
    {
        const string yaml = """
            v5_6_ru:
              package: https://models.silero.ai/models/tts/ru/v5_6_ru.pt
            v5_5_ru:
            v5_ru:
            v4_ru:
            v5_cis_base:
            """;

        Assert.Null(ModelCatalog.FindNewerDisplayVersion(yaml));
        Assert.Equal("v5.6", ModelCatalog.CurrentDisplayVersion);
    }

    [Fact]
    public void Newer_russian_id_is_the_highest_one()
    {
        const string yaml = """
            v5_7_ru:
            v5_10_ru:
            v6_ru:
            v5_cis_ext:
            """;

        Assert.Equal("v6", ModelCatalog.FindNewerDisplayVersion(yaml));
    }

    [Fact]
    public void Minor_update_uses_a_dot()
    {
        Assert.Equal("v5.7", ModelCatalog.FindNewerDisplayVersion("speaker: v5_7_ru"));
    }
}
