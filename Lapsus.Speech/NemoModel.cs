using System.Text;
using System.Text.Json;
using Lapsus.Core.Speech;
using Lapsus.Core.Spelling;
using System.Text.RegularExpressions;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Lapsus.Speech;

// One NVIDIA NeMo model in onnx-asr's export, as NemoRecognizer runs it: a preprocessor turns audio into mel
// features, an encoder turns those into frames, and a decoder turns frames into SentencePiece pieces. The folder says
// which: decoder_joint-model is a TDT Parakeet, a lone model.onnx a FastConformer CTC. The CTCs' 80-band preprocessor
// ships with the app (nemo80.onnx, from onnx-asr), since no model repository carries it; they write words over
// silence and steady noise ("ორ იყო.", "Այդ էին։", even at 0.96 confidence), so their folder carries Silero VAD and
// audio it hears no speech in is not shown to them — a level gate cannot do it, FLEURS speech peaks as low as 0.0013
// RMS. The Parakeets write nothing over silence and get no VAD. The encoder is ~93% of the
// time (Parakeet v3, 25 FLEURS ru phrases: 650 ms of 700 a phrase, the joint ~35); on DirectML it took ~480 ms
// whatever the length, so even a short phrase paid that, and it stays on the CPU.
internal abstract partial class NemoModel : IDisposable
{
    private const int MaxTokensPerFrame = 10;

    private readonly InferenceSession _features;
    private readonly SileroVad? _vad;

    protected readonly InferenceSession Encoder;
    protected readonly string[] Vocab;
    protected readonly int Blank;

    protected NemoModel(string dir, InferenceSession encoder, SessionOptions options, string vocab = "vocab.txt",
        string blank = "<blk>")
    {
        Encoder = encoder;
        Vocab = ReadVocab(Path.Combine(dir, vocab));
        Blank = Array.IndexOf(Vocab, blank);
        if (Blank < 0)
            throw new InvalidDataException($"{vocab} has no {blank} token.");

        var bands = Encoder.InputMetadata["audio_signal"].Dimensions[1];
        var name = bands == 64 ? "gigaam_v4.onnx" : $"nemo{bands}.onnx";
        var features = Path.Combine(dir, name);
        _features = new InferenceSession(
            File.Exists(features) ? features : Path.Combine(AppContext.BaseDirectory, name), options);
        var vad = Path.Combine(dir, "silero_vad.onnx");
        if (File.Exists(vad))
            _vad = new SileroVad(vad, options);
    }

    public static NemoModel Load(string dir, int threads)
    {
        using var options = CpuOptions(threads);
        if (GigaAmModel.VersionIn(dir) is { } version)
            return new GigaAmModel(dir, version, new InferenceSession(Model(dir, $"{version}_encoder"), options), options);
        if (File.Exists(Model(dir, "decoder-model")))
            return new CohereModel(dir, new InferenceSession(Model(dir, "encoder-model"), options), options);
        return File.Exists(Model(dir, "model"))
            ? new CtcModel(dir, new InferenceSession(Model(dir, "model"), options), options)
            : new TdtModel(dir, new InferenceSession(Model(dir, "encoder-model"), options), options);
    }

    // Without a VAD in the folder (the Parakeets, which write nothing over silence) everything is speech.
    public bool HearsSpeech(float[] pcm) => _vad?.HasSpeech(pcm) ?? true;

    private readonly Dictionary<string, bool[]?> _foreign = [];
    private GlossaryBias.Pieces? _pieces;

    public string? Transcribe(float[] pcm, string language, IReadOnlyList<string>? glossary, CancellationToken cancel)
    {
        using var featureOut = _features.Run(
        [
            NamedOnnxValue.CreateFromTensor("waveforms", new DenseTensor<float>(pcm, [1, pcm.Length])),
            NamedOnnxValue.CreateFromTensor("waveforms_lens", new DenseTensor<long>(new[] { (long)pcm.Length }, [1])),
        ]);
        if (cancel.IsCancellationRequested)
            return null;

        using var encoderOut = Encoder.Run(
        [
            NamedOnnxValue.CreateFromTensor("audio_signal", Output(featureOut, "features")),
            NamedOnnxValue.CreateFromTensor("length", Output<long>(featureOut, "features_lens")),
            .. LanguageInput(language),
        ]);
        if (cancel.IsCancellationRequested)
            return null;

        var bias = glossary is { Count: > 0 } ? new GlossaryBias(_pieces ??= new GlossaryBias.Pieces(Vocab), glossary) : null;
        var tokens = Decode(encoderOut, Output<long>(featureOut, "features_lens")[0], KeepsToOneScript ? Foreign(language) : null,
            bias is { IsEmpty: false } ? bias : null, cancel);
        return tokens is null ? null : Text(tokens.Select(t => Vocab[t]));
    }

