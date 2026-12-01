namespace Lapsus.Speech;

// The user's glossary in a NeMo decode, which takes no prompt: a piece that starts or continues a glossary word gets
// Bonus on its logit and is spared the foreign-alphabet penalty, so "Kubernetes" can come out in Latin amid Ukrainian.
// Matched by letters, not by pieces: how the model splits a word is not known, so any piece that is the next run of
// the word's letters counts. Case is ignored; the term restorer writes the glossary's own spelling afterwards.
internal sealed class GlossaryBias
{
    public const float Bonus = 4;

    private readonly Pieces _pieces;
    private readonly string[] _terms;
    private readonly HashSet<int> _boosted = [];
    private List<(int Term, int At)> _active = [];

    public GlossaryBias(Pieces pieces, IEnumerable<string> terms)
    {
        _pieces = pieces;
        _terms = [.. terms.Select(t => t.Trim()).Where(t => t.Length > 1)
            .Select(t => "▁" + string.Join('▁', t.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries)))
            .Distinct()];
    }

    public bool IsEmpty => _terms.Length == 0;

    public void Reset() => _active = [];

    public void Apply(Span<float> logits, bool[]? foreign, float penalty)
    {
        _boosted.Clear();
        for (var t = 0; t < _terms.Length; t++)
            Candidates(t, 0, MinStart);
        foreach (var (t, at) in _active)
            Candidates(t, at, 1);
        foreach (var id in _boosted)
            logits[id] += Bonus + (foreign is not null && foreign[id] ? penalty : 0);
    }

    public void Accept(int token)
    {
        var piece = _pieces.Lower[token];
        var next = new List<(int, int)>();
        void Advance(int t, int at)
        {
            if (piece.Length > 0 && _terms[t].AsSpan(at).StartsWith(piece) && at + piece.Length < _terms[t].Length)
                next.Add((t, at + piece.Length));
        }
        for (var t = 0; t < _terms.Length; t++)
            Advance(t, 0);
        foreach (var (t, at) in _active)
            Advance(t, at);
        _active = next;
    }

    private const int MinStart = 3;

    private void Candidates(int t, int at, int shortest)
    {
        var rest = _terms[t].AsSpan(at);
        for (var length = shortest; length <= Math.Min(rest.Length, _pieces.Longest); length++)
            if (_pieces.ByText.TryGetValue(rest[..length], out var ids))
                _boosted.UnionWith(ids);
    }

    internal sealed class Pieces
    {
        public readonly string[] Lower;
        public readonly Dictionary<string, int[]>.AlternateLookup<ReadOnlySpan<char>> ByText;
        public readonly int Longest;

        public Pieces(string[] vocab)
        {
            Lower = [.. vocab.Select(p => p.ToLowerInvariant())];
            var map = Lower.Select((p, i) => (p, i)).GroupBy(x => x.p)
                .ToDictionary(g => g.Key, g => g.Select(x => x.i).ToArray());
            ByText = map.GetAlternateLookup<ReadOnlySpan<char>>();
            Longest = Lower.Max(p => p.Length);
        }
    }
}
