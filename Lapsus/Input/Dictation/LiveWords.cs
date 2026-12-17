using System;
using System.Collections.Generic;
using System.Linq;

namespace Lapsus.Input.Dictation;

// LocalAgreement-2: type the words two recognitions in a row agree on
internal sealed class LiveWords
{
    private readonly List<string> _typed = [];
    private string[] _hypothesis = [];

    public int Generation { get; private set; }

    public string? Accept(string text, int generation)
    {
        if (generation != Generation)
            return null;

        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var agreed = Agreed(_hypothesis, words);
        _hypothesis = words;
        if (agreed <= _typed.Count || !words.Take(_typed.Count).SequenceEqual(_typed))
            return null;

        var fresh = words[_typed.Count..agreed];
        _typed.AddRange(fresh);
        return string.Join(' ', fresh);
    }

    public string[] Take()
    {
        var typed = _typed.ToArray();
        Reset(typed: []);
        return typed;
    }

    public void Restore(string[] typed) => Reset(typed);

    private void Reset(string[] typed)
    {
        Generation++;
        _typed.Clear();
        _typed.AddRange(typed);
        _hypothesis = [];
    }

    // the latest recognition's last word may be cut mid-way, so it never counts
    internal static int Agreed(string[] previous, string[] latest)
    {
        var max = Math.Min(previous.Length, latest.Length - 1);
        var n = 0;
        while (n < max && previous[n] == latest[n])
            n++;
        return n;
    }

    // matched by word count, so a final reading that splits or joins a typed word drops or repeats one
    public static string After(string text, string[] typed) =>
        string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(typed.Length));
}