    // Off where the model itself keeps to the language: the penalty then only costs it the English terms.
    protected virtual bool KeepsToOneScript => true;

    protected virtual string Text(IEnumerable<string> pieces) => Detokenize(pieces);

    protected virtual IEnumerable<NamedOnnxValue> LanguageInput(string language) => [];

    private bool[]? Foreign(string language)
    {
        if (!_foreign.TryGetValue(language, out var foreign))
            _foreign[language] = foreign = ForeignPieces(Vocab, Blank, language);
        return foreign;
    }

    internal static bool[]? ForeignPieces(string[] vocab, int blank, string language)
    {
        if (DictationLanguagePicker.ScriptOf(language) is not { } script)
            return null;
        var foreign = new bool[vocab.Length];
        var any = false;
        for (var i = 0; i < vocab.Length; i++)
        {
            if (i == blank || !vocab[i].Any(char.IsLetter))
                continue;
            foreign[i] = !LanguageAlphabets.IsWordOf(vocab[i], script, language);
            any |= foreign[i];
        }
        return any ? foreign : null;
    }

    protected abstract List<int>? Decode(
        IReadOnlyCollection<DisposableNamedOnnxValue> encoderOut, long featureFrames, bool[]? foreign,
        GlossaryBias? bias, CancellationToken cancel);

    protected static DenseTensor<float> Output(IReadOnlyCollection<DisposableNamedOnnxValue> values, string name) =>
        Output<float>(values, name);

    protected static DenseTensor<T> Output<T>(IReadOnlyCollection<DisposableNamedOnnxValue> values, string name)
    {
        foreach (var value in values)
            if (value.Name == name)
                return (DenseTensor<T>)value.AsTensor<T>();
        throw new InvalidDataException($"The model has no {name} output.");
    }

    // Greedy TDT decoding as onnx-asr does it: a blank or a jump moves on, and a frame emits at most
    // MaxTokensPerFrame tokens so a confused joint cannot stall. joint(frame, lastToken) returns the token and the
    // jump; accept(token) is called for each token kept, so the caller can advance the decoder state only then.
    internal static List<int> DecodeTdt(
        int frames, int blank, Func<int, int, (int Token, int Skip)> joint, Action<int> accept,
        int maxPerFrame = MaxTokensPerFrame)
    {
        var tokens = new List<int>();
        int t = 0, emitted = 0;
        while (t < frames)
        {
            var (token, skip) = joint(t, tokens.Count > 0 ? tokens[^1] : blank);
            if (token != blank)
            {
                accept(token);
                tokens.Add(token);
                emitted++;
            }

            if (skip > 0)
            {
                t += skip;
                emitted = 0;
            }
            else if (token == blank || emitted == maxPerFrame)
            {
                t++;
                emitted = 0;
            }
        }
        return tokens;
    }

    // Greedy CTC: pick(frame) is the frame's likeliest token; one counts where it differs from the frame before and
    // is not blank, and accept(token) is told of it before the next frame is picked.
    internal static List<int> DecodeCtc(int frames, int blank, Func<int, int> pick, Action<int> accept)
    {
        var tokens = new List<int>();
        var previous = blank;
        for (var t = 0; t < frames; t++)
        {
            var token = pick(t);
            if (token != blank && token != previous)
            {
                accept(token);
                tokens.Add(token);
            }
            previous = token;
        }
        return tokens;
    }

    // SentencePiece pieces mark a word start with ▁; a space survives only before a word, not before punctuation.
    internal static string Detokenize(IEnumerable<string> pieces)
    {
        var joined = string.Concat(pieces).Replace('▁', ' ');
        return SpaceRule().Replace(joined, m => m.Groups[1].Success ? " " : "").Trim();
    }

    [GeneratedRegex(@"\A\s|\s\B|(\s)\b")]
    private static partial Regex SpaceRule();

