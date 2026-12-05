using Avalonia.Threading;
using Lapsus.Audio;
using Lapsus.Core.Text;
using Lapsus.Localization;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Lapsus.Input.Dictation;

// Runs on the UI thread. Text goes nowhere if focus moved to another field.
internal sealed class DictationSession : IDisposable
{
    public static readonly TimeSpan MaxRecording = TimeSpan.FromMinutes(5);

    // A recording left running in silence this long stops by itself.
    public static readonly TimeSpan MaxSilence = TimeSpan.FromSeconds(60);

    // A dictation into the same field soon after the last one continues it (the prompt gets the earlier text).
    private static readonly TimeSpan ContinueWithin = TimeSpan.FromMinutes(2);

    // RMS above this is someone speaking; never above DeadQuiet means the microphone gave pure zeros
    // (switched off, or Windows privacy settings keep apps from it).
    private const float SpeechLevel = 0.01f;
    private const float DeadQuiet = 0.0003f;

    // Speech is also measured against the speaker's own recent loudness: room noise, or a microphone's automatic
    // gain lifting it between words, stays above SpeechLevel, and a pause then never came (logged 20–46 s
    // dictations went out as one piece). The recent peak halves in about five seconds of 50 ms level reports.
    private const float PauseBelowPeak = 0.2f;
    private const float PeakDecay = 0.993f;

    private const int SpeechReports = 3;

    private static readonly TimeSpan KeptAfterSpeech = TimeSpan.FromMilliseconds(400);

    private const int SampleRate = 16000;

    // A long dictation is typed part by part while it goes on: once this much has been said since the last
    // part, the next pause this long ends a part, which is recognised and typed while the user keeps talking.
    public static readonly TimeSpan PartAfter = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan PauseEndsPart = TimeSpan.FromMilliseconds(500);

    // Recognition of a part starts this far into the pause, so that its text is ready (~0.4 s on a GPU) by the
    // time the pause is long enough to end it. Speech that resumes sooner throws that work away, never the audio.
    public static readonly TimeSpan EarlyAfter = TimeSpan.FromMilliseconds(300);

    // Live words: while a part is being said, its audio so far is recognised again this often, and the words two
    // recognitions in a row agree on are typed at once (LocalAgreement-2) — a word lands ~0.6–1 s after it is said,
    // not at the next pause. The part's own recognition then types only the words after them. Only where a
    // recognition takes a fraction of a second (IDictationEngine.CanStream).
    public static readonly TimeSpan StreamEvery = TimeSpan.FromMilliseconds(300);

    // Each live recognition reads its part from the start, so a part said without a PauseEndsPart-long pause makes
    // every one slower (Parakeet ~0.8 s at 15 s). Past this length, a pause this short ends it instead. The risk is
    // a full stop mid-sentence at that boundary, only in long monologues.
    public static readonly TimeSpan LongLivePart = TimeSpan.FromSeconds(6);
    public static readonly TimeSpan ShortPauseEndsPart = TimeSpan.FromMilliseconds(300);

    public enum State { Idle, Listening, Transcribing }

    private readonly IDictationHost _host;
    private readonly IAudioCapture _audio;
    private readonly IDictationEngine _engine;
    private readonly IDictationIndicator _indicator;
    private readonly Func<bool> _enabled;
    private readonly Func<DateTime> _now;
    private readonly Func<ITextTranslator?> _translator;
    private readonly DispatcherTimer? _watchdog;

    // Translating dictation: nothing is typed while recording; the whole text is translated and typed at stop.
    private bool _translate;
    private string? _app;

    private object? _target;
    private string _language = "en";
    private System.Collections.Generic.IReadOnlyList<string> _languages = [];
    private DateTime _startedAt;
    private long _lastLoudTicks;
    private float _peak;
    private float _recentPeak;
    private int _loudReports;
    private bool _spokeSinceCut;
    private (object Target, string Text, DateTime At)? _previous;

    // This dictation: Esc cancels it whole; what was already typed stays.
    private CancellationTokenSource? _dictation;
    private string? _continued;
    private string _typedBefore = "";
    private string _said = "";
    private string _untyped = "";
    private Task _parts = Task.CompletedTask;

    // A part cut at EarlyAfter whose recognition is under way, while the pause has yet to reach PauseEndsPart.
    // Streamed: its live words, already typed.
    private (Task<DictationResult> Result, CancellationTokenSource Cancel, float[] Pcm, long LoudAt, string[] Streamed)? _early;

