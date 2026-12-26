using Lapsus.Core.Correction;
using Lapsus.Core.Layout;
using System.Text;

namespace Lapsus.Core.Tests.Support;

internal sealed record TestLayout(string Key, LayoutCandidate Candidate)
{
    public string Code => Candidate.LanguageCode!;

    public Script Script => Candidate.ScoringScript;

    public KeyboardMap Map => Candidate.Map;

    public LayoutSource Source => new(Script, Code, Map, Candidate.LayoutId);

    // What is on the screen when the text was typed with the other layout on.
    public string TypedOn(TestLayout other, string text)
    {
        return LayoutTranscoder.Transcode(text, Map, other.Map);
    }

    public bool CanType(string text)
    {
        foreach (var ch in Map.ComposesHangul ? Hangul.Decompose(text) : text)
            if (char.IsLetter(ch) && !Map.TryGetKey(ch, out _, out _) &&
                !Map.TryGetKey(ch.ToString().Normalize(NormalizationForm.FormD)[0], out _, out _))
                return false;

        return true;
    }
}

internal static class Layouts
{
    public static readonly TestLayout English = Named(ScriptLayouts.CandidatesFor(Script.Cyrillic)[0]);

    // Every bundled layout but the English one, straight from the app: a new layout joins the tests by itself.
    public static readonly IReadOnlyList<TestLayout> Others =
        [.. ScriptLayouts.CandidatesFor(Script.Latin).Select(Named)];

    public static TheoryData<string> Keys => [.. Others.Select(l => l.Key)];

    public static TheoryData<string> CasedKeys =>
        [.. Others.Where(l => l.Script is Script.Cyrillic or Script.Greek or Script.Armenian).Select(l => l.Key)];

    public static TestLayout Find(string key)
    {
        return key == English.Key
            ? English
            : Others.FirstOrDefault(l => l.Key == key) ?? throw new InvalidDataException($"Unknown layout \"{key}\".");
    }

    public static KeyboardMap Map(KeyboardLayout layout)
    {
        return ScriptLayouts.MapFor(layout);
    }

    public static LayoutCandidate To(KeyboardLayout layout, string code)
    {
        return new LayoutCandidate(ScriptLayouts.ScriptOf(layout), layout, Map(layout), code, code + "-id");
    }

    public static List<LayoutCandidate> ToOnly(KeyboardLayout layout, string code)
    {
        return [To(layout, code)];
    }

    public static List<LayoutCandidate> ToEnglish => ToOnly(KeyboardLayout.En, "en");

    private static TestLayout Named(LayoutCandidate candidate)
    {
        var key = candidate.LayoutId ?? candidate.LanguageCode!;
        return new TestLayout(key, candidate with { LayoutId = key + "-id" });
    }
}