    internal const float ForeignPenalty = 6;

    internal static int ArgMax(ReadOnlySpan<float> values, bool[]? foreign = null, float penalty = float.PositiveInfinity)
    {
        var best = 0;
        var bestScore = float.NegativeInfinity;
        for (var i = 0; i < values.Length; i++)
        {
            var score = foreign is not null && foreign[i] ? values[i] - penalty : values[i];
            if (score > bestScore)
                (best, bestScore) = (i, score);
        }
        return best;
    }

    private static SessionOptions CpuOptions(int threads)
    {
        var options = new SessionOptions
        {
            IntraOpNumThreads = threads,
            InterOpNumThreads = 1,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
        };
        // Live words run a recognition every 300 ms; spinning threads burn the gaps between them. Off: CPU 3.70 →
        // 1.65 core-seconds per second of speech for +23 ms a recognition (i7-9700F, SpeechProbe `live`).
        options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        return options;
    }

    // The int8 export is the one we ship; the full-precision one is used only when it is all that is there.
    protected static string Model(string dir, string name)
    {
        var int8 = Path.Combine(dir, name + ".int8.onnx");
        return File.Exists(int8) ? int8 : Path.Combine(dir, name + ".onnx");
    }

    // "piece id" per line; ids are dense from 0.
    private static string[] ReadVocab(string path)
    {
        var map = new Dictionary<int, string>();
        foreach (var line in File.ReadLines(path, Encoding.UTF8))
        {
            var space = line.LastIndexOf(' ');
            if (space > 0 && int.TryParse(line.AsSpan(space + 1), out var id))
                map[id] = line[..space];
        }
        var vocab = new string[map.Count];
        foreach (var (id, piece) in map)
            vocab[id] = piece;
        return vocab;
    }

    public virtual void Dispose()
    {
        _features.Dispose();
        Encoder.Dispose();
        _vad?.Dispose();
    }
}

// FastConformer CTC: every frame's likeliest piece, repeats and blanks dropped.
internal sealed class CtcModel(string dir, InferenceSession encoder, SessionOptions options)
    : NemoModel(dir, encoder, options)
{
    // Log-probabilities [1, F, vocab]; frames = (features - 1) / 8 + 1, as onnx-asr counts them.
    protected override List<int>? Decode(
        IReadOnlyCollection<DisposableNamedOnnxValue> encoderOut, long featureFrames, bool[]? foreign,
        GlossaryBias? bias, CancellationToken cancel)
    {
        var logprobs = Output(encoderOut, "logprobs");
        var frames = (int)Math.Min((featureFrames - 1) / 8 + 1, logprobs.Dimensions[1]);
        var width = logprobs.Dimensions[2];
        var values = logprobs.Buffer;
        bias?.Reset();
        int Pick(int t)
        {
            var frame = values.Span.Slice(t * width, width);
            bias?.Apply(frame, foreign, ForeignPenalty);
            return ArgMax(frame, foreign, ForeignPenalty);
        }
        return DecodeCtc(frames, Blank, Pick, token => bias?.Accept(token));
    }
}

// Parakeet TDT: decoder_joint picks, frame by frame, a piece and how many frames to jump. It runs once per step —
// 150–300 times a phrase — so every buffer it reads and writes is allocated once per model and bound as an OrtValue:
// a step copies one frame in and reads the logits out, and the decoder state flips between two buffer pairs.
internal sealed class TdtModel : NemoModel
{
    private static readonly string[] Inputs = ["encoder_outputs", "targets", "target_length", "input_states_1", "input_states_2"];
    private static readonly string[] Outputs = ["outputs", "output_states_1", "output_states_2"];

    private readonly InferenceSession _joint;
    private readonly RunOptions _run = new();
    private readonly int _width;
    private readonly float[] _frame;
    private readonly float[] _logits;
    private readonly long[] _target64 = [0];
    private readonly int[] _target32 = [0];
    private readonly float[][] _states;
    private readonly OrtValue[] _inputs, _swappedInputs, _outputs, _swappedOutputs;
    private readonly List<IDisposable> _owned = [];

