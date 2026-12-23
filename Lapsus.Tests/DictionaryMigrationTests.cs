using Lapsus.Core.Correction;
using Lapsus.Core.Layout;
using Lapsus.Core.Spelling;
using Lapsus.Settings;
using System.Globalization;

namespace Lapsus.Tests;

public sealed class DictionaryMigrationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"lapsus-migrate-{Guid.NewGuid():N}");

    public DictionaryMigrationTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void An_outdated_installed_list_is_cleaned_once_and_marked_current()
    {
        var store = new DictionaryStore(_directory);
        var uk = DictionaryCatalog.Available.Single(d => d.Code == "uk");
        File.WriteAllText(store.PathFor("uk"), "привіт 900\nнeт 800\nвітаю 700\n");
        File.WriteAllText(Path.Combine(_directory, "uk.version"), (uk.Version - 1).ToString(CultureInfo.InvariantCulture));
        Assert.True(store.IsOutdated(uk));

        store.CleanOutdatedLists();

        Assert.DoesNotContain("нeт", File.ReadAllText(store.PathFor("uk")));
        Assert.Contains("привіт 900", File.ReadAllText(store.PathFor("uk")));
        Assert.False(store.IsOutdated(uk));
    }

    [Fact]
    public void A_current_list_is_not_touched()
    {
        var store = new DictionaryStore(_directory);
        var uk = DictionaryCatalog.Available.Single(d => d.Code == "uk");
        File.WriteAllText(store.PathFor("uk"), "нeт 800\n");
        File.WriteAllText(Path.Combine(_directory, "uk.version"), uk.Version.ToString(CultureInfo.InvariantCulture));

        store.CleanOutdatedLists();

        Assert.Contains("нeт 800", File.ReadAllText(store.PathFor("uk")));
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void With_no_list_at_all_no_built_in_english_is_added()
    {
        Assert.Empty(new DictionaryStore(_directory).ForCorrection(["en", "ru"]));
    }

    [Fact]
    public void A_language_with_no_layout_gets_no_built_in_list()
    {
        var store = new DictionaryStore(_directory);
        File.WriteAllText(store.PathFor("ru"), "привет 900\n");

        Assert.Equal(["ru"], store.ForCorrection(["ru"]).Select(s => s.Code));
    }

    [Fact]
    public void Every_catalog_language_ships_a_built_in_list_of_the_same_length()
    {
        var store = new DictionaryStore(_directory);
        File.WriteAllText(store.PathFor("ru"), "привет 900\n");
        var others = DictionaryCatalog.Available.Select(d => d.Code).Where(code => code != "ru").ToArray();

        var builtIn = store.ForCorrection(["ru", .. others]).Where(s => s.LookupOnly && s.Code != DictionaryStore.TermsCode).ToArray();

        Assert.Equal(others.Order(), builtIn.Select(s => s.Code).Order());
        Assert.All(builtIn, s => Assert.Equal(1500, File.ReadLines(s.Path).Count(line => !line.StartsWith('#'))));
        Assert.All(DictionaryCatalog.Available, d => Assert.NotNull(Lapsus.Core.Spelling.CharNgramModel.BuiltInFor(d.Code)));
    }

    [Fact]
    public void Without_an_english_list_the_built_in_one_is_added_lookup_only()
    {
        var store = new DictionaryStore(_directory);
        File.WriteAllText(store.PathFor("ru"), "привет 900\n");

        var english = Assert.Single(store.ForCorrection(["en", "ru"]), s => s.Code == "en");

        Assert.True(english.LookupOnly);
        Assert.Contains("\nthe ", File.ReadAllText(english.Path));
        Assert.False(store.IsInstalled("en"));
    }

    [Fact]
    public void An_installed_english_list_replaces_the_built_in_one()
    {
        var store = new DictionaryStore(_directory);
        File.WriteAllText(store.PathFor("ru"), "привет 900\n");
        File.WriteAllText(store.PathFor("en"), "hello 900\n");

        var english = Assert.Single(store.ForCorrection(["en", "ru"]), s => s.Code == "en");

        Assert.False(english.LookupOnly);
    }

    [Theory]
    [InlineData("kpi", "kpi")]
    [InlineData("xcode", "xcode")]
    [InlineData("пшерги", "github")]
    [InlineData("jwt", "оце")]
    public void A_term_the_list_lacks_is_a_word_after_a_line_in_another_language(string typed, string expected)
    {
        var store = new DictionaryStore(_directory);
        File.WriteAllText(store.PathFor("en"), "the 900000\ncode 900\nhello 800\n");
        File.WriteAllText(store.PathFor("uk"), "та 900000\nвона 900\nчекає 800\nоце 700\nлиш 600\n");
        var corrector = new LayoutCorrector(new SpellChecker(store.ForCorrection(["en", "uk"])));
        var en = new LayoutSource(Script.Latin, "en", BundledKeyboardMaps.En);
        var uk = new LayoutSource(Script.Cyrillic, "uk", BundledKeyboardMaps.Uk);

        var result = corrector.CorrectPhrase(typed, char.IsAscii(typed[0]) ? en : uk, [en, uk],
        [
            new(Script.Latin, KeyboardLayout.En, BundledKeyboardMaps.En, "en"),
            new(Script.Cyrillic, KeyboardLayout.Uk, BundledKeyboardMaps.Uk, "uk")
        ], null, new CorrectionHints(Before: "вона чекає "));

        Assert.Equal(expected, result.Corrected);
        Assert.Equal(typed == "jwt", result.Doubtful);
    }

    [Fact]
    public void Words_the_user_kept_join_as_a_short_list_per_script()
    {
        var store = new DictionaryStore(_directory);
        File.WriteAllText(store.PathFor("ru"), "привет 900\n");

        var learned = store.ForCorrection(["ru"], ["goat", "kid", "созвон"]).Where(s => s.Code.StartsWith("user-")).ToArray();

        Assert.Equal(["user-Cyrillic", "user-Latin"], learned.Select(s => s.Code).Order());
        Assert.All(learned, s => Assert.True(s.LookupOnly));
        Assert.Equal(["goat 1", "kid 1"], File.ReadAllLines(learned.Single(s => s.Code == "user-Latin").Path));
    }
}
