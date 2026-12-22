using Lapsus.Core.Layout;

namespace Lapsus.Core.Correction;

public sealed class WordExceptions
{
    private readonly Lock _gate = new();
    private readonly HashSet<string> _words = new(StringComparer.Ordinal);

    private readonly HashSet<string> _auto = new(StringComparer.Ordinal);

    private HashSet<string> _glossary = new(StringComparer.Ordinal);

    public event EventHandler? Changed;

    public WordExceptions()
    {
    }

    public WordExceptions(IEnumerable<string> words, IEnumerable<string>? auto = null)
    {
        foreach (var word in words)
            if (Normalize(word) is { } normalized)
                _words.Add(normalized);

        foreach (var word in auto ?? [])
            if (Normalize(word) is { } normalized && _words.Contains(normalized))
                _auto.Add(normalized);
    }

    public bool Contains(string word)
    {
        if (Normalize(word) is not { } normalized)
            return false;

        lock (_gate)
        {
            return _words.Contains(normalized) || _glossary.Contains(normalized);
        }
    }

    public void SetGlossary(IEnumerable<string> lines)
    {
        var words = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in lines)
            foreach (var word in line.Split('|')[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                if (Normalize(word) is { } normalized)
                    words.Add(normalized);

        lock (_gate)
        {
            _glossary = words;
        }
    }

    public bool Add(string word, bool auto = false) => AddAll([word], auto);

    public bool AddAll(IEnumerable<string> words, bool auto = false)
    {
        var added = false;
        var changed = false;

        lock (_gate)
        {
            foreach (var word in words)
            {
                if (Normalize(word) is not { } normalized)
                    continue;

                var isNew = _words.Add(normalized);
                added |= isNew;
                changed |= isNew;
                if (!auto)
                    changed |= _auto.Remove(normalized);
                else if (isNew)
                    _auto.Add(normalized);
            }
        }

        if (changed)
            Changed?.Invoke(this, EventArgs.Empty);
        return added;
    }

    public bool Remove(string word)
    {
        if (Normalize(word) is not { } normalized)
            return false;

        lock (_gate)
        {
            if (!_words.Remove(normalized))
                return false;
            _auto.Remove(normalized);
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void Clear()
    {
        lock (_gate)
        {
            if (_words.Count == 0)
                return;
            _words.Clear();
            _auto.Clear();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool IsEmpty
    {
        get
        {
            lock (_gate)
            {
                return _words.Count == 0 && _glossary.Count == 0;
            }
        }
    }

    internal List<TextSpan>? ChunkSpans(string text)
    {
        if (string.IsNullOrEmpty(text))
            return null;

        List<TextSpan>? spans = null;

        lock (_gate)
        {
            if (_words.Count == 0 && _glossary.Count == 0)
                return null;

            var i = 0;
            while (i < text.Length)
            {
                while (i < text.Length && char.IsWhiteSpace(text[i]))
                    i++;

                var start = i;
                while (i < text.Length && !char.IsWhiteSpace(text[i]))
                    i++;

                if (i > start && Normalize(text[start..i]) is { } normalized &&
                    (_words.Contains(normalized) || _glossary.Contains(normalized)))
                    (spans ??= []).Add(new TextSpan(start, i - start, true));
            }
        }

        return spans;
    }

    public IReadOnlyList<string> Snapshot() => Sorted(_words);

    public IReadOnlyList<string> AutoAdded() => Sorted(_auto);

    private List<string> Sorted(HashSet<string> words)
    {
        lock (_gate)
        {
            var all = new List<string>(words);
            all.Sort(StringComparer.Ordinal);
            return all;
        }
    }

    private static string? Normalize(string word)
    {
        var start = 0;
        var end = word.Length;
        while (start < end && !char.IsLetter(word[start])) start++;
        while (end > start && !char.IsLetter(word[end - 1])) end--;

        return end > start ? word[start..end].ToLowerInvariant() : null;
    }
}