    public TdtModel(string dir, InferenceSession encoder, SessionOptions options) : base(dir, encoder, options)
    {
        _joint = new InferenceSession(Model(dir, "decoder_joint-model"), options);
        var inputs = _joint.InputMetadata;
        _width = inputs["encoder_outputs"].Dimensions[1];
        long[] Shape(string name) => inputs[name].Dimensions.Select(d => d < 0 ? 1L : d).ToArray();
        var stateShapes = new[] { Shape("input_states_1"), Shape("input_states_2") };
        _states = [.. Enumerable.Range(0, 4).Select(i => new float[stateShapes[i % 2].Aggregate(1L, (a, b) => a * b)])];
        // [1, 1, 1, vocab + jumps]: the first vocab-size logits are pieces (blank last), the rest jumps of 0, 1, 2… frames.
        var logitShape = _joint.OutputMetadata["outputs"].Dimensions.Select(d => d < 0 ? 1L : d).ToArray();
        _logits = new float[logitShape.Aggregate(1L, (a, b) => a * b)];
        _frame = new float[_width];

        OrtValue Bind<T>(T[] data, long[] shape) where T : unmanaged
        {
            var value = OrtValue.CreateTensorValueFromMemory(data, shape);
            _owned.Add(value);
            return value;
        }

        var frame = Bind(_frame, [1, _width, 1]);
        var int64 = inputs["targets"].ElementDataType == TensorElementType.Int64;
        var target = int64 ? Bind(_target64, [1, 1]) : Bind(_target32, [1, 1]);
        var length = int64 ? Bind(new long[] { 1 }, [1]) : Bind(new[] { 1 }, [1]);
        var a1 = Bind(_states[0], stateShapes[0]);
        var a2 = Bind(_states[1], stateShapes[1]);
        var b1 = Bind(_states[2], stateShapes[0]);
        var b2 = Bind(_states[3], stateShapes[1]);
        var logits = Bind(_logits, logitShape);
        _inputs = [frame, target, length, a1, a2];
        _outputs = [logits, b1, b2];
        _swappedInputs = [frame, target, length, b1, b2];
        _swappedOutputs = [logits, a1, a2];
    }

    protected override List<int>? Decode(
        IReadOnlyCollection<DisposableNamedOnnxValue> encoderOut, long featureFrames, bool[]? foreign,
        GlossaryBias? bias, CancellationToken cancel)
    {
        var encoded = Output(encoderOut, "outputs");
        var frames = (int)Math.Min(Output<long>(encoderOut, "encoded_lengths")[0], encoded.Dimensions[2]);
        var stride = encoded.Dimensions[2];
        if (encoded.Dimensions[1] != _width)
            throw new InvalidDataException("The encoder and the joint disagree on the frame width.");

        // [1, D, F] read frame-major, so a step copies one contiguous row.
        var source = encoded.Buffer.Span;
        var byFrame = new float[frames * _width];
        for (var d = 0; d < _width; d++)
            for (var t = 0; t < frames; t++)
                byFrame[t * _width + d] = source[d * stride + t];

        foreach (var state in _states)
            Array.Clear(state);
        var swapped = false;
        var cancelled = false;

        (int, int) Joint(int t, int last)
        {
            // A jump past the last frame ends the decode.
            if (cancel.IsCancellationRequested)
            {
                cancelled = true;
                return (Blank, frames);
            }
            byFrame.AsSpan(t * _width, _width).CopyTo(_frame);
            _target64[0] = last;
            _target32[0] = last;
            _joint.Run(_run, Inputs, swapped ? _swappedInputs : _inputs, Outputs, swapped ? _swappedOutputs : _outputs);
            var logits = _logits.AsSpan();
            bias?.Apply(logits[..Vocab.Length], foreign, ForeignPenalty);
            return (ArgMax(logits[..Vocab.Length], foreign, ForeignPenalty), ArgMax(logits[Vocab.Length..]));
        }

        // A kept piece moves the decoder on: the state just written becomes the one read.
        bias?.Reset();
        var tokens = DecodeTdt(frames, Blank, Joint, token =>
        {
            swapped = !swapped;
            bias?.Accept(token);
        });
        return cancelled ? null : tokens;
    }

    public override void Dispose()
    {
        foreach (var owned in _owned)
            owned.Dispose();
        _run.Dispose();
        _joint.Dispose();
        base.Dispose();
    }
}

internal sealed class GigaAmModel : NemoModel
{
    private static readonly string[] Versions = ["multilingual_v2_rnnt", "v4_rnnt"];

    private const int StateSize = 320;
    private const int LanguageSlots = 32;

