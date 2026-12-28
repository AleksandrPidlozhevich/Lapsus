using Lapsus.Core.Correction;
using Lapsus.Core.Models;
using Microsoft.ML.OnnxRuntimeGenAI;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Lapsus.Neural;

// One call at a time: the caller keeps others out.
public sealed class OnnxGenAiLlm : ILocalLlm
{
    private Model? _model;
    private Tokenizer? _tokenizer;
    private OnnxTextGenerator? _generator;

    public string ExecutionProvider { get; private set; } = "";

    public bool IsLoaded => _generator is not null;

    public void Load(string modelDirectory, IReadOnlyList<ExecutionAttempt> plan)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelDirectory);

        Unload();

        (_model, _tokenizer, var attempt) = OnnxModelLoader.Load(modelDirectory, plan);
        _generator = new OnnxTextGenerator(_model, _tokenizer);
        ExecutionProvider = ComputeDeviceProbe.Label(attempt.Provider);
        // the first run is slow
        _generator.Score("\n", ["ok"], false, CancellationToken.None);
    }

    public void Unload()
    {
        OnnxModelLoader.SafeDispose(_generator);
        OnnxModelLoader.SafeDispose(_tokenizer);
        OnnxModelLoader.SafeDispose(_model);
        _generator = null;
        _tokenizer = null;
        _model = null;
        ExecutionProvider = "";
    }

    public Task<IReadOnlyList<double>?> ScoreAsync(
        string context, IReadOnlyList<string> texts, bool ends, CancellationToken cancellationToken = default)
    {
        var generator = _generator ?? throw new InvalidOperationException("No ONNX model is loaded.");
        return Task.Run(IReadOnlyList<double>? () => texts.Count == 0 ? [] : generator.Score(context, texts, ends, cancellationToken),
            cancellationToken);
    }

    public void Dispose() => Unload();
}
