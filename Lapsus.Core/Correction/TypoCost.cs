using Lapsus.Core.Layout;

namespace Lapsus.Core.Correction;

public static class TypoCost
{
    internal const double NeighbourSubstitution = 0.5;

    internal const double FarSubstitution = 1.4;

    internal const double Transposition = 0.5;

    internal const double Dropped = 0.5;

    internal const double Doubled = 0.4;

    internal const double ExtraNeighbour = 0.6;

    internal const double Extra = 1.2;

    public static double Between(string typed, string meant, KeyboardMap map)
    {
        var a = typed.ToLowerInvariant();
        var b = meant.ToLowerInvariant();
        var keysA = Array.ConvertAll(a.ToCharArray(), ch => KeyNeighbours.Position(ch, map));
        var keysB = Array.ConvertAll(b.ToCharArray(), ch => KeyNeighbours.Position(ch, map));
        var d = new double[a.Length + 1, b.Length + 1];

        for (var i = 0; i <= a.Length; i++)
            d[i, 0] = i == 0 ? 0 : d[i - 1, 0] + ExtraCost(a, i - 1, keysA);
        for (var j = 1; j <= b.Length; j++)
            d[0, j] = d[0, j - 1] + Dropped;

        for (var i = 1; i <= a.Length; i++)
        {
            var extra = ExtraCost(a, i - 1, keysA);
            for (var j = 1; j <= b.Length; j++)
            {
                var substitution = a[i - 1] == b[j - 1]
                    ? 0.0
                    : KeyNeighbours.AreNeighbours(keysA[i - 1], keysB[j - 1]) ? NeighbourSubstitution : FarSubstitution;

                var best = Math.Min(d[i - 1, j - 1] + substitution,
                    Math.Min(d[i - 1, j] + extra, d[i, j - 1] + Dropped));

                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1] && a[i - 1] != a[i - 2])
                    best = Math.Min(best, d[i - 2, j - 2] + Transposition);

                d[i, j] = best;
            }
        }

        return d[a.Length, b.Length];
    }

    private static double ExtraCost(string typed, int at, (int Row, double X)?[] keys)
    {
        if (at > 0 && typed[at] == typed[at - 1])
            return Doubled;

        return (at > 0 && KeyNeighbours.AreNeighbours(keys[at], keys[at - 1])) ||
               (at + 1 < typed.Length && KeyNeighbours.AreNeighbours(keys[at], keys[at + 1]))
            ? ExtraNeighbour
            : Extra;
    }
}