    private readonly InferenceSession _decoder;
    private readonly InferenceSession _joint;
    private readonly Dictionary<string, int> _slots;
    private readonly int _tokensPerFrame;
    private readonly bool _multilingual;

    protected override bool KeepsToOneScript => _multilingual;

    public static string? VersionIn(string dir) =>
        Array.Find(Versions, version => File.Exists(Model(dir, $"{version}_encoder")));

    public GigaAmModel(string dir, string version, InferenceSession encoder, SessionOptions options)
        : base(dir, encoder, options, $"{version}_e2e_vocab.txt")
    {
        _decoder = new InferenceSession(Model(dir, $"{version}_e2e_decoder"), options);
        _joint = new InferenceSession(Model(dir, $"{version}_e2e_joint"), options);
        using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "config.json")));
        _tokensPerFrame = config.RootElement.GetProperty("max_tokens_per_step").GetInt32();
        _slots = config.RootElement.TryGetProperty("language_slots", out var slots)
            ? slots.EnumerateObject().ToDictionary(s => s.Name, s => s.Value.GetInt32())
            : [];
        _multilingual = _slots.Count > 0;
    }

    protected override IEnumerable<NamedOnnxValue> LanguageInput(string language)
    {
        if (!_multilingual)
            return [];
        var slots = new DenseTensor<float>([1, LanguageSlots]);
        slots[0, _slots.GetValueOrDefault(language, _slots["auto"])] = 1;
        return [NamedOnnxValue.CreateFromTensor("language_vector", slots)];
    }

    protected override List<int>? Decode(
        IReadOnlyCollection<DisposableNamedOnnxValue> encoderOut, long featureFrames, bool[]? foreign,
        GlossaryBias? bias, CancellationToken cancel)
    {
        var encoded = Output(encoderOut, "encoded");
        var (width, stride) = (encoded.Dimensions[1], encoded.Dimensions[2]);
        var frames = Math.Min(Output<int>(encoderOut, "encoded_len")[0], stride);
        var frame = new DenseTensor<float>([1, width, 1]);
        var (h, c) = (new DenseTensor<float>([1, 1, StateSize]), new DenseTensor<float>([1, 1, StateSize]));
        DenseTensor<float> predicted = null!;
        var cancelled = false;

        void Predict(int token)
        {
            using var output = _decoder.Run(
            [
                NamedOnnxValue.CreateFromTensor("x", new DenseTensor<long>(new long[] { token }, [1, 1])),
                NamedOnnxValue.CreateFromTensor("h.1", h),
                NamedOnnxValue.CreateFromTensor("c.1", c),
            ]);
            predicted = new DenseTensor<float>(Output(output, "dec").ToArray(), [1, StateSize, 1]);
            h = (DenseTensor<float>)Output(output, "h").Clone();
            c = (DenseTensor<float>)Output(output, "c").Clone();
        }

        (int, int) Joint(int t, int last)
        {
            if (cancel.IsCancellationRequested)
            {
                cancelled = true;
                return (Blank, frames);
            }
            var source = encoded.Buffer.Span;
            for (var d = 0; d < width; d++)
                frame.Buffer.Span[d] = source[d * stride + t];
            using var output = _joint.Run(
            [
                NamedOnnxValue.CreateFromTensor("enc", frame),
                NamedOnnxValue.CreateFromTensor("dec", predicted),
            ]);
            var logits = Output(output, "joint").Buffer.Span;
            bias?.Apply(logits, foreign, ForeignPenalty);
            return (ArgMax(logits, foreign, ForeignPenalty), 0);
        }

        bias?.Reset();
        Predict(Blank);
        var tokens = DecodeTdt(frames, Blank, Joint, token =>
        {
            Predict(token);
            bias?.Accept(token);
        }, _tokensPerFrame);
        return cancelled ? null : tokens;
    }

    public override void Dispose()
    {
        _decoder.Dispose();
        _joint.Dispose();
        base.Dispose();
    }
}

// Cohere Transcribe 2 Nano: a text decoder that attends to the whole encoded phrase and writes until it ends the text.
internal sealed class CohereModel : NemoModel
{
    private const string End = "<|endoftext|>";

    private static readonly string[] Inputs = ["input_ids", "encoder_embeddings", "encoder_mask", "decoder_mems"];
    private static readonly string[] Outputs = ["logits", "decoder_hidden_states"];