    // Live words of the part being said; its audio so far waits in _carry.
    private readonly LiveWords _live = new();
    private Task _stream = Task.CompletedTask;
    private DateTime _streamedAt;
    // How long the last live recognition took; kept across dictations, since it measures the machine.
    private TimeSpan _streamTook;

    // Audio taken for an early part that speech then continued: it opens the next part.
    private float[] _carry = [];
    private Exception? _partFailed;
    private DateTime _lastCut;

    public DictationSession(
        IDictationHost host, IAudioCapture audio, IDictationEngine engine, IDictationIndicator indicator,
        Func<bool> enabled, Func<DateTime>? now = null, bool watchdog = true, Func<ITextTranslator?>? translator = null)
    {
        _host = host;
        _audio = audio;
        _engine = engine;
        _indicator = indicator;
        _enabled = enabled;
        _now = now ?? (() => DateTime.UtcNow);
        _translator = translator ?? (() => null);
        History = new DictationHistory(_now);

        _host.DictationHotkeyPressed += Press;
        _host.DictationHotkeyReleased += Release;
        _host.DictationCancelPressed += Cancel;
        _audio.Level += OnLevel;

        if (watchdog)
        {
            _watchdog = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            _watchdog.Tick += (_, _) => Tick();
        }
    }

    private State _current = State.Idle;

    // Esc cancels until the dictation is over, recognition included; the model stays loaded as long, so an idle
    // unload never lands between its parts.
    public State Current
    {
        get => _current;
        private set
        {
            _current = value;
            _host.DictationActive = value != State.Idle;
            if (value == State.Listening)
                _watchdog?.Start();
            else
                _watchdog?.Stop();
            if (value == State.Idle)
            {
                _modelHold?.Dispose();
                _modelHold = null;
            }
        }
    }

    private IDisposable? _modelHold;

    public DictationHistory History { get; }

    // The transcription in flight, for tests.
    internal Task? Pending { get; private set; }

    // A press that starts a recording and is held at least this long is hold-to-talk: letting go stops it.
    // A shorter one leaves it running until the next press.
    public static readonly TimeSpan HoldToTalk = TimeSpan.FromMilliseconds(350);

    private DateTime? _startedByPress;
    private bool _stopOnRelease;

    // A click (the on-screen button) or a double tap: press and release at once.
    public void Toggle()
    {
        Press();
        Release(false);
    }

    public void Press()
    {
        switch (Current)
        {
            case State.Idle:
                Start();
                _startedByPress = Current == State.Listening ? _now() : null;
                _stopOnRelease = false;
                break;
            case State.Listening:
                _stopOnRelease = true;
                break;
        }
    }

    public void Release(bool interrupted)
    {
        var startedAt = _startedByPress;
        var stop = _stopOnRelease;
        _startedByPress = null;
        _stopOnRelease = false;
        if (Current != State.Listening)
            return;

        // The keys that started it were part of another shortcut (Ctrl+Win+D): nothing was meant to be said.
        if (interrupted && startedAt is not null)
            Cancel();
        else if (stop || startedAt is { } at && _now() - at >= HoldToTalk)
            Pending = StopAsync();
        else
            TypeWhatIsReady();
    }

    public void Cancel()
    {
        switch (Current)
        {
            case State.Listening:
                _audio.Stop();
                _dictation?.Cancel();
                Current = State.Idle;
                _indicator.Hide();
                break;
            case State.Transcribing:
                _dictation?.Cancel();
                break;
        }
    }

    internal void Tick()
    {
        if (Current != State.Listening)
            return;

        var now = _now();
        var lastLoud = new DateTime(Interlocked.Read(ref _lastLoudTicks), DateTimeKind.Utc);
        DropEarlyIfSpeechResumed(lastLoud);
        var quiet = now - lastLoud;
        if (now - _startedAt >= MaxRecording || quiet >= MaxSilence)
            Pending = StopAsync();
        else
        {
            var pauseEndsPart = now - _lastCut >= LongLivePart && _engine.CanStream ? ShortPauseEndsPart : PauseEndsPart;
            if (now - _lastCut >= PartAfter && lastLoud > _lastCut)
            {
                if (quiet >= pauseEndsPart)
                    CutPart(now);
                else if (quiet >= EarlyAfter && _early is null && _parts.IsCompleted)
                    StartEarly(lastLoud);
            }

            // Only on new speech: a pause has nothing to add, and an early part already holds the audio.
            // On a slow processor a recognition can outlast StreamEvery; the next then follows it at once. Each
            // word waits for two of them, so a rest between them (it was as long as the recognition) doubled that.
            // The recognizer keeps to its own threads (half the cores), the rest of the machine stays free.
            if (_early is null && _stream.IsCompleted && lastLoud > _lastCut && lastLoud > _streamedAt
                && now - _streamedAt >= (StreamEvery > _streamTook ? StreamEvery : _streamTook)
                && _engine.CanStream)
                Stream(now);
        }
    }

