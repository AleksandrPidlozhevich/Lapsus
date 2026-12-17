using Lapsus.Core.Layout;

namespace Lapsus.Core.Correction;

public readonly record struct CorrectionHints(
    Script? LineDirection = null, bool KeysOnly = false, CancellationToken Cancellation = default,
    bool TypoOnly = false, TimeSpan? Budget = null);
