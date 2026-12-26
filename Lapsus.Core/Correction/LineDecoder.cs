using Lapsus.Core.Layout;
using Lapsus.Core.Spelling;
using System.Text.RegularExpressions;

namespace Lapsus.Core.Correction;

// Log-odds in nats, one set for every language: fitted on FLEURS dev sentences of 12 layout sets, checked on test
// sentences of 36. NoForms: a language with no word forms installed has more words its list lacks.
internal sealed record LineWeights(
    double Forgotten, double StillForgotten, double OtherLanguage, double Slip, double SlipCost, double Unlisted,
    double Letters, double Listed, double Name, double Make, double MakeAgreed, double Offer,
    double NoForms, double Form, double Marks, double AtStart, double Press, double PressListed, double Stop, double RareMark, double NoMarks, double PressSlip, double PressLikelySlip, double PressSwitched, double AloneListed, double AloneUnlisted, double MarkForLetter)
{
    public static readonly LineWeights Fitted = new(-2.75, -0.1, -3, -0.8, 3.6, -4.7, 1.6, -11.4, 2.2, 2.25, 1.3, 0.85, 5, 3, 0.8, -1, 0.7, 2, -2, -4, -1, 8, 2, 8, -0.7, -2.5, -0.7);
}

// Reads the word just typed as the likeliest of: which language the line goes on in, whether the layout was
// forgotten, which word was meant, and how likely its keys slip into what was typed.
internal sealed partial class LineDecoder(SpellChecker spell, LineWeights weights)
{
    private const int MaxFixes = 8;

    private const int MinLettersToFix = 3;

    private const int LettersMeantAsTyped = 4;

    // Nats: a listed word this common was meant as typed; the lists' tails are full of junk.
    private const double CommonAsTyped = -12;

    private const double CommonShortAsTyped = -8.5;

    private const int WordsThatSettleTheLine = 4;

    private const double MaxLikelySlipCost = 0.55;

    private const double CommonEnoughToBeSlippedOn = -11.5;

    // A word too short to say anything of its own follows only a language the line may already be in.
    private const double MinShareToPullAShortWord = 0.1;

    private const double MinRatioToOfferTheLinesOwn = 0.05;

    // How many sightings the word's own frequency is worth against the pairs this user writes.
    private const double PairWeight = 5;

    private const string Marks = ".,!?;:()\"'«»…։،؛؟·";

    private sealed record Tongue(string Code, Script Script, KeyboardMap Map, KeyboardLayout? Target, string? LayoutId);

    private readonly record struct Meant(string Text, string Word, int Tongue, bool Forgotten, double Weight, bool SameScript = false, bool Known = false, bool Fixed = false);

