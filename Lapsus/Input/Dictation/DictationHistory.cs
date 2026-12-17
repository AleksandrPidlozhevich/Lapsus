using System;
using System.Collections.Generic;
using System.Linq;

namespace Lapsus.Input.Dictation;

internal sealed class DictationHistory(Func<DateTime> now)
{
    public static readonly TimeSpan Keep = TimeSpan.FromMinutes(30);

    private readonly List<(string Text, DateTime At)> _entries = [];

    public event Action? Changed;

    public void Add(string text)
    {
        Prune();
        _entries.Insert(0, (text, now()));
        Changed?.Invoke();
    }

    public IReadOnlyList<string> Recent()
    {
        Prune();
        return _entries.Select(e => e.Text).ToList();
    }

    private void Prune() => _entries.RemoveAll(e => now() - e.At >= Keep);
}