    private void Stream(DateTime now)
    {
        _streamedAt = now;
        _carry = TakeAudio(_audio.TakeRecorded());
        _stream = StreamAsync(_carry, _live.Generation, _dictation!.Token);
    }

    private async Task StreamAsync(float[] pcm, int generation, CancellationToken cancel)
    {
        DictationResult result;
        try
        {
            result = await _engine.TranscribeAsync(pcm, Request() with { Live = true }, cancel).ConfigureAwait(true);
        }
        catch (Exception)
        {
            // Live words are a preview of the part's own recognition, which still runs (and reports) when the part ends.
            return;
        }
        finally
        {
            _streamTook = _now() - _streamedAt;
        }

        if (Current == State.Listening && _live.Accept(result.Text, generation) is { } fresh)
        {
            _untyped = Joined(_untyped, fresh);
            TypeOrPreview();
        }
    }

    private void StartEarly(DateTime lastLoud)
    {
        var pcm = TakeAudio(_audio.TakeRecorded());
        var cancel = CancellationTokenSource.CreateLinkedTokenSource(_dictation!.Token);
        _early = (_engine.TranscribeAsync(pcm, Request(), cancel.Token), cancel, pcm, lastLoud.Ticks, _live.Take());
    }

    private void DropEarlyIfSpeechResumed(DateTime lastLoud)
    {
        if (_early is not { } early || early.LoudAt == lastLoud.Ticks)
            return;
        early.Cancel.Cancel();
        // No streaming ran while the early part waited, so its audio and live words open the next part again.
        _carry = early.Pcm;
        _live.Restore(early.Streamed);
        _early = null;
    }

    private float[] TakeAudio(float[] taken)
    {
        if (_carry.Length == 0)
            return taken;
        var all = new float[_carry.Length + taken.Length];
        _carry.CopyTo(all, 0);
        taken.CopyTo(all, _carry.Length);
        _carry = [];
        return all;
    }

    // Parts are recognised and typed in order while recording goes on.
    private void CutPart(DateTime now)
    {
        _lastCut = now;
        _spokeSinceCut = false;
        var before = _parts;
        if (_early is { } early)
        {
            // What was said after the early cut stays in the microphone's buffer and opens the next part.
            _early = null;
            _parts = RecognisePartAsync(before, () => early.Result, early.Streamed, _dictation!.Token);
        }
        else
        {
            var pcm = TakeAudio(_audio.TakeRecorded());
            _parts = RecognisePartAsync(before, () => _engine.TranscribeAsync(pcm, Request(), _dictation!.Token),
                _live.Take(), _dictation!.Token);
        }
        Pending = _parts;
    }

    // Never throws: a failure is kept for the end of the dictation, which reports it if nothing was heard.
    private async Task RecognisePartAsync(
        Task before, Func<Task<DictationResult>> recognise, string[] streamed, CancellationToken cancel)
    {
        await before.ConfigureAwait(true);
        if (cancel.IsCancellationRequested)
            return;

        try
        {
            Heard(await recognise().ConfigureAwait(true), streamed);
            TypeOrPreview();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _partFailed = ex;
        }
    }

    // Parts and live words both hold the engine busy; finish both before Idle releases the model hold.
    private async Task SettleBackgroundAsync()
    {
        try
        {
            await _parts.ConfigureAwait(true);
        }
        catch (Exception)
        {
        }

        try
        {
            await _stream.ConfigureAwait(true);
        }
        catch (Exception)
        {
        }
    }

    // What precedes the caret and everything recognised so far: Whisper's context for the next part. The typed line
    // already holds an earlier dictation into it; the remembered one stands in when a click cleared the line.
    private DictationRequest Request()
    {
        var before = _typedBefore.Trim().Length > 0 ? _typedBefore.Trim() : _continued;
        var context = Joined(before ?? "", _said);
        return new DictationRequest(_language, _languages, context.Length > 0 ? context : null);
    }