    public PhraseCorrection? Decode(
        string typed, LayoutSource active, IReadOnlyList<LayoutSource> installed,
        IReadOnlyList<LayoutCandidate> candidates, in CorrectionHints hints,
        Func<PhraseCorrection> rules)
    {
        if (hints.Before is null || TonguesOf(active, installed, candidates) is not { } tongues ||
            Scripts.Dominant(typed) is { } script && script != active.Script ||
            typed.Any(ch => char.IsWhiteSpace(ch) || (char.IsDigit(ch) && !IsLetterKey(ch, active.Map, tongues))) || typed.Skip(1).Any(ch => char.IsUpper(ch) && !IsShiftedLetter(ch, tongues)))
            return null;

        var own = tongues.FindIndex(t => ReferenceEquals(t.Map, active.Map));
        if (own < 0 || Split(typed).Word.Contains('\''))
            return null;

        // [language, layout forgotten]: how likely the line stands there after the words so far.
        var line = new double[tongues.Count, 2];
        for (var t = 0; t < tongues.Count; t++)
            line[t, 0] = 1.0 / tongues.Count;

        Script? lastLayout = null;
        string? previous = null;
        foreach (var before in hints.Before.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var word = Split(before).Word;
            if (word.Length == 0 || Scripts.Dominant(word) is not { } layout ||
                tongues.FindIndex(t => t.Script == layout) is var from && from < 0)
                continue;

            var next = new double[tongues.Count, 2];
            foreach (var meant in Readings(word, from, tongues, fixes: false, crossings: true, typedNow: false))
                next[meant.Tongue, meant.Forgotten ? 1 : 0] += meant.Weight * Arrive(line, meant, lastLayout == layout, lastLayout is null);

            previous = word;
            if (!Normalise(next))
                continue;

            line = next;
            lastLayout = layout;
        }

        if (lastLayout is null && !string.IsNullOrWhiteSpace(hints.Before))
            return null;

        // The line crossed, yet the layout stayed: what was forgotten still is.
        if (hints.LineDirection is { } direction && direction != active.Script)
        {
            for (var t = 0; t < tongues.Count; t++)
                (line[t, 0], line[t, 1]) = tongues[t].Script == direction ? (0, line[t, 0] + line[t, 1]) : (line[t, 0], line[t, 1]);
            lastLayout = active.Script;
        }

        var sums = new Dictionary<string, (double Weight, double Best, int Tongue, bool Forgotten)>(StringComparer.Ordinal);
        var total = 0.0;
        foreach (var meant in Readings(typed, own, tongues, fixes: !hints.KeysOnly, crossings: !hints.TypoOnly, typedNow: true, hints.Pairs, previous))
        {
            var weight = meant.Weight * Arrive(line, meant, lastLayout == active.Script, lastLayout is null);
            total += weight;
            var seen = sums.GetValueOrDefault(meant.Text);
            sums[meant.Text] = (seen.Weight + weight, Math.Max(seen.Best, weight),
                weight > seen.Best ? meant.Tongue : seen.Tongue, weight > seen.Best ? meant.Forgotten : seen.Forgotten);
        }

        if (total <= 0)
            return null;

        bool GoesOn(int tongue) => line[tongue, 0] + line[tongue, 1] >= MinShareToPullAShortWord;

        var (text, best) = sums.MaxBy(s => s.Value.Weight);
        var asTyped = sums.TryGetValue(typed, out var stands) ? stands.Weight : 0;
        if (text == typed || LogOdds(best.Weight, asTyped) < weights.Offer || (hints.OnlyByLine && !GoesOn(best.Tongue)))
        {
            if (IsListed(Split(typed).Word, tongues, own))
                return new PhraseCorrection(typed, typed, false, null, Settled: [new TextSpan(0, typed.Length)]);

            // An unlisted word the rules would still change: a name or a slip, so ask.
            return !hints.OnlyByLine && rules() is { Changed: true } ruled
                ? ruled with { Doubtful = true }
                : new PhraseCorrection(typed, typed, false, null);
        }

        var (into, switches) = (tongues[best.Tongue], best.Forgotten);
        var odds = LogOdds(best.Weight, total - best.Weight);
        var sure = odds >= weights.Make || (odds >= weights.MakeAgreed && rules().Corrected == text);
        // A layout switched since the word before was switched on purpose: "c" may well be c.
        if (hints.OnlyByLine && lastLayout != active.Script)
            sure = false;

        if (!sure && !GoesOn(best.Tongue))
        {
            var (ownText, ownBest) = sums.Where(s => s.Key != typed && GoesOn(s.Value.Tongue))
                .OrderByDescending(s => s.Value.Weight).FirstOrDefault();
            if (ownText is not null && ownBest.Weight >= MinRatioToOfferTheLinesOwn * best.Weight)
                (text, into, switches) = (ownText, tongues[ownBest.Tongue], ownBest.Forgotten);
        }

        return new PhraseCorrection(typed, text, true, switches ? into.Target : null, switches ? into.LayoutId : null,
            Doubtful: !sure, Odds: odds);
    }

