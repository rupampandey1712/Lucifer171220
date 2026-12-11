using StaySphere.Application.Engagement;
using StaySphere.Application.Trust;

namespace StaySphere.UnitTests.Engagement;

public sealed class LanguageDetectorTests
{
    [Theory]
    [InlineData("Hi, we will arrive tomorrow around 3 pm. Is that ok?", "en")]
    [InlineData("Hola, ¿a qué hora podemos hacer el check-in mañana?", "es")]
    [InlineData("Bonjour, nous arrivons demain vers 15 h, est-ce que c'est possible ?", "fr")]
    [InlineData("Hallo, wir kommen morgen gegen 15 Uhr an. Ist das in Ordnung?", "de")]
    [InlineData("Ciao, arriveremo domani verso le 15. Va bene per voi?", "it")]
    [InlineData("Olá, vamos chegar amanhã às 15h. Tudo bem?", "pt")]
    [InlineData("Hallo, we komen morgen rond 15 uur aan. Is dat goed?", "nl")]
    [InlineData("Hej, vi kommer imorgon vid 15. Är det okej?", "sv")]
    [InlineData("Hei, vi kommer i morgen rundt 15. Er det greit? Takk!", "nb")]
    [InlineData("Dzień dobry, przyjedziemy jutro około 15. Czy to w porządku?", "pl")]
    [InlineData("Merhaba, yarın saat 15'te geleceğiz. Sorun olur mu?", "tr")]
    [InlineData("Привет, мы приедем завтра около 15:00.", "ru")]
    [InlineData("Привіт, ми приїдемо завтра близько 15:00.", "uk")]
    [InlineData("Γεια σας, θα φτάσουμε αύριο γύρω στις 3.", "el")]
    [InlineData("مرحبا، سنصل غدا حوالي الساعة الثالثة", "ar")]
    [InlineData("こんにちは、明日15時に到着します。", "ja")]
    [InlineData("안녕하세요 내일 도착합니다", "ko")]
    [InlineData("你好，我们明天下午三点到。", "zh")]
    public void Recognises_common_languages(string text, string expected) => LanguageDetector.Detect(text).ShouldBe(expected);

    [Theory]
    [InlineData("ok")]
    [InlineData("Thanks!")]
    [InlineData("15:00")]
    [InlineData("👍")]
    [InlineData("")]
    [InlineData("Tomorrow?")]
    public void Says_nothing_about_short_or_unclear_text(string text) => LanguageDetector.Detect(text).ShouldBeNull();

    [Theory]
    [InlineData("pt-BR", "pt")]
    [InlineData("EN_us", "en")]
    [InlineData("no", "nb")]
    [InlineData("iw", "he")]
    [InlineData("xx", null)]
    [InlineData(null, null)]
    public void Normalises_language_codes(string? code, string? expected) => Languages.Normalize(code).ShouldBe(expected);
}

public sealed class TranslationPlaceholderTests
{
    [Fact]
    public void Contact_details_and_the_hidden_marker_are_swapped_for_placeholders_and_put_back()
    {
        const string text = "Write to ana@example.com or call +34 612 345 678, see www.flat.es. Old: [contact hidden]. Dates 2030-05-01 2030-05-04.";
        var (safe, values) = MessageScreening.Protect(text);

        safe.ShouldNotContain("ana@example.com");
        safe.ShouldNotContain("612 345 678");
        safe.ShouldNotContain("www.flat.es");
        safe.ShouldNotContain(MessageScreening.Hidden);
        safe.ShouldContain("2030-05-01 2030-05-04"); // dates aren't contact details
        values.Count.ShouldBe(4);

        var translated = safe.Replace("Write to", "Escribe a").Replace("or call", "o llama al");
        MessageScreening.Restore(translated, values)
            .ShouldBe("Escribe a ana@example.com o llama al +34 612 345 678, see www.flat.es. Old: [contact hidden]. Dates 2030-05-01 2030-05-04.");
    }

    [Fact]
    public void Placeholders_the_model_dropped_are_appended_and_unknown_ones_removed()
    {
        var (safe, values) = MessageScreening.Protect("Mail ana@example.com and bob@example.com");
        safe.ShouldBe("Mail [#1] and [#2]");
        MessageScreening.Restore("Escribe a [#2] [#9]", values).ShouldBe("Escribe a bob@example.com ana@example.com");
    }

    [Fact]
    public void A_placeholder_typed_by_a_user_is_not_treated_as_one()
    {
        var (safe, values) = MessageScreening.Protect("Room [#1] is ours, mail ana@example.com");
        values.ShouldBe(["ana@example.com"]);
        safe.ShouldBe("Room [ #1] is ours, mail [#1]");
    }
}
