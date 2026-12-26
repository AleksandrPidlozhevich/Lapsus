using Lapsus.Core.Correction;
using Lapsus.Core.Layout;

namespace Lapsus.Core.Tests.Languages;

public sealed class TypingFixtureTests
{
    private const string Suffix = ".cases.tsv";

    // "bg-bds.cases.tsv" is typed on the layout of that key; mixed.cases.tsv belongs to MixedLayoutLineTests
    private static IEnumerable<string> Fixtures =>
        Directory.EnumerateFiles(TestDictionaries.FixtureDir, "*" + Suffix)
            .Select(path => Path.GetFileName(path)[..^Suffix.Length])
            .Where(name => name != "mixed")
            .Order(StringComparer.Ordinal);

    public static TheoryData<string, string, string, string, string> Cases()
    {
        var data = new TheoryData<string, string, string, string, string>();
        foreach (var fixture in Fixtures)
        foreach (var line in File.ReadLines(Path.Combine(TestDictionaries.FixtureDir, fixture + Suffix)))
        {
            if (line.Length == 0 || line[0] == '#')
                continue;

            var fields = line.Split('\t');
            data.Add(fixture, fields[0], fields[1], fields[2], fields.Length > 3 ? fields[3] : string.Empty);
        }

        return data;
    }

    [Fact]
    public void Every_language_with_a_layout_of_its_own_has_a_fair_share_of_cases()
    {
        var counts = Cases().CountBy(row => Layouts.Find((string)row[0]).Code).ToDictionary();

        Assert.All(Layouts.Others.Select(l => l.Code).Distinct(),
            code => Assert.True(counts.GetValueOrDefault(code) >= 20, $"{code}: {counts.GetValueOrDefault(code)} cases"));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Typed_as_a_native_speaker_types(string fixture, string typed, string expected, string status, string note)
    {
        Check(fixture, typed, expected, status, note);
    }

    private static void Check(string fixture, string typed, string expected, string status, string note)
    {
        var language = Layouts.Find(fixture);
        var corrector = new TestDictionaries()
            .WithFixture("en", Script.Latin).WithFixture(language.Code, language.Script).Corrector();

        var active = Scripts.Dominant(typed) == language.Script ? language.Source : Layouts.English.Source;
        var installed = new[] { Layouts.English.Source, language.Source };
        var candidates = new[] { Layouts.English.Candidate, language.Candidate };

        var got = corrector.CorrectPhrase(typed, active, installed, candidates, null, new CorrectionHints(Pressed: true)).Corrected;

        switch (status)
        {
            case "ok":
                Assert.True(expected == got, $"{note}: \"{typed}\" → \"{got}\", wanted \"{expected}\"");
                break;
            case "pending":
                Assert.True(expected != got, $"{note}: \"{typed}\" now comes back right — mark the row ok");
                break;
            default:
                throw new InvalidDataException($"Unknown status \"{status}\" for \"{typed}\"; use ok or pending.");
        }
    }
}