    // The line the hotkey was pressed on: every word is read by those before it and after it. A chunk that is no
    // plain word keeps what the rules made of it.
    public PhraseCorrection DecodeLine(
        string text, LayoutSource active, IReadOnlyList<LayoutSource> installed,
        IReadOnlyList<LayoutCandidate> candidates, PhraseCorrection ruled, Func<string, bool> isException)
    {
        var chunks = Whitespace().Split(text);
        var read = Whitespace().Split(ruled.Corrected);
        if (chunks.Length != read.Length || TonguesOf(active, installed, candidates) is not { } tongues)
            return ruled;

        var own = tongues.FindIndex(t => ReferenceEquals(t.Map, active.Map));
        var words = new List<(int At, List<Meant> Readings, bool SameLayout)>();
        Script? lastLayout = null;
        for (var i = 0; i < chunks.Length; i++)
        {
            var typed = chunks[i];
            if (Scripts.Dominant(typed) is not { } layout || isException(typed) || Apostrophe().IsMatch(typed) ||
                typed.Skip(1).Any(ch => char.IsUpper(ch) && !IsShiftedLetter(ch, tongues)) || typed.Any(ch => char.IsDigit(ch) && !IsLetterKey(ch, active.Map, tongues)))
                continue;

            var from = own >= 0 && tongues[own].Script == layout ? own : tongues.FindIndex(t => t.Script == layout);
            if (from < 0)
                continue;

            var readings = Readings(typed, from, tongues, fixes: true, crossings: true, typedNow: true).ToList();
            // "SabaT-kviras" reads as a word nowhere, so it says nothing of the line.
            if (readings.Sum(m => m.Weight) <= 0 || readings.TrueForAll(m => m.Word == typed && typed.Contains('-')))
                continue;

            words.Add((i, readings, lastLayout == layout));
            lastLayout = layout;
        }

        if (words.Count == 0)
            return ruled;

        // after[w]: how likely the words past w are, from each state the line may stand in at w.
        var after = new double[words.Count][,];
        for (var w = words.Count - 1; w >= 0; w--)
        {
            after[w] = new double[tongues.Count, 2];
            for (var t = 0; t < tongues.Count; t++)
                for (var f = 0; f < 2; f++)
                {
                    if (w == words.Count - 1)
                    {
                        after[w][t, f] = 1;
                        continue;
                    }

                    var state = new double[tongues.Count, 2];
                    state[t, f] = 1;
                    foreach (var meant in words[w + 1].Readings)
                        after[w][t, f] += meant.Weight * Arrive(state, meant, words[w + 1].SameLayout, false) *
                                          after[w + 1][meant.Tongue, meant.Forgotten ? 1 : 0];
                }
            Normalise(after[w]);
        }

        var line = new double[tongues.Count, 2];
        for (var t = 0; t < tongues.Count; t++)
            line[t, 0] = 1.0 / tongues.Count;

        // One word with no line to tell: an unknown one is sooner a slip than a forgotten layout.
        double? alone = words.Count > 1 ? null
            : words[0].Readings.Exists(m => m is { Forgotten: false, Known: true, Fixed: false } && m.Text == chunks[words[0].At])
                ? weights.AloneListed : weights.AloneUnlisted;
        Meant last = default;
        Tongue? into = null;
        var crossedInto = new Tongue?[chunks.Length];
        var crossings = 0;
        for (var w = 0; w < words.Count; w++)
        {
            var (at, readings, sameLayout) = words[w];
            var next = new double[tongues.Count, 2];
            var sums = new Dictionary<string, (double Weight, double Best, Meant Meant)>(StringComparer.Ordinal);
            foreach (var meant in readings)
            {
                var weight = meant.Weight * Arrive(line, meant, sameLayout, w == 0, alone);
                next[meant.Tongue, meant.Forgotten ? 1 : 0] += weight;
                weight *= after[w][meant.Tongue, meant.Forgotten ? 1 : 0];
                var seen = sums.GetValueOrDefault(meant.Text);
                sums[meant.Text] = (seen.Weight + weight, Math.Max(seen.Best, weight), weight > seen.Best ? meant : seen.Meant);
            }

            if (Normalise(next))
                line = next;

            var (best, found) = sums.MaxBy(s => s.Value.Weight);
            bool? beforeCrossed = w > 0 && sameLayout ? crossedInto[words[w - 1].At] is not null : null;
            bool? afterCrossed = w + 1 < words.Count && words[w + 1].SameLayout ? read[words[w + 1].At] != chunks[words[w + 1].At] : null;
            var besideCrossed = words.Count >= WordsThatSettleTheLine &&
                                (beforeCrossed ?? afterCrossed) is true && (afterCrossed ?? beforeCrossed) is true;
            var switchedTo = words.Count > 1 && !sameLayout && (w + 1 == words.Count || !words[w + 1].SameLayout);
            var stands = sums.TryGetValue(chunks[at], out var asTyped) &&
                         LogOdds(found.Weight, asTyped.Weight) < OddsToChange(asTyped.Meant);

            double OddsToChange(in Meant typed)
            {
                if (typed.Word is { Length: > 0 and < MinLettersToFix } && besideCrossed)
                    return 0;

                if (switchedTo && typed.Word is { Length: >= LettersMeantAsTyped } && Scripts.Dominant(read[at]) == Scripts.Dominant(chunks[at]))
                    return weights.PressSwitched;

                if (typed.Word is { } word && (word.Length >= MinLettersToFix
                        ? IsListed(word, tongues, typed.Tongue) : IsCommon(word, tongues, typed.Tongue, CommonShortAsTyped)))
                    return weights.PressListed;

                return weights.Press;
            }

            if (stands && !asTyped.Meant.Known && readings.Find(m => m.Text == read[at] && m is { Forgotten: true, Known: true }) is { Known: true } crossed)
                (stands, best, found.Meant) = (false, crossed.Text, crossed);
            last = stands ? asTyped.Meant : found.Meant;
            // Never against the rules: a crossing into a word no list has; a respelled word where they need no slip, or
            // whose neighbours were both typed on another layout, for that one was switched to on purpose.
            var likelySlip = !stands && last.Forgotten && crossings > 0 &&
                             readings.Find(m => m.Tongue == found.Meant.Tongue && m is { Forgotten: true, Fixed: false }) is { Text: not null } plain &&
                             IsLikelySlip(plain, last, tongues);
            // A lone word has no line to argue with the rules.
            var ruledAsKeys = !stands && readings.Find(m => m.Text == read[at] && m is { Forgotten: true, Fixed: false }) is { Text: not null } asKeys &&
                              (words.Count == 1 || LogOdds(found.Weight, sums[read[at]].Weight) <
                                  (IsLikelySlip(asKeys, found.Meant, tongues) ? weights.PressLikelySlip : weights.PressSlip));
            // In an abjad nearly any string of letters is a slip away from some word.
            var guessed = !likelySlip && (Scripts.IsAbjad(tongues[last.Tongue].Script) ||
                          (Scripts.Dominant(chunks[at]) is { } typedIn && Scripts.IsAbjad(typedIn)));
            if (stands || (last.Known && !(last.Fixed && (switchedTo || ruledAsKeys || guessed))))
                read[at] = !stands ? best : ReadsNoSuchWord(read[at]) && !asTyped.Meant.Known ? read[at] : chunks[at];
            if (read[at] == best && last.Forgotten)
                (into, crossings, crossedInto[at]) = (tongues[last.Tongue], crossings + 1, tongues[last.Tongue]);
        }

        RetypeNumbers(chunks, read, [.. words.Select(w => w.At)], crossedInto, active);

        var corrected = string.Concat(read);
        if (corrected == text || corrected == ruled.Corrected)
            return ruled;

        var end = words[^1].At;
        if (read[end] != chunks[end] && read[end] != last.Text)
            return ruled with { Corrected = corrected, Changed = true };

        // The layout goes with most of the line, so a term at its end does not keep the forgotten one.
        if (!last.Forgotten && crossings * 2 <= words.Count)
            into = null;
        return ruled with { Corrected = corrected, Changed = true, TargetLayout = into?.Target, TargetLayoutId = into?.LayoutId };
    }

