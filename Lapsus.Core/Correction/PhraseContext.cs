using Lapsus.Core.Layout;
using static Lapsus.Core.Correction.LineEvidence;

namespace Lapsus.Core.Correction;

internal sealed class PhraseContext(
    WordScorer scorer,
    PhraseContext.ReadInScript readInScript,
    PhraseContext.FixInOwnScript? fixInOwnScript = null,
    Script? hint = null,
    bool keysOnly = false)
{
    internal delegate ScoredWord? ReadInScript(string token, WordSource source, Script script);

    internal delegate ScoredWord? FixInOwnScript(in TokenReading token);

    private const int MinPulledLettersBesideAnchors = 3;

    private const double MinNaturalnessOfATypo = 0.5;

    private readonly LineEvidence _line = new(scorer, readInScript, hint);

    private List<TokenReading> Tokens => _line.Tokens;

    // The word just typed after others: a guess at a word of another language yields to the one it follows.
    public int? TypedAfter { get; set; }

    public void Add(in TokenReading token)
    {
        Tokens.Add(token);
    }

    public IReadOnlyList<TokenReading> Revise()
    {
        // Fix typos and revert islands before Direction, so neither can set it.
        List<(int Index, ScoredWord Fix)>? typos = null;
        for (var i = 0; i < Tokens.Count; i++)
            if (IsTypoLeavingItsOwnLine(i) is { } fix)
                (typos ??= []).Add((i, fix));

        if (typos is not null)
            foreach (var (i, fix) in typos)
                Tokens[i] = keysOnly
                    ? Tokens[i].Reverted()
                    : Tokens[i] with { Chosen = fix, ChosenScript = Tokens[i].Source.Script };

        for (var i = 0; i < Tokens.Count; i++)
        {
            if (IsTermAmongAnotherLanguage(i))
                Tokens[i] = Tokens[i].Reverted();
            else if (SameScriptLayoutInstead(i) is { } sibling)
                Tokens[i] = Tokens[i] with { Chosen = sibling, ChosenScript = Tokens[i].Source.Script };
        }

        List<int>? islands = null;
        for (var i = 0; i < Tokens.Count; i++)
            if (IsUncorroboratedIsland(i))
                (islands ??= []).Add(i);

        if (islands is not null)
            foreach (var i in islands)
                Tokens[i] = Tokens[i].Reverted();

        List<int>? guesses = null;
        for (var i = 0; i < Tokens.Count; i++)
            if (IsFarFetchedCrossing(i))
                (guesses ??= []).Add(i);

        if (guesses is not null)
            foreach (var i in guesses)
                Tokens[i] = Tokens[i].Reverted();

        var direction = _line.Direction();
        if (direction is { } settled)
        {
            for (var i = 0; i < Tokens.Count; i++)
            {
                if (PullsIn(i, settled) is { } pulled)
                    Tokens[i] = Tokens[i] with { Chosen = pulled, ChosenScript = settled };
                else if (KeysAsTheyStand(Tokens[i], settled) is { } plain)
                    Tokens[i] = Tokens[i] with { Chosen = plain, ChosenScript = settled };
            }
        }

        if ((_line.CrossedScript() ?? direction) is { } mixed)
            FollowNeighbours(mixed, direction == mixed);
        else if (_line.HeldScript() is { } held)
            FollowNeighbours(held, false, listedOnly: true);

        FollowRuns();
        FollowIntoUnlistedScripts();

        return Tokens;
    }

    // A word both languages have, after a line in the other one: far commoner there, it crosses; about as common, it is
    // only offered (true); otherwise, or written as a name, it stays.
    public bool WeighTwin(int index)
    {
        var token = Tokens[index];
        if (index != Tokens.Count - 1 || !token.IsWord || token.IsException || !WordScorer.IsDictionaryHit(token.Baseline) ||
            _line.SideOf(index, -1) is not { } into || into == token.Source.Script || _line.Anchors(into) < Quorum ||
            _line.IsBlindTo(token, into) || readInScript(token.Typed, token.Source, into) is not { Edits: 0 } twin ||
            !WordScorer.IsDictionaryHit(twin.Score))
            return false;

        var lead = scorer.FrequencyOf(twin.Text, into) - token.BaselineFrequency;
        var stays = char.IsUpper(token.Typed[0]) || lead <= -MinFrequencyLeadWithoutANeighbour;
        Tokens[index] = stays ? token.Reverted() : token with { Chosen = twin, ChosenScript = into };
        return !stays && lead < MinFrequencyLeadWithoutANeighbour;
    }

    // With no list for the script the line crossed into, nothing can vouch for "мир", so "ghbdtn vbh" would
    // stop at "привет vbh". A word its own list does not know either goes with the crossing, key for key.
    private void FollowIntoUnlistedScripts()
    {
        ScoredWord? crossing = null;
        foreach (var token in Tokens)
        {
            if (!token.IsWord || !token.Chosen.Changed || token.Edits != 0 || token.ChosenScript is not { } script ||
                script == token.Source.Script || scorer.HasFullDictionaryFor(script))
                continue;

            // Two layouts crossed into: no single answer to follow.
            if (crossing is { } seen && seen.TargetLayoutId != token.Chosen.TargetLayoutId)
                return;
            crossing = token.Chosen;
        }

        if (crossing is not { } into)
            return;

        for (var i = 0; i < Tokens.Count; i++)
        {
            var token = Tokens[i];
            if (!token.IsWord || token.Chosen.Changed || token.IsException ||
                !scorer.HasFullDictionaryFor(token.Source.Script) || WordScorer.IsDictionaryHit(token.Baseline))
                continue;

            foreach (var candidate in token.Source.Candidates)
            {
                if (candidate.LayoutId != into.TargetLayoutId || candidate.Target != into.Target)
                    continue;

                var text = LayoutTranscoder.Transcode(token.Typed, token.Source.Map, candidate.Map);
                if (text != token.Typed)
                    Tokens[i] = token with
                    {
                        Chosen = new ScoredWord(text, candidate.Target, candidate.LayoutId, token.Baseline, true),
                        ChosenScript = candidate.ScoringScript
                    };
                break;
            }
        }
    }

    private void FollowRuns()
    {
        bool moved;
        do
        {
            moved = false;
            for (var i = 0; i < Tokens.Count; i++)
            {
                if (FollowsItsRun(i) is not { } follow)
                    continue;

                Tokens[i] = Tokens[i] with { Chosen = follow.Pulled, ChosenScript = follow.Into };
                moved = true;
            }
        } while (moved);
    }

    private (ScoredWord Pulled, Script Into)? FollowsItsRun(int index)
    {
        if (!_line.IsShortAndUnmoved(index))
            return null;

        var token = Tokens[index];
        var letterless = WordScanner.TrimToLetters(token.Typed, token.Source.Script).Length == 0;
        if (!letterless && (token.BaselineFrequency <= 0 || !_line.StandsAlone(index)))
            return null;

        var left = _line.WordBeside(index, -1);
        var right = _line.WordBeside(index, 1);
        var fromLeft = _line.CrossedOnTheSameKeys(left, token);
        var fromRight = _line.CrossedOnTheSameKeys(right, token);
        if (fromLeft is not null && fromRight is not null && fromLeft != fromRight)
            return null;

        if ((fromLeft ?? fromRight) is not { } into)
            return letterless ? LetterlessBesideItsLanguage(index, left, right) : OnlyShortWordsBeside(index);

        var reading = letterless ? ReadLetterless(token, into) : readInScript(token.Typed, token.Source, into);
        if (_line.IsBlindTo(token, into) || reading is not { } pulled || !WordScorer.IsDictionaryHit(pulled.Score))
            return null;

        var lead = scorer.FrequencyOf(pulled.Text, into) - token.BaselineFrequency;
        if (lead < 0)
            return null;

        var seam = _line.IsOwnWordBeside(left, token, into) || _line.IsOwnWordBeside(right, token, into);
        return seam && lead < MinFrequencyLeadWithoutANeighbour ? null : (pulled, into);
    }

    private (ScoredWord Pulled, Script Into)? LetterlessBesideItsLanguage(int index, int? left, int? right)
    {
        var token = Tokens[index];
        if ((_line.NativeScriptOf(left) ?? _line.NativeScriptOf(right)) is not { } into || into == token.Source.Script ||
            ReadLetterless(token, into) is not { } pulled)
            return null;

        return (pulled, into);
    }

    private ScoredWord? ReadLetterless(in TokenReading token, Script into)
    {
        if (readInScript(token.Typed, token.Source, into) is { } whole && WordScorer.IsDictionaryHit(whole.Score))
            return whole;

        var core = token.Typed.TrimEnd('.', ',', '!', '?');
        if (core.Length == 0 || core.Length == token.Typed.Length ||
            readInScript(core, token.Source, into) is not { } pulled || !WordScorer.IsDictionaryHit(pulled.Score))
            return null;

        return pulled with { Text = pulled.Text + token.Typed[core.Length..] };
    }

    private (ScoredWord Pulled, Script Into)? OnlyShortWordsBeside(int index)
    {
        var token = Tokens[index];
        var first = index;
        while (_line.WordBeside(first, -1) is { } before && Tokens[before].Source.Script == token.Source.Script)
            first = before;

        var last = index;
        while (_line.WordBeside(last, 1) is { } after && Tokens[after].Source.Script == token.Source.Script)
            last = after;

        var run = 0;
        for (var i = first; i <= last; i++)
        {
            if (!Tokens[i].IsWord)
                continue;

            if (!_line.IsShortAndUnmoved(i))
                return null;
            run++;
        }

        if (run < Quorum || _line.Anchors(token.Source.Script) > 0)
            return null;

        if ((_line.NativeScriptOf(_line.WordBeside(first, -1)) ?? _line.NativeScriptOf(_line.WordBeside(last, 1))) is not { } into ||
            into == token.Source.Script || _line.IsBlindTo(token, into))
            return null;

        if (readInScript(token.Typed, token.Source, into) is not { } pulled || !WordScorer.IsDictionaryHit(pulled.Score))
            return null;

        return scorer.FrequencyOf(pulled.Text, into) - token.BaselineFrequency >= MinFrequencyLeadWithoutANeighbour
            ? (pulled, into)
            : null;
    }

    private ScoredWord? IsTypoLeavingItsOwnLine(int index)
    {
        if (fixInOwnScript is null)
            return null;

        var token = Tokens[index];
        if (!token.IsWord || !token.Chosen.Changed || token.ChosenScript is not { } into ||
            into == token.Source.Script)
            return null;

        var anchors = 0;
        for (var i = 0; i < Tokens.Count; i++)
        {
            if (i == index)
                continue;

            var other = Tokens[i];
            if (!other.IsWord)
                continue;

            if (LineEvidence.Crossed(other) && other.ChosenScript == into)
                return null;

            if (LineEvidence.IsNativeWord(other, into))
                return null;

            if (!other.Chosen.Changed && other.Source.Script == token.Source.Script &&
                WordScorer.IsDictionaryHit(other.Baseline) &&
                WordScanner.TrimToLetters(other.Typed, other.Source.Script).Length >= MinAnchorLetters)
                anchors++;
        }

        if (anchors < Quorum && (index != TypedAfter || token.Edits == 0 || _line.SideOf(index, -1) != token.Source.Script))
            return null;

        if (fixInOwnScript(token) is not { } fix)
            return null;

        var typedLetters = WordScanner.TrimToLetters(token.Typed, token.Source.Script).Length;
        var fixedLetters = WordScanner.TrimToLetters(fix.Text, token.Source.Script).Length;
        if (token.Edits == 0 &&
            fixedLetters < typedLetters &&
            scorer.NaturalnessOf(token.Typed, token.Source.Script, token.Source.LanguageCode) < MinNaturalnessOfATypo &&
            scorer.FrequencyOf(token.Chosen.Text, into) > scorer.FrequencyOf(fix.Text, token.Source.Script))
            return null;

        return fix;
    }

    private bool IsTermAmongAnotherLanguage(int index)
    {
        var token = Tokens[index];
        if (!token.IsWord || !token.Chosen.Changed || token.Edits == 0 || token.ChosenScript != token.Source.Script)
            return false;

        var others = 0;
        for (var i = 0; i < Tokens.Count; i++)
        {
            var other = Tokens[i];
            if (i == index || !other.IsWord)
                continue;

            if (other.Source.Script == token.Source.Script && other.ChosenScript == token.Source.Script)
                return false;

            if (other.Source.Script != token.Source.Script && LineEvidence.IsNativeWord(other, other.Source.Script))
                others++;
        }

        return others >= Quorum;
    }

    private ScoredWord? SameScriptLayoutInstead(int index)
    {
        var token = Tokens[index];
        if (!token.IsWord || !token.Chosen.Changed || token.ChosenScript is not { } into || into == token.Source.Script ||
            !WordScorer.IsDictionaryHit(scorer.Score(token.Chosen.Text, into)))
            return null;

        var own = 0;
        for (var i = 0; i < Tokens.Count; i++)
        {
            if (i == index || !Tokens[i].IsWord)
                continue;

            if ((LineEvidence.Crossed(Tokens[i]) && Tokens[i].ChosenScript == into) || LineEvidence.IsNativeWord(Tokens[i], into))
                return null;

            if (LineEvidence.IsNativeWord(Tokens[i], token.Source.Script))
                own++;
        }

        if (own < Quorum)
            return null;

        ScoredWord? best = null;
        foreach (var candidate in token.Source.Candidates)
        {
            if (candidate.ScoringScript != token.Source.Script || ReferenceEquals(candidate.Map, token.Source.Map))
                continue;

            var text = LayoutTranscoder.Transcode(token.Typed, token.Source.Map, candidate.Map);
            if (text == token.Typed)
                continue;

            var score = scorer.Score(text, candidate.ScoringScript, candidate.LanguageCode);
            if (WordScorer.IsDictionaryHit(score) && (best is null || score > best.Value.Score))
                best = new ScoredWord(text, candidate.Target, candidate.LayoutId, score, true);
        }

        return best;
    }

    private bool IsFarFetchedCrossing(int index)
    {
        var token = Tokens[index];
        if (!token.IsWord || !token.Chosen.Changed || token.Edits < MinEditsToNeedANeighbour ||
            token.ChosenScript is not { } into || into == token.Source.Script)
            return false;

        var left = _line.SideOf(index, -1);
        var right = _line.SideOf(index, 1);
        return left != into && right != into && (left is not null || right is not null);
    }

    private void FollowNeighbours(Script into, bool settled, bool listedOnly = false)
    {
        bool moved;
        do
        {
            moved = false;
            for (var i = 0; i < Tokens.Count; i++)
            {
                if (listedOnly && IsKnownWithoutACount(Tokens[i]))
                    continue;

                if (FollowsNeighbours(i, into, settled || _line.CrossingsInto(into) >= Quorum) is not { } pulled)
                    continue;

                Tokens[i] = Tokens[i] with { Chosen = pulled, ChosenScript = into };
                moved = true;
            }
        } while (moved);
    }

    private static bool IsKnownWithoutACount(in TokenReading token)
    {
        return WordScorer.IsDictionaryHit(token.Baseline) && token.BaselineFrequency <= 0;
    }

    private ScoredWord? FollowsNeighbours(int index, Script into, bool settled)
    {
        var token = Tokens[index];
        if (!token.IsWord || token.Chosen.Changed || token.IsException || token.Source.Script == into ||
            _line.IsBlindTo(token, into))
            return null;

        if (readInScript(token.Typed, token.Source, into) is not { } pulled ||
            !WordScorer.IsDictionaryHit(pulled.Score))
            return null;

        var lead = scorer.FrequencyOf(pulled.Text, into) - token.BaselineFrequency;
        var left = _line.SideOf(index, -1);
        var right = _line.SideOf(index, 1);
        var isShort = WordScanner.TrimToLetters(token.Typed, token.Source.Script).Length < MinAnchorLetters;

        settled = settled || (token.BaselineFrequency > 0 && _line.StandsAlone(index) && _line.IsWrittenIn(into));

        if (isShort && settled && left is null && right is null)
            return lead >= 0 ? pulled : null;

        if (left != into && right != into)
            return !isShort && lead >= MinFrequencyLeadWithoutANeighbour ? pulled : null;

        if (isShort && (!settled || (left != right && !_line.HoldsTheLine(into, token.Source.Script))))
            return null;

        return lead >= 0 ? pulled : null;
    }

    private bool IsUncorroboratedIsland(int index)
    {
        var token = Tokens[index];
        if (!token.IsWord || !token.Chosen.Changed || token.Edits == 0)
            return false;

        if (token.ChosenScript is not { } into || into == token.Source.Script)
            return false;

        var mine = 0;
        var theirs = 0;
        var anchored = false;

        for (var i = 0; i < Tokens.Count; i++)
        {
            var other = Tokens[i];
            if (!other.IsWord)
                continue;

            if (other.Source.Script == token.Source.Script)
                mine++;
            if (other.Source.Script == into)
                theirs++;

            if (i == index)
                continue;

            if (LineEvidence.Crossed(other) && other.ChosenScript == into)
                return false;

            if (!other.Chosen.Changed && other.Source.Script == into &&
                WordScorer.IsDictionaryHit(other.Baseline))
                anchored = true;
        }

        // "<=" so an even split reverts too.
        return anchored && mine <= theirs;
    }

    private ScoredWord? KeysAsTheyStand(in TokenReading token, Script direction)
    {
        if (!token.IsWord || token.IsException || token.Edits == 0 || token.ChosenScript != direction)
            return null;

        return readInScript(token.Typed, token.Source, direction) is { Edits: 0 } plain &&
               plain.Text != token.Chosen.Text
            ? plain
            : null;
    }

    private ScoredWord? PullsIn(int index, Script direction)
    {
        var token = Tokens[index];
        var sandwiched = _line.SideOf(index, -1) == direction && _line.SideOf(index, 1) == direction;
        if (PullsInAnywhere(token, direction, sandwiched) is not { } pulled)
            return null;

        var own = token.Source.Script;
        return _line.SideOf(index, -1) == own && _line.SideOf(index, 1) == own &&
               scorer.FrequencyOf(pulled.Text, direction) - token.BaselineFrequency < MinFrequencyLeadWithoutANeighbour
            ? null
            : pulled;
    }

    private ScoredWord? PullsInAnywhere(in TokenReading token, Script direction, bool sandwiched = false)
    {
        // Excluded words read unchanged; without this the line would re-encode them.
        if (!token.IsWord || token.Chosen.Changed || token.Source.Script == direction || token.IsException)
            return null;

        if (WordScanner.TrimToLetters(token.Typed, token.Source.Script).Length < MinPulledLettersBesideAnchors &&
            _line.Anchors(token.Source.Script) is var anchors and >= Quorum && anchors > _line.CrossingsInto(direction))
            return null;

        if (_line.IsBlindTo(token, direction))
            return null;

        if (readInScript(token.Typed, token.Source, direction) is not { } pulled)
            return null;

        if (scorer.FrequencyOf(pulled.Text, direction) >= token.BaselineFrequency)
            return pulled;

        if (sandwiched && WordScorer.IsDictionaryHit(pulled.Score) &&
            scorer.FrequencyOf(pulled.Text, direction) - token.BaselineFrequency > -MinFrequencyLeadWithoutANeighbour)
            return pulled;

        // Crossings must be this line's own; a direction handed in with one word says nothing about neighbours.
        return _line.Anchors(token.Source.Script) == 0 && _line.CrossingsInto(direction) >= Quorum ? pulled : null;
    }
}