    // streamed: the part's live words, typed already.
    private void Heard(DictationResult result, string[] streamed)
    {
        var text = result.Text.Length > 0 ? result.Text : string.Join(' ', streamed);
        if (text.Length == 0)
            return;
        // Detection is a pass of its own (~0.25 s on a GPU); one per dictation is enough, a speaker rarely switches mid-way.
        _language = result.Language;
        _languages = [result.Language];
        _said = Joined(_said, text);
        _untyped = Joined(_untyped, LiveWords.After(text, streamed));
    }

    private static string Joined(string first, string second) =>
        first.Length == 0 ? second : second.Length == 0 ? first : first + " " + second;

    // Typed now if it can be; while the hotkey is held the badge shows it instead.
    private void TypeOrPreview()
    {
        TypeWhatIsReady();
        if (_untyped.Length > 0 && Current == State.Listening)
            _indicator.ShowHeard(_untyped);
    }

    // While the hotkey is held, letters would arrive with Ctrl down and act as shortcuts, so typing waits.
    private void TypeWhatIsReady()
    {
        if (_untyped.Length == 0 || _translate || _startedByPress is not null || _stopOnRelease || _target is null)
            return;
        if (!_host.IsDictationTargetFocused(_target) || _host.DictationBlockedReason() is not null)
            return;
        if (_host.InsertDictatedText(_untyped))
            _untyped = "";
    }

    private void Start()
    {
        if (!_enabled())
            return;

        if (_host.DictationBlockedReason() is { } blocked)
        {
            Fail(blocked);
            return;
        }

        if (!_engine.HasModel)
        {
            Fail(_engine.NotReadyReason ?? Localizer.Instance["Diag_DictationNoModel"]);
            return;
        }

        _translate = _host.DictationTranslates;
        _app = _translate ? _host.DictationProcessName() : null;
        if (_translate)
        {
            if (_translator() is not { } translator)
            {
                Fail(Localizer.Instance["Diag_NoTranslationModel"]);
                return;
            }
            translator.Prepare();
        }

        // macOS records silence until the user allows the microphone, so ask before recording, not after.
        switch (_audio.Access)
        {
            case MicrophoneAccess.Denied:
                Fail(Localizer.Instance["Diag_MicDenied"]);
                _audio.OpenAccessSettings();
                return;
            case MicrophoneAccess.NotAsked:
                _audio.RequestAccess();
                Fail(Localizer.Instance["Diag_MicAsk"]);
                return;
        }

        _target = _host.CaptureDictationTarget();
        _typedBefore = _host.DictationTextBefore();
        _language = _host.ActiveLanguage() ?? "en";
        _languages = _host.InstalledLanguages();

        try
        {
            _audio.Start();
        }
        catch (AudioCaptureException ex)
        {
            Fail(Localizer.Instance.Format("Diag_MicUnavailable", ex.Message));
            return;
        }

        // The microphone is open: the model may now take its time, the speech is being kept.
        _modelHold?.Dispose();
        _modelHold = _engine.Hold(_language);

        _startedAt = _now();
        _lastCut = _startedAt;
        _continued = _previous is { } last && Equals(last.Target, _target) && _startedAt - last.At < ContinueWithin
            ? last.Text
            : null;
        _said = "";
        _untyped = "";
        _parts = Task.CompletedTask;
        _early = null;
        _carry = [];
        _stream = Task.CompletedTask;
        _streamedAt = DateTime.MinValue;
        _live.Take();
        _partFailed = null;
        _dictation?.Dispose();
        _dictation = new CancellationTokenSource();
        Interlocked.Exchange(ref _lastLoudTicks, _startedAt.Ticks);
        _peak = 0;
        _recentPeak = 0;
        _loudReports = 0;
        _spokeSinceCut = false;
        Current = State.Listening;
        _indicator.ShowListening();
    }