    // "10^30?" among words of a forgotten layout is "10:30,".
    private static void RetypeNumbers(
        string[] chunks, string[] read, IReadOnlyList<int> words, Tongue?[] crossedInto, LayoutSource active)
    {
        for (var i = 0; i < chunks.Length; i++)
        {
            if (read[i] != chunks[i] || !chunks[i].Any(char.IsDigit) || chunks[i].Any(char.IsLetter))
                continue;

            var before = words.LastOrDefault(at => at < i, -1);
            var after = words.FirstOrDefault(at => at > i, -1);
            var tongue = crossedInto[before >= 0 ? before : after];
            if (tongue is null || (after >= 0 && crossedInto[after] != tongue))
                continue;

            var retyped = LayoutTranscoder.Transcode(chunks[i], active.Map, tongue.Map);
            if (!retyped.Any(char.IsLetter))
                read[i] = retyped;
        }
    }

    // "don't", and the "'s" subtitles cut off a word.
    [GeneratedRegex(@"\p{L}'\p{L}|^'(s|m|d|t|re|ve|ll)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Apostrophe();

    [GeneratedRegex(@"(\s+)")]
    private static partial Regex Whitespace();

    private static bool ReadsNoSuchWord(string ruled)
    {
        return ruled.Any(ch => ch is '\'' or '-');
    }

    private bool IsLikelySlip(in Meant keys, in Meant fix, List<Tongue> tongues)
    {
        return keys.Tongue == fix.Tongue && keys.Text.Length - keys.Word.Length == fix.Text.Length - fix.Word.Length &&
               SlipCost(keys.Word, fix.Word, tongues[fix.Tongue].Map) <= MaxLikelySlipCost &&
               Known(fix.Word, tongues[fix.Tongue]) >= CommonEnoughToBeSlippedOn;
    }

    private static double LogOdds(double weight, double against)
    {
        return Math.Log(weight / Math.Max(against, double.Epsilon));
    }

    private List<Tongue>? TonguesOf(
        LayoutSource active, IReadOnlyList<LayoutSource> installed, IReadOnlyList<LayoutCandidate> candidates)
    {
        var tongues = new List<Tongue>();
        if (active is { Script: { } script, LanguageCode: { } code })
            tongues.Add(new Tongue(code, script, active.Map, null, active.LayoutId));
        foreach (var other in candidates)
            if (other.LanguageCode is { } language && !tongues.Exists(t => t.Code == language))
                tongues.Add(new Tongue(language, other.ScoringScript, other.Map, other.Target, other.LayoutId));

        return tongues.Count > 0 && tongues.TrueForAll(t => spell.HasFullListOf(t.Code)) &&
               installed.All(l => l.LanguageCode is { } language && tongues.Exists(t => t.Code == language))
            ? tongues
            : null;
    }

    private double Arrive(double[,] line, in Meant meant, bool sameLayout, bool atStart, double? alone = null)
    {
        var tongues = line.GetLength(0);
        var other = Math.Exp(weights.OtherLanguage);
        var sum = 0.0;
        for (var from = 0; from < tongues; from++)
            for (var forgotten = 0; forgotten < 2; forgotten++)
            {
                var goesOn = from == meant.Tongue;
                var forgets = Math.Exp(goesOn && sameLayout && !meant.SameScript
                    ? forgotten == 1 ? weights.StillForgotten : 2 * weights.Forgotten
                    : alone is { } start ? start : atStart ? weights.AtStart : weights.Forgotten);
                sum += line[from, forgotten] * (goesOn ? 1 - other : other / Math.Max(1, tongues - 1)) *
                       (meant.Forgotten ? forgets : 1 - forgets);
            }

        return sum;
    }

    private IEnumerable<Meant> Readings(
        string typed, int from, List<Tongue> tongues, bool fixes, bool crossings, bool typedNow, WordPairs? pairs = null, string? previous = null)
    {
        var asTyped = false;
        var listedAsTyped = fixes && IsListed(Split(typed).Word, tongues, from);
        var meantAsTyped = listedAsTyped && IsCommon(Split(typed).Word, tongues, from, CommonAsTyped);
        for (var t = 0; t < tongues.Count; t++)
        {
            var tongue = tongues[t];
            var sameScript = tongue.Script == tongues[from].Script;
            IEnumerable<(string Keys, bool Forgotten)> read = sameScript ? [(typed, false)] : [];
            if (crossings && (!sameScript || (typedNow && !ReferenceEquals(tongue.Map, tongues[from].Map))))
                read = read.Concat(Transcoded(typed, tongues[from].Map, tongue.Map).Where(k => k != typed).Select(k => (k, true)));

            var (longerIsWord, longerIsListed) = (false, false);
            foreach (var (keys, forgotten) in read)
            {
                var (lead, word, trail) = Split(keys);
                if (word.Length == 0 || !word.All(ch => ch == '\'' || Scripts.Of(ch) == tongue.Script) ||
                    lead.Concat(trail).Any(ch => !Marks.Contains(ch)))
                    continue;

                asTyped |= !forgotten;
                var listed = Known(word, tongue);
                // "ndj." is "твою": the mark is the letter that makes it a word.
                if (forgotten && listed is null && longerIsListed)
                    continue;

                // A comma ends a word more rarely than its key writes the letter it shares, "ת".
                var markForLetter = longerIsWord && trail.Length > 0 ? weights.MarkForLetter : 0;
                longerIsWord |= forgotten && lead.Length + trail.Length == 0;
                longerIsListed |= forgotten && listed is not null;
                // The list's texts are not this user's: a word it has is never rarer than the floor when typed as it is.
                var name = char.IsUpper(word[0]) ? weights.Name : 0;
                var weight = listed is { } known
                    ? forgotten ? known : Math.Max(known, weights.Listed + name)
                    : Unlisted(word, tongue) + name + (spell.HasLexicon(tongue.Code) ? 0 : weights.NoForms);
                var marks = Math.Exp(lead.Concat(trail).Sum(ch => ch is '.' or ',' or '։' or '،' ? weights.Stop : weights.RareMark) + markForLetter);
                yield return new Meant(keys, word, t, forgotten, marks * Paired(word, weight), sameScript, listed is not null);

                // "etre" and "sie" are on the lists too: careless subtitles.
                var marked = fixes && word.Length >= MinLettersToFix ? spell.WithMarks(word, tongue.Code) : null;
                if (marked is not null && Known(marked, tongue) is { } meantMarks)
                    yield return new Meant(lead + marked + trail, marked, t, forgotten, marks * Paired(marked, meantMarks) *
                        Math.Exp(weights.NoMarks), sameScript, true);

                if (!fixes || listed is not null || (forgotten ? meantAsTyped : listedAsTyped) || word.Length < MinLettersToFix ||
                    word.Contains('\'') || tongue.Script == Script.Hangul)
                    continue;

                foreach (var fix in spell.QuickFixes(word, tongue.Code, tongue.Map, MaxFixes))
                    if (fix != marked && Known(fix, tongue) is { } likely)
                        yield return new Meant(lead + fix + trail, fix, t, forgotten, marks * Paired(fix, likely) *
                            Math.Exp(weights.Slip - weights.SlipCost * SlipCost(word, fix, tongue.Map)), sameScript, true, true);
            }
        }

        // "sch;n" is no word of any layout as it stands, yet it may be meant.
        if (!asTyped)
            yield return new Meant(typed, typed, from, false,
                Math.Exp(weights.Unlisted + weights.Letters * (typed.Length + 1) * NonWord));

        double Paired(string word, double weight)
        {
            var likely = Math.Exp(weight);
            return pairs is null || previous is null || pairs.After(previous) is not (> 0 and var all)
                ? likely
                : (pairs.CountOf(previous, word) + PairWeight * likely) / (all + PairWeight);
        }
    }

    private const double NoModel = -2;

    private const double NonWord = -1.3;

    private double Unlisted(string word, Tongue tongue)
    {
        return weights.Unlisted + weights.Letters * (word.Length + 1) *
            (spell.NgramsOf(tongue.Code)?.AverageLogProb(word.ToLowerInvariant()) ?? NoModel);
    }

    private double? Known(string word, Tongue tongue)
    {
        return spell.LogProbability(word, tongue.Code, out var counted) is { } known
            ? counted ? known : Math.Min(known, Unlisted(word, tongue) + weights.Form)
            : null;
    }

    private double SlipCost(string typed, string meant, KeyboardMap map)
    {
        return WordReader.DifferOnlyByMarks(typed, meant, Script.Latin) ? weights.Marks : TypoCost.Between(typed, meant, map);
    }

    // Georgian and Korean keep other letters under Shift: "diliT" is "დილით", no odd capital.
    private static bool IsShiftedLetter(char capital, List<Tongue> tongues)
    {
        return tongues.Exists(on => on.Map.TryGetKey(capital, out var slot, out var shift) &&
                                    tongues.Exists(t => t.Map.CharAtSlot(slot, shift) is var shifted && char.IsLetter(shifted) &&
                                                        t.Map.CharAtSlot(slot) is var plain && char.IsLetter(plain) &&
                                                        char.ToLowerInvariant(shifted) != char.ToLowerInvariant(plain)));
    }

    private static bool IsLetterKey(char digit, KeyboardMap active, List<Tongue> tongues)
    {
        return active.TryGetSlot(digit, out var slot) && tongues.Exists(t => char.IsLetter(t.Map.CharAtSlot(slot)));
    }

    // A mark at the end may be the mark itself or a letter of the layout meant ("," is б).
    private static IEnumerable<string> Transcoded(string typed, KeyboardMap from, KeyboardMap to)
    {
        var read = new List<string>();
        for (var end = typed.Length; end == typed.Length || (end > 0 && typed[end] is '.' or ',' or '!' or '?'); end--)
        {
            read.Add(LayoutTranscoder.Transcode(typed[..end], from, to) + typed[end..]);
            // "لا" is one key or two: "back" and "night" both hold it.
            read.Add(LayoutTranscoder.TranscodeLigaturesAsKeys(typed[..end], from, to) + typed[end..]);
        }

        return read.Distinct();
    }

    private bool IsListed(string word, List<Tongue> tongues, int own)
    {
        return word.Length > 0 && tongues.Exists(t => t.Script == tongues[own].Script && spell.LogProbability(word, t.Code, out _) is not null);
    }

    private bool IsCommon(string word, List<Tongue> tongues, int own, double atLeast)
    {
        return tongues.Exists(t => t.Script == tongues[own].Script && Known(word, t) >= atLeast);
    }

    private static bool Normalise(double[,] line)
    {
        var sum = line.Cast<double>().Sum();
        if (sum <= 0)
            return false;

        for (var t = 0; t < line.GetLength(0); t++)
            (line[t, 0], line[t, 1]) = (line[t, 0] / sum, line[t, 1] / sum);
        return true;
    }

    private static (string Lead, string Word, string Trail) Split(string text)
    {
        var start = 0;
        var end = text.Length;
        while (start < end && !char.IsLetter(text[start])) start++;
        while (end > start && !char.IsLetter(text[end - 1])) end--;
        return (text[..start], text[start..end], text[end..]);
    }
}
