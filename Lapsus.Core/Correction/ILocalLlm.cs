namespace Lapsus.Core.Correction;

public interface ILocalLlm : IDisposable
{
    bool IsLoaded { get; }

    void Unload();

    void KeepAwake()
    {
    }

    Task<IReadOnlyList<double>?> ScoreAsync(
        string context, IReadOnlyList<string> texts, bool ends, CancellationToken cancellationToken = default)
    {
        return Task.FromResult<IReadOnlyList<double>?>(null);
    }
}
