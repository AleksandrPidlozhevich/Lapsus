using Lapsus.Core.Spelling;
using System.Text;

namespace Lapsus.Core.Correction;

// Opt-in and local only: the context a frequency list cannot give.
public sealed class WordPairs
{
    // Past this many pairs every count is halved and the ones left at zero go: old habits fade, new ones stay.
    internal const int MaxPairs = 50_000;

    // One pair typed once is no habit; a slip the user let stand must not outvote the dictionary.
    internal const int MinEvidence = 2;

    private const int MaxWordLength = 30;

    // Words left standing at a line's end, the user's own vocabulary; past this many every count is halved too.
    private const int MaxKept = 20_000;

    // Kept this often, a word is known as a short list knows its words.
    private const int MinKept = 3;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Dictionary<string, int>> _after = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _kept = new(StringComparer.Ordinal);
    private int _pairs;
    private bool _dirty;

    public void Note(string previous, string word)
    {
        if (Normalize(previous) is not { } before || Normalize(word) is not { } next)
            return;

        lock (_gate)
        {
            if (!_after.TryGetValue(before, out var followers))
                _after[before] = followers = new Dictionary<string, int>(StringComparer.Ordinal);

            if (followers.TryGetValue(next, out var count))
            {
                followers[next] = count + 1;
            }
            else
            {
                followers[next] = 1;
                if (++_pairs > MaxPairs)
                    Fade();
            }

            _dirty = true;
        }
    }

    public void NoteKept(string word)
    {
        if (Normalize(word) is not { } kept)
            return;

        lock (_gate)
        {
            _kept[kept] = _kept.GetValueOrDefault(kept) + 1;
            if (_kept.Count > MaxKept)
                Halve(_kept);
            _dirty = true;
        }
    }

    public int KeptCount(string word)
    {
        if (Normalize(word) is not { } kept)
            return 0;

        lock (_gate)
            return _kept.GetValueOrDefault(kept);
    }

    public IReadOnlyList<string> KeptWords()
    {
        lock (_gate)
            return _kept.Where(e => e.Value >= MinKept).Select(e => e.Key).Order(StringComparer.Ordinal).ToList();
    }

    public int CountOf(string previous, string word)
    {
        if (Normalize(previous) is not { } before || Normalize(word) is not { } next)
            return 0;

        lock (_gate)
            return _after.TryGetValue(before, out var followers) ? followers.GetValueOrDefault(next) : 0;
    }

    public bool HasFollowers(string previous)
    {
        if (Normalize(previous) is not { } before)
            return false;

        lock (_gate)
            return _after.ContainsKey(before);
    }

    public string? Prefer(string previous, string typed, string chosen, IEnumerable<string> alternatives)
    {
        var best = chosen;
        var bestCount = CountOf(previous, chosen);
        foreach (var alternative in alternatives)
        {
            var count = CountOf(previous, alternative);
            if (count >= MinEvidence && count > bestCount)
            {
                best = alternative;
                bestCount = count;
            }
        }

        return string.Equals(best, chosen, StringComparison.OrdinalIgnoreCase)
            ? null
            : LookupKeys.RestoreLeadingCase(typed, best.ToLowerInvariant());
    }

    public string? Likeliest(string previous, string prefix)
    {
        if (Normalize(previous) is not { } before)
            return null;

        var start = prefix.ToLowerInvariant();
        lock (_gate)
        {
            if (!_after.TryGetValue(before, out var followers))
                return null;

            string? best = null;
            var bestCount = MinEvidence - 1;
            foreach (var (next, count) in followers)
                if (count > bestCount && next.StartsWith(start, StringComparison.Ordinal))
                    (best, bestCount) = (next, count);
            return best;
        }
    }

    public int Count
    {
        get
        {
            lock (_gate)
                return _pairs;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _after.Clear();
            _kept.Clear();
            _pairs = 0;
            _dirty = true;
        }
    }

    // Lines of "previous⇥word⇥count"; an unreadable file starts afresh.
    public static WordPairs Load(string path)
    {
        var pairs = new WordPairs();
        try
        {
            if (!File.Exists(path))
                return pairs;

            foreach (var line in File.ReadLines(path, Encoding.UTF8))
            {
                var parts = line.Split('\t');
                if (parts.Length != 3 || !int.TryParse(parts[2], out var count) || count <= 0 ||
                    Normalize(parts[1]) is not { } next)
                    continue;

                // A kept word: no word before it. Older versions skip such lines.
                if (parts[0].Length == 0)
                {
                    pairs._kept[next] = count;
                    continue;
                }

                if (Normalize(parts[0]) is not { } before)
                    continue;

                if (!pairs._after.TryGetValue(before, out var followers))
                    pairs._after[before] = followers = new Dictionary<string, int>(StringComparer.Ordinal);
                if (followers.TryAdd(next, count))
                    pairs._pairs++;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            pairs.Clear();
        }

        pairs._dirty = false;
        return pairs;
    }

    // Written aside and moved in, so a crash never leaves half a file.
    public void SaveIfChanged(string path)
    {
        string text;
        lock (_gate)
        {
            if (!_dirty)
                return;

            var sb = new StringBuilder();
            foreach (var (before, followers) in _after)
                foreach (var (next, count) in followers)
                    sb.Append(before).Append('\t').Append(next).Append('\t').Append(count).Append('\n');
            foreach (var (word, count) in _kept)
                sb.Append('\t').Append(word).Append('\t').Append(count).Append('\n');
            text = sb.ToString();
            _dirty = false;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var partial = path + ".part";
        File.WriteAllText(partial, text, new UTF8Encoding(false));
        File.Move(partial, path, overwrite: true);
    }

    private void Fade()
    {
        _pairs = 0;
        foreach (var before in _after.Keys.ToList())
        {
            var followers = _after[before];
            Halve(followers);

            if (followers.Count == 0)
                _after.Remove(before);
            else
                _pairs += followers.Count;
        }
    }

    private static void Halve(Dictionary<string, int> counts)
    {
        foreach (var key in counts.Keys.ToList())
        {
            var halved = counts[key] / 2;
            if (halved == 0)
                counts.Remove(key);
            else
                counts[key] = halved;
        }
    }

    private static string? Normalize(string word)
    {
        if (word.Length is 0 or > MaxWordLength || !char.IsLetter(word[0]) || !char.IsLetter(word[^1]))
            return null;

        foreach (var ch in word)
            if (!char.IsLetter(ch) && ch is not ('\'' or '’' or 'ʼ' or '-'))
                return null;

        return word.ToLowerInvariant();
    }
}