    private async Task StopAsync()
    {
        var lastLoud = new DateTime(Interlocked.Read(ref _lastLoudTicks), DateTimeKind.Utc);
        DropEarlyIfSpeechResumed(lastLoud);
        var early = _early;
        _early = null;
        var pcm = TakeAudio(_audio.Stop());
        var streamed = _live.Take();
        Current = State.Transcribing;
        _indicator.ShowWorking();

        if (pcm.Length > SampleRate / 2 && _peak < DeadQuiet)
        {
            // Drop in-flight parts/live words before Idle releases the model hold.
            _dictation?.Cancel();
            await SettleBackgroundAsync().ConfigureAwait(true);
            Fail(Localizer.Instance["Diag_MicSilent"]);
            return;
        }

        if (early is not null ? Loudest(pcm) < SpeechLevel : !_spokeSinceCut)
            pcm = [];
        var tail = (int)((_now() - lastLoud - KeptAfterSpeech).TotalSeconds * SampleRate);
        if (tail > 0 && pcm.Length > 0)
            pcm = pcm[..Math.Max(pcm.Length - tail, 0)];

        var target = _target!;
        var cancel = _dictation!.Token;
        try
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            await SettleBackgroundAsync().ConfigureAwait(true);
            CaptureLog.Write($"dictation: released, earlier parts took {clock.ElapsedMilliseconds} ms more");
            cancel.ThrowIfCancellationRequested();
            if (early is { } part)
                Heard(await part.Result.ConfigureAwait(true), part.Streamed);
            if (pcm.Length > 0)
                Heard(await _engine.TranscribeAsync(pcm, Request(), cancel).ConfigureAwait(true), streamed);
            if (_translate && _untyped.Length > 0)
                await TranslateUntypedAsync(cancel).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            Current = State.Idle;
            _indicator.Hide();
            return;
        }
        catch (Exception ex)
        {
            Fail(Localizer.Instance.Format("Diag_DictationFailed", ex.Message));
            return;
        }

        Current = State.Idle;
        if (_said.Length == 0)
        {
            if (_partFailed is { } failed)
                Fail(Localizer.Instance.Format("Diag_DictationFailed", failed.Message));
            else
                _indicator.ShowMessage(Localizer.Instance["Diag_DictationNothingHeard"]);
            return;
        }

        _previous = (target, Joined(_continued ?? "", _said), _now());
        History.Add(_said);
        if (_untyped.Length == 0)
        {
            _indicator.Hide();
            return;
        }

        if (!_host.IsDictationTargetFocused(target))
        {
            var app = _host.DictationAppName();
            var copied = await _host.CopyDictatedTextAsync(_untyped).ConfigureAwait(true);
            var message = copied
                ? Localizer.Instance.Format("Diag_DictationFocusChanged", app)
                : Localizer.Instance.Format("Diag_FocusChanged", app);

            if (Current == State.Idle)
                Fail(message);
            else
                _host.ReportDictation(message);
            return;
        }

        if (_host.DictationBlockedReason() is { } blocked)
        {
            Fail(blocked);
            return;
        }

        _indicator.Hide();
        if (_host.InsertDictatedText(_untyped))
            _untyped = "";
    }

    private async Task TranslateUntypedAsync(CancellationToken cancel)
    {
        try
        {
            var translator = _translator() ?? throw new InvalidOperationException(Localizer.Instance["Diag_NoTranslationModel"]);
            var said = _untyped;
            if (await translator.TranslateAsync(said, _app, cancel).ConfigureAwait(true) is { Length: > 0 } translated)
                _untyped = translated;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _host.ReportDictation(Localizer.Instance.Format("Diag_TranslationFailed", ex.Message));
        }
    }

    // The loudest 50 ms, measured as the microphone's level reports are.
    private static float Loudest(float[] pcm)
    {
        const int window = SampleRate / 20;
        var loudest = 0f;
        for (var at = 0; at < pcm.Length; at += window)
        {
            var end = Math.Min(at + window, pcm.Length);
            double sum = 0;
            for (var i = at; i < end; i++)
                sum += pcm[i] * pcm[i];
            loudest = Math.Max(loudest, (float)Math.Sqrt(sum / (end - at)));
        }
        return loudest;
    }

    private void OnLevel(float level)
    {
        if (level > _peak)
            _peak = level;
        _recentPeak = Math.Max(level, _recentPeak * PeakDecay);
        _loudReports = level >= Math.Max(SpeechLevel, _recentPeak * PauseBelowPeak) ? _loudReports + 1 : 0;
        if (_loudReports >= SpeechReports)
        {
            Interlocked.Exchange(ref _lastLoudTicks, _now().Ticks);
            _spokeSinceCut = true;
        }
        _indicator.SetLevel(level);
    }

    private void Fail(string message)
    {
        Current = State.Idle;
        _host.ReportDictation(message);
        _indicator.ShowMessage(message);
    }

    public void Dispose()
    {
        _watchdog?.Stop();
        _host.DictationHotkeyPressed -= Press;
        _host.DictationHotkeyReleased -= Release;
        _host.DictationCancelPressed -= Cancel;
        _audio.Level -= OnLevel;
        if (Current == State.Listening)
            _audio.Stop();
        _dictation?.Cancel();
        // Idle clears DictationActive and releases the model hold.
        Current = State.Idle;
    }
}