    private readonly InferenceSession _decoder;
    private readonly RunOptions _run = new();
    private readonly Dictionary<string, int> _languages;
    private readonly int _maxTokens;
    private readonly long[] _emptyMemory;
    private long[] _prompt = [];

    protected override bool KeepsToOneScript => false;

    public CohereModel(string dir, InferenceSession encoder, SessionOptions options)
        : base(dir, encoder, options, blank: End)
    {
        _decoder = new InferenceSession(Model(dir, "decoder-model"), options);
        var memory = _decoder.InputMetadata["decoder_mems"].Dimensions;
        _emptyMemory = [memory[0], 1, 0, memory[3]];
        using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "config.json")));
        _maxTokens = config.RootElement.GetProperty("max_sequence_length").GetInt32();
        _languages = config.RootElement.GetProperty("language_slots").EnumerateObject()
            .ToDictionary(s => s.Name, s => s.Value.GetInt32());
    }

    protected override IEnumerable<NamedOnnxValue> LanguageInput(string language)
    {
        long Id(string token) => Array.IndexOf(Vocab, token);
        _prompt =
        [
            Id("▁"), Id("<|startofcontext|>"), Id("<|startoftranscript|>"), Id("<|pnc|>"), Id("<|verbatim|>"),
            _languages.TryGetValue(language, out var id) ? id : Id("<|unklang|>"),
        ];
        return [];
    }

    protected override List<int>? Decode(
        IReadOnlyCollection<DisposableNamedOnnxValue> encoderOut, long featureFrames, bool[]? foreign,
        GlossaryBias? bias, CancellationToken cancel)
    {
        var embeddings = Output(encoderOut, "encoder_embeddings");
        var frames = embeddings.Dimensions[1];
        using var encoded = OrtValue.CreateTensorValueFromMemory(
            OrtMemoryInfo.DefaultInstance, embeddings.Buffer, [1, frames, embeddings.Dimensions[2]]);
        using var mask = OrtValue.CreateTensorValueFromMemory(
            OrtMemoryInfo.DefaultInstance, Output<long>(encoderOut, "encoder_mask").Buffer, [1, frames]);

        bias?.Reset();
        var tokens = new List<int>();
        // A phrase has fewer pieces than frames; past that the decoder is repeating itself.
        var limit = Math.Min(_maxTokens - _prompt.Length, frames + 16);
        var input = _prompt;
        var memory = OrtValue.CreateAllocatedTensorValue(
            OrtAllocator.DefaultInstance, TensorElementType.Float, _emptyMemory);
        try
        {
            while (tokens.Count < limit)
            {
                if (cancel.IsCancellationRequested)
                    return null;
                using var ids = OrtValue.CreateTensorValueFromMemory(input, [1, input.Length]);
                // Not disposed as a whole: its second value is the memory the next step reads.
                var output = _decoder.Run(_run, Inputs, [ids, encoded, mask, memory], Outputs);
                memory.Dispose();
                memory = output[1];
                using var scores = output[0];
                var logits = scores.GetTensorMutableDataAsSpan<float>();
                bias?.Apply(logits, foreign, ForeignPenalty);
                var token = ArgMax(logits);
                if (token == Blank)
                    break;
                bias?.Accept(token);
                tokens.Add(token);
                input = [token];
            }
            return tokens;
        }
        finally
        {
            memory.Dispose();
        }
    }

    protected override string Text(IEnumerable<string> pieces) => JoinBytes(pieces);

    // A character outside the vocabulary comes as its UTF-8 bytes, one <0x..> piece each.
    internal static string JoinBytes(IEnumerable<string> pieces)
    {
        var bytes = new List<byte>();
        foreach (var piece in pieces)
        {
            if (piece is ['<', '0', 'x', _, _, '>'])
                bytes.Add(Convert.ToByte(piece[3..5], 16));
            else if (!piece.StartsWith("<|", StringComparison.Ordinal) && piece is not ("<unk>" or "<pad>"))
                bytes.AddRange(Encoding.UTF8.GetBytes(piece));
        }
        return Encoding.UTF8.GetString([.. bytes]).Replace('▁', ' ').Trim();
    }

    public override void Dispose()
    {
        _run.Dispose();
        _decoder.Dispose();
        base.Dispose();
    }
}
