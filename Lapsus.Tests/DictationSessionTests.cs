using Lapsus.Audio;
using Lapsus.Core.Text;
using Lapsus.Input.Dictation;

namespace Lapsus.Tests;

public class DictationSessionTests
{
    private sealed class Host : IDictationHost
    {
        public int DictationHotkey { get; set; }
        public int DictationTranslateHotkey { get; set; }
        public bool DictationTranslates { get; set; }
        public bool DictationActive { get; set; }
        public event Action? DictationHotkeyPressed;
        public event Action<bool>? DictationHotkeyReleased;
        public event Action? DictationCancelPressed;
        public event Action<string>? GlossaryTermSelected { add { } remove { } }

        public string? Blocked;
        public object Target = "notepad";
        public object Focused = "notepad";
        public readonly List<string> Typed = [];
        public readonly List<string> Copied = [];
        public readonly List<string> Reports = [];

        public void PressHotkey()
        {
            HoldHotkey();
            LetGo();
        }

        public void HoldHotkey() => DictationHotkeyPressed?.Invoke();
        public void LetGo(bool interrupted = false) => DictationHotkeyReleased?.Invoke(interrupted);
        public void PressEscape() => DictationCancelPressed?.Invoke();

        public string Before = "";

        public string? DictationBlockedReason() => Blocked;
        public string DictationTextBefore() => Before;
        public object CaptureDictationTarget() => Target;
        public bool IsDictationTargetFocused(object target) => Equals(target, Focused);

        public bool InsertDictatedText(string text)
        {
            Typed.Add(text);
            return true;
        }

        public TaskCompletionSource<bool>? Copying;

        public Task<bool> CopyDictatedTextAsync(string text)
        {
            Copied.Add(text);
            return Copying?.Task ?? Task.FromResult(true);
        }

        public string? ActiveLanguage() => "ru";
        public IReadOnlyList<string> InstalledLanguages() => ["ru", "en"];
        public string DictationAppName() => "Notepad";
        public string? DictationProcessName() => "notepad";
        public void ReportDictation(string message) => Reports.Add(message);
    }

    private sealed class Microphone : IAudioCapture
    {
        public bool IsRecording { get; private set; }
        public event Action<float>? Level;
        public Exception? StartFails;
        public float[] Recorded = Speech(2);
        public int Starts;
        public MicrophoneAccess Access { get; set; } = MicrophoneAccess.Granted;
        public int Requests;
        public int SettingsOpened;

        public void RequestAccess() => Requests++;
        public void OpenAccessSettings() => SettingsOpened++;

        public void Start()
        {
            if (StartFails is not null)
                throw StartFails;
            Starts++;
            IsRecording = true;
        }

        public float[] Stop()
        {
            IsRecording = false;
            return Recorded;
        }

        public int Taken;

        public float[] TakeRecorded()
        {
            Taken++;
            return Recorded;
        }

        public void Hear(float level)
        {
            for (var i = 0; i < 3; i++)
                Level?.Invoke(level);
        }

        public void Report(float level) => Level?.Invoke(level);

        public void Dispose()
        {
        }
    }

    private sealed class Engine : IDictationEngine
    {
        public bool HasModel { get; set; } = true;
        public bool CanStream { get; set; }
        public int Prepared;
        public int Holding;
        public string Answer = "Закинул pull request.";
        public readonly Queue<string> Answers = new();
        public TaskCompletionSource<string>? Answering;
        public DictationRequest? LastRequest;
        public Action? Recognising;

        public string? PreparedFor;
        public void Prepare(string? language = null) => (Prepared, PreparedFor) = (Prepared + 1, language);

        public IDisposable Hold(string? language = null)
        {
            Prepare(language);
            Holding++;
            return new Release(() => Holding--);
        }

        private sealed class Release(Action release) : IDisposable
        {
            private bool _done;

            public void Dispose()
            {
                if (!_done)
                    release();
                _done = true;
            }
        }

        public readonly List<DictationRequest> Requests = [];
        public readonly List<int> PcmLengths = [];
        public readonly List<CancellationToken> Tokens = [];
        public string? HeardLanguage;

        public async Task<DictationResult> TranscribeAsync(float[] pcm, DictationRequest request, CancellationToken ct)
        {
            LastRequest = request;
            Requests.Add(request);
            Recognising?.Invoke();
            PcmLengths.Add(pcm.Length);
            Tokens.Add(ct);
            var text = Answering is { } hold
                ? await hold.Task.WaitAsync(ct)
                : Answers.TryDequeue(out var next) ? next : Answer;
            return new DictationResult(text, HeardLanguage ?? request.Language);
        }
    }

    private sealed class Badge : IDictationIndicator
    {
        public string State = "hidden";
        public string? Message;

        public string? Heard;

        public void ShowListening() => State = "listening";
        public void ShowHeard(string text) => Heard = text;
        public void SetLevel(float level) { }
        public void ShowWorking() => State = "working";
        public void ShowTranslating() => State = "translating";

        public void ShowMessage(string message)
        {
            State = "message";
            Message = message;
        }

        public void Hide() => State = "hidden";
    }

    private static float[] Speech(double seconds) =>
        Enumerable.Range(0, (int)(16000 * seconds)).Select(i => (float)Math.Sin(i * 0.05) * 0.2f).ToArray();

    private sealed class Rig
    {
        public readonly Host Host = new();
        public readonly Microphone Mic = new();
        public readonly Engine Engine = new();
        public readonly Badge Badge = new();
        public bool Enabled = true;
        public ITextTranslator? Translator;
        public DateTime Now = new(2026, 10, 25, 12, 0, 0, DateTimeKind.Utc);
        public readonly DictationSession Session;

        public Rig()
        {
            Session = new DictationSession(Host, Mic, Engine, Badge, () => Enabled, () => Now, watchdog: false,
                translator: () => Translator);
        }

        public async Task DictateAsync()
        {
            Host.PressHotkey();
            Mic.Hear(0.1f);
            Host.PressHotkey();
            await Session.Pending!;
        }
    }

    [Fact]
    public async Task Press_listen_press_types_the_text_into_the_field()
    {
        var rig = new Rig();

        rig.Host.PressHotkey();
        Assert.Equal(DictationSession.State.Listening, rig.Session.Current);
        Assert.True(rig.Mic.IsRecording);
        Assert.True(rig.Host.DictationActive);
        Assert.Equal("listening", rig.Badge.State);
        Assert.Equal(1, rig.Engine.Prepared);
        Assert.Equal("ru", rig.Engine.PreparedFor);

        rig.Mic.Hear(0.1f);
        rig.Host.PressHotkey();
        await rig.Session.Pending!;

        Assert.Equal(["Закинул pull request."], rig.Host.Typed);
        Assert.Equal(DictationSession.State.Idle, rig.Session.Current);
        Assert.False(rig.Host.DictationActive);
        Assert.Equal("hidden", rig.Badge.State);
        Assert.Equal("ru", rig.Engine.LastRequest!.Language);
        Assert.Equal(["ru", "en"], rig.Engine.LastRequest.Languages);
    }

    private sealed class Translator(Func<string, string> translate) : ITextTranslator
    {
        public Task<string?> TranslateAsync(string text, string? app = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(translate(text));
    }

    [Fact]
    public async Task A_translated_dictation_types_nothing_while_speaking_then_the_whole_translation()
    {
        Rig rig = null!;
        string? shown = null;
        rig = new Rig
        {
            Translator = new Translator(text =>
            {
                shown = rig.Badge.State;
                return $"EN[{text}]";
            })
        };
        rig.Engine.CanStream = true;
        rig.Engine.Answers.Enqueue("Γεια σου, τι");
        rig.Engine.Answers.Enqueue("Γεια σου, τι κάνεις");
        rig.Engine.Answers.Enqueue("Γεια σου, τι κάνεις σήμερα;");
        rig.Host.DictationTranslates = true;

        rig.Host.PressHotkey();
        SpeakAndStream(rig);
        SpeakAndStream(rig);
        Assert.Empty(rig.Host.Typed);

        rig.Mic.Hear(0.1f);
        rig.Host.PressHotkey();
        await rig.Session.Pending!;

        Assert.Equal(["EN[Γεια σου, τι κάνεις σήμερα;]"], rig.Host.Typed);
        Assert.Equal("translating", shown);
    }

    [Fact]
    public void A_translated_dictation_without_a_translation_model_does_not_open_the_microphone()
    {
        var rig = new Rig();
        rig.Host.DictationTranslates = true;

        rig.Host.PressHotkey();

        Assert.Equal(DictationSession.State.Idle, rig.Session.Current);
        Assert.Equal(0, rig.Mic.Starts);
        Assert.Single(rig.Host.Reports);
    }

    [Fact]
    public async Task A_failed_translation_types_what_was_said_and_says_why()
    {
        var rig = new Rig { Translator = new Translator(_ => throw new InvalidOperationException("boom")) };
        rig.Host.DictationTranslates = true;

        await rig.DictateAsync();

        Assert.Equal(["Закинул pull request."], rig.Host.Typed);
        Assert.Contains(rig.Host.Reports, r => r.Contains("boom"));
    }

    private static void SpeakAndStream(Rig rig)
    {
        rig.Now += TimeSpan.FromMilliseconds(100);
        rig.Mic.Hear(0.1f);
        rig.Now += DictationSession.StreamEvery;
        rig.Session.Tick();
    }

    [Fact]
    public async Task Hands_free_words_two_recognitions_agree_on_are_typed_while_speaking()
    {
        var rig = new Rig();
        rig.Engine.CanStream = true;
        rig.Engine.Answers.Enqueue("Привет, как");
        rig.Engine.Answers.Enqueue("Привет, как дела");
        rig.Engine.Answers.Enqueue("Привет, как дела у тебя?");

        rig.Host.PressHotkey();
        SpeakAndStream(rig);
        Assert.Empty(rig.Host.Typed);
        SpeakAndStream(rig);
        Assert.Equal(["Привет, как"], rig.Host.Typed);

        rig.Mic.Hear(0.1f);
        rig.Host.PressHotkey();
        await rig.Session.Pending!;

        Assert.Equal(["Привет, как", "дела у тебя?"], rig.Host.Typed);
        Assert.Equal(["Привет, как дела у тебя?"], rig.Session.History.Recent());
    }

    [Fact]
    public async Task Held_live_words_show_in_the_badge_and_are_typed_on_letting_go()
    {
        var rig = new Rig();
        rig.Engine.CanStream = true;
        rig.Engine.Answers.Enqueue("שלום, מה");
        rig.Engine.Answers.Enqueue("שלום, מה שלומך");
        rig.Engine.Answers.Enqueue("שלום, מה שלומך?");

        rig.Host.HoldHotkey();
        SpeakAndStream(rig);
        SpeakAndStream(rig);
        Assert.Empty(rig.Host.Typed);
        Assert.Equal("שלום, מה", rig.Badge.Heard);

        rig.Now += DictationSession.HoldToTalk;
        rig.Host.LetGo();
        await rig.Session.Pending!;

        Assert.Equal(["שלום, מה שלומך?"], rig.Host.Typed);
    }

    [Fact]
    public async Task A_part_cut_at_a_pause_types_only_what_its_live_words_left_out()
    {
        var rig = new Rig();
        rig.Engine.CanStream = true;
        rig.Engine.Answers.Enqueue("하나 둘");
        rig.Engine.Answers.Enqueue("하나 둘 셋");
        rig.Engine.Answers.Enqueue("하나 둘 셋 넷.");
        rig.Engine.Answers.Enqueue("다섯.");

        rig.Host.PressHotkey();
        SpeakAndStream(rig);
        SpeakAndStream(rig);
        await SayAPartAsync(rig);
        Assert.Equal(["하나 둘", "셋 넷."], rig.Host.Typed);

        rig.Mic.Hear(0.1f);
        rig.Host.PressHotkey();
        await rig.Session.Pending!;

        Assert.Equal(["하나 둘", "셋 넷.", "다섯."], rig.Host.Typed);
        Assert.Equal("하나 둘 셋 넷.", rig.Engine.LastRequest!.PreviousText);
    }

    [Fact]
    public void A_slow_live_recognition_rests_as_long_as_it_ran()
    {
        var rig = new Rig();
        rig.Engine.CanStream = true;
        rig.Engine.Recognising = () => rig.Now += TimeSpan.FromMilliseconds(500);

        rig.Host.PressHotkey();
        SpeakAndStream(rig);
        var started = rig.Now - TimeSpan.FromMilliseconds(500);
        rig.Engine.Recognising = null;

        rig.Mic.Hear(0.1f);
        rig.Now = started + TimeSpan.FromMilliseconds(950);
        rig.Session.Tick();
        Assert.Single(rig.Engine.Requests);

        rig.Now = started + TimeSpan.FromMilliseconds(1000);
        rig.Session.Tick();
        Assert.Equal(2, rig.Engine.Requests.Count);
    }

    [Theory]
    [InlineData(100, 300)]
    [InlineData(300, 600)]
    [InlineData(11000, 12000)]
    public void A_live_recognition_rests_no_longer_than_a_second(int took, int next)
    {
        Assert.Equal(TimeSpan.FromMilliseconds(next), DictationSession.NextStreamAfter(TimeSpan.FromMilliseconds(took)));
    }

    [Fact]
    public async Task Live_recognitions_are_marked_and_the_parts_own_is_not()
    {
        var rig = new Rig();
        rig.Engine.CanStream = true;

        rig.Host.PressHotkey();
        SpeakAndStream(rig);
        rig.Mic.Hear(0.1f);
        rig.Host.PressHotkey();
        await rig.Session.Pending!;

        Assert.Equal([true, false], rig.Engine.Requests.Select(r => r.Live));
    }

    [Theory]
    [InlineData(7, true)]
    [InlineData(4, false)]
    public void With_live_words_a_long_part_ends_at_a_short_pause(int seconds, bool cut)
    {
        var rig = new Rig();
        rig.Engine.CanStream = true;

        rig.Host.PressHotkey();
        for (var i = 0; i < seconds * 10; i++)
        {
            rig.Now += TimeSpan.FromMilliseconds(100);
            rig.Mic.Hear(0.1f);
            rig.Session.Tick();
        }
        rig.Now += DictationSession.ShortPauseEndsPart + TimeSpan.FromMilliseconds(50);
        rig.Session.Tick();

        Assert.Equal(cut, string.Join(' ', rig.Host.Typed).EndsWith("request.", StringComparison.Ordinal));
        Assert.Equal(DictationSession.State.Listening, rig.Session.Current);
    }

    [Fact]
    public void Without_fast_recognition_nothing_is_recognised_before_a_pause()
    {
        var rig = new Rig();

        rig.Host.PressHotkey();
        SpeakAndStream(rig);
        SpeakAndStream(rig);

        Assert.Empty(rig.Engine.Requests);
    }

    [Theory]
    [InlineData("", "один два", 0)]
    [InlineData("один два", "один два три", 2)]
    [InlineData("ένα δύο", "ένα δύο τρία", 2)]
    [InlineData("אחת שתיים", "אחת שתיים שלוש", 2)]
    [InlineData("واحد اثنان", "واحد اثنان ثلاثة", 2)]
    [InlineData("하나 둘", "하나 둘 셋", 2)]
    [InlineData("один два", "один два", 1)]
    [InlineData("один дво", "один два три", 1)]
    public void Only_words_before_the_latest_last_one_can_be_agreed_on(string previous, string latest, int agreed)
    {
        string[] Words(string s) => s.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(agreed, LiveWords.Agreed(Words(previous), Words(latest)));
    }

    [Fact]
    public async Task Held_while_speaking_it_types_on_letting_go()
    {
        var rig = new Rig();

        rig.Host.HoldHotkey();
        Assert.Equal(DictationSession.State.Listening, rig.Session.Current);
        rig.Mic.Hear(0.1f);
        rig.Now += DictationSession.HoldToTalk;
        rig.Host.LetGo();
        await rig.Session.Pending!;

        Assert.Equal(["Закинул pull request."], rig.Host.Typed);
    }

    [Fact]
    public void A_short_press_keeps_listening_hands_free()
    {
        var rig = new Rig();

        rig.Host.HoldHotkey();
        rig.Now += DictationSession.HoldToTalk - TimeSpan.FromMilliseconds(100);
        rig.Host.LetGo();

        Assert.Equal(DictationSession.State.Listening, rig.Session.Current);
    }

    [Fact]
    public void Keys_that_turn_out_to_be_another_shortcut_throw_the_recording_away()
    {
        var rig = new Rig();

        rig.Host.HoldHotkey();
        rig.Now += TimeSpan.FromSeconds(1);
        rig.Host.LetGo(interrupted: true);

        Assert.Equal(DictationSession.State.Idle, rig.Session.Current);
        Assert.False(rig.Mic.IsRecording);
        Assert.Empty(rig.Host.Typed);
    }

    [Fact]
    public async Task A_hands_free_recording_stops_on_the_next_press_even_if_held()
    {
        var rig = new Rig();

        rig.Host.PressHotkey();
        rig.Mic.Hear(0.1f);
        rig.Host.HoldHotkey();
        rig.Now += TimeSpan.FromSeconds(2);
        rig.Host.LetGo(interrupted: true);
        await rig.Session.Pending!;

        Assert.Equal(["Закинул pull request."], rig.Host.Typed);
    }

    private static async Task SayAPartAsync(Rig rig)
    {
        rig.Mic.Hear(0.1f);
        rig.Now += DictationSession.PartAfter + TimeSpan.FromSeconds(1);
        rig.Mic.Hear(0.1f);
        rig.Now += DictationSession.PauseEndsPart + TimeSpan.FromMilliseconds(100);
        rig.Session.Tick();
        await rig.Session.Pending!;
    }

    private static void PauseBrieflyAfterAPart(Rig rig)
    {
        rig.Mic.Hear(0.1f);
        rig.Now += DictationSession.PartAfter + TimeSpan.FromSeconds(1);
        rig.Mic.Hear(0.1f);
        rig.Now += DictationSession.EarlyAfter + TimeSpan.FromMilliseconds(50);
        rig.Session.Tick();
    }

    [Fact]
    public async Task A_part_is_recognised_while_the_pause_is_still_going_on()
    {
        var rig = new Rig();
        rig.Engine.Answers.Enqueue("Первая часть.");

        rig.Host.PressHotkey();
        PauseBrieflyAfterAPart(rig);
        Assert.Single(rig.Engine.Requests);
        Assert.Empty(rig.Host.Typed);

        rig.Now += DictationSession.PauseEndsPart;
        rig.Session.Tick();
        await rig.Session.Pending!;

        Assert.Equal(["Первая часть."], rig.Host.Typed);
        Assert.Single(rig.Engine.Requests);
    }

    [Fact]
    public async Task Speech_that_resumes_drops_the_early_text_but_keeps_its_audio()
    {
        var rig = new Rig();

        rig.Host.PressHotkey();
        PauseBrieflyAfterAPart(rig);
        rig.Mic.Hear(0.1f);
        rig.Session.Tick();
        Assert.True(rig.Engine.Tokens[0].IsCancellationRequested);

        rig.Host.PressHotkey();
        await rig.Session.Pending!;

        var part = rig.Mic.Recorded.Length;
        Assert.Equal([part, part * 2], rig.Engine.PcmLengths);
        Assert.Single(rig.Host.Typed);
    }

    [Fact]
    public async Task Letting_go_after_a_pause_types_the_early_text_without_another_pass()
    {
        var rig = new Rig();

        rig.Host.HoldHotkey();
        PauseBrieflyAfterAPart(rig);
        rig.Mic.Recorded = new float[16000];
        rig.Host.LetGo();
        await rig.Session.Pending!;

        Assert.Equal(["Закинул pull request."], rig.Host.Typed);
        Assert.Single(rig.Engine.Requests);
    }

    [Fact]
    public async Task Room_noise_between_phrases_still_ends_a_part()
    {
        var rig = new Rig();
        rig.Engine.Answers.Enqueue("Первая часть.");

        rig.Host.PressHotkey();
        rig.Mic.Hear(0.2f);
        rig.Now += DictationSession.PartAfter + TimeSpan.FromSeconds(1);
        rig.Mic.Hear(0.2f);
        for (var i = 0; i < 16; i++)
        {
            rig.Now += TimeSpan.FromMilliseconds(50);
            rig.Mic.Report(0.03f);
        }
        rig.Session.Tick();
        await rig.Session.Pending!;

        Assert.Equal(["Первая часть."], rig.Host.Typed);
        Assert.Equal(DictationSession.State.Listening, rig.Session.Current);
    }

    [Fact]
    public async Task A_long_hands_free_dictation_is_typed_part_by_part_while_it_goes_on()
    {
        var rig = new Rig();
        rig.Engine.Answers.Enqueue("Первая часть.");
        rig.Engine.Answers.Enqueue("Вторая часть.");

        rig.Host.PressHotkey();
        await SayAPartAsync(rig);

        Assert.Equal(["Первая часть."], rig.Host.Typed);
        Assert.Equal(DictationSession.State.Listening, rig.Session.Current);

        rig.Mic.Hear(0.1f);
        rig.Host.PressHotkey();
        await rig.Session.Pending!;

        Assert.Equal(["Первая часть.", "Вторая часть."], rig.Host.Typed);
        Assert.Equal("Первая часть.", rig.Engine.LastRequest!.PreviousText);
    }

    [Fact]
    public async Task The_language_heard_in_the_first_part_is_kept_for_the_rest_of_the_dictation()
    {
        var rig = new Rig();
        rig.Engine.Answers.Enqueue("First part.");
        rig.Engine.Answers.Enqueue("Second part.");
        rig.Engine.HeardLanguage = "en";

        rig.Host.PressHotkey();
        await SayAPartAsync(rig);
        rig.Mic.Hear(0.1f);
        rig.Host.PressHotkey();
        await rig.Session.Pending!;

        Assert.Equal(["ru", "en"], rig.Engine.Requests[0].Languages);
        Assert.Equal("en", rig.Engine.Requests[1].Language);
        Assert.Equal(["en"], rig.Engine.Requests[1].Languages);

        rig.Host.PressHotkey();
        rig.Mic.Hear(0.1f);
        rig.Host.PressHotkey();
        await rig.Session.Pending!;
        Assert.Equal(["ru", "en"], rig.Engine.Requests[2].Languages);
    }

    [Fact]
    public async Task While_the_hotkey_is_held_parts_wait_and_are_typed_on_letting_go()
    {
        var rig = new Rig();
        rig.Engine.Answers.Enqueue("Первая часть.");
        rig.Engine.Answers.Enqueue("Вторая часть.");

        rig.Host.HoldHotkey();
        await SayAPartAsync(rig);
        Assert.Empty(rig.Host.Typed);
        Assert.Equal("Первая часть.", rig.Badge.Heard);

        rig.Mic.Hear(0.1f);
        rig.Host.LetGo();
        await rig.Session.Pending!;

        Assert.Equal(["Первая часть. Вторая часть."], rig.Host.Typed);
    }

    [Fact]
    public async Task Esc_keeps_the_parts_already_typed()
    {
        var rig = new Rig();
        rig.Engine.Answers.Enqueue("Первая часть.");

        rig.Host.PressHotkey();
        await SayAPartAsync(rig);
        rig.Host.PressEscape();

        Assert.Equal(["Первая часть."], rig.Host.Typed);
        Assert.Equal(DictationSession.State.Idle, rig.Session.Current);
    }

    [Fact]
    public void A_short_quiet_moment_does_not_cut_a_part()
    {
        var rig = new Rig();

        rig.Host.PressHotkey();
        rig.Mic.Hear(0.1f);
        rig.Now += DictationSession.PartAfter - DictationSession.PauseEndsPart - TimeSpan.FromMilliseconds(200);
        rig.Mic.Hear(0.1f);
        rig.Now += DictationSession.PauseEndsPart + TimeSpan.FromMilliseconds(100);
        rig.Session.Tick();

        Assert.Equal(0, rig.Mic.Taken);
    }

    [Fact]
    public void Esc_while_listening_throws_the_recording_away()
    {
        var rig = new Rig();

        rig.Host.PressHotkey();
        rig.Host.PressEscape();

        Assert.Equal(DictationSession.State.Idle, rig.Session.Current);
        Assert.False(rig.Mic.IsRecording);
        Assert.False(rig.Host.DictationActive);
        Assert.Empty(rig.Host.Typed);
        Assert.Equal("hidden", rig.Badge.State);
    }

    [Fact]
    public async Task Esc_while_transcribing_cancels_it()
    {
        var rig = new Rig();
        rig.Engine.Answering = new TaskCompletionSource<string>();

        rig.Host.PressHotkey();
        rig.Mic.Hear(0.1f);
        rig.Host.PressHotkey();
        Assert.Equal(DictationSession.State.Transcribing, rig.Session.Current);
        Assert.True(rig.Host.DictationActive);
        rig.Host.PressEscape();
        await rig.Session.Pending!;

        Assert.Empty(rig.Host.Typed);
        Assert.Equal(DictationSession.State.Idle, rig.Session.Current);
        Assert.False(rig.Host.DictationActive);
        Assert.Equal(0, rig.Engine.Holding);
    }

    [Fact]
    public async Task The_model_is_held_from_the_first_word_until_the_last_part_is_typed()
    {
        var rig = new Rig();
        rig.Engine.Answering = new TaskCompletionSource<string>();

        rig.Host.PressHotkey();
        Assert.Equal(1, rig.Engine.Holding);
        rig.Mic.Hear(0.1f);
        rig.Host.PressHotkey();
        Assert.Equal(1, rig.Engine.Holding);

        rig.Engine.Answering.SetResult("Готово.");
        await rig.Session.Pending!;
        Assert.Equal(0, rig.Engine.Holding);
    }

    [Fact]
    public void Cancelling_a_recording_lets_the_model_go()
    {
        var rig = new Rig();

        rig.Host.PressHotkey();
        rig.Host.PressEscape();

        Assert.Equal(0, rig.Engine.Holding);
    }

    [Fact]
    public async Task A_dead_microphone_lets_the_model_go()
    {
        var rig = new Rig();

        rig.Host.PressHotkey();
        rig.Mic.Recorded = new float[16000];
        rig.Host.PressHotkey();
        await (rig.Session.Pending ?? Task.CompletedTask);

        Assert.Equal(DictationSession.State.Idle, rig.Session.Current);
        Assert.Equal(0, rig.Engine.Holding);
    }

    [Fact]
    public void Disposing_mid_recording_lets_the_model_go()
    {
        var rig = new Rig();

        rig.Host.PressHotkey();
        rig.Session.Dispose();

        Assert.Equal(DictationSession.State.Idle, rig.Session.Current);
        Assert.False(rig.Host.DictationActive);
        Assert.Equal(0, rig.Engine.Holding);
    }

    [Fact]
    public async Task A_press_while_transcribing_does_not_start_another_recording()
    {
        var rig = new Rig();
        rig.Engine.Answering = new TaskCompletionSource<string>();

        rig.Host.PressHotkey();
        rig.Mic.Hear(0.1f);
        rig.Host.PressHotkey();
        rig.Host.PressHotkey();

        Assert.Equal(1, rig.Mic.Starts);
        rig.Engine.Answering.SetResult("Готово.");
        await rig.Session.Pending!;
        Assert.Equal(["Готово."], rig.Host.Typed);
    }

    [Fact]
    public async Task Text_for_a_field_that_lost_focus_goes_to_the_clipboard()
    {
        var rig = new Rig();

        rig.Host.PressHotkey();
        rig.Mic.Hear(0.1f);
        rig.Host.Focused = "telegram";
        rig.Host.PressHotkey();
        await rig.Session.Pending!;

        Assert.Empty(rig.Host.Typed);
        Assert.Equal(["Закинул pull request."], rig.Host.Copied);
        Assert.Single(rig.Host.Reports);
        Assert.Equal("message", rig.Badge.State);
    }

    [Fact]
    public async Task A_dictation_started_while_the_last_one_is_copied_keeps_its_own_state()
    {
        var rig = new Rig();
        rig.Host.Copying = new TaskCompletionSource<bool>();

        rig.Host.PressHotkey();
        rig.Mic.Hear(0.1f);
        rig.Host.Focused = "telegram";
        rig.Host.PressHotkey();
        var stopping = rig.Session.Pending!;
        Assert.Equal(["Закинул pull request."], rig.Host.Copied);
        Assert.False(stopping.IsCompleted);

        rig.Host.Target = "telegram";
        rig.Host.PressHotkey();
        Assert.Equal(DictationSession.State.Listening, rig.Session.Current);

        rig.Host.Copying.SetResult(true);
        await stopping;

        Assert.Equal(DictationSession.State.Listening, rig.Session.Current);
        Assert.True(rig.Mic.IsRecording);
        Assert.Equal("listening", rig.Badge.State);
        Assert.Single(rig.Host.Reports);
    }

    [Fact]
    public void A_password_field_never_starts_a_recording()
    {
        var rig = new Rig();
        rig.Host.Blocked = "password field";

        rig.Host.PressHotkey();

        Assert.Equal(DictationSession.State.Idle, rig.Session.Current);
        Assert.Equal(0, rig.Mic.Starts);
        Assert.Equal(["password field"], rig.Host.Reports);
    }

    [Fact]
    public void Without_a_model_it_says_so_and_does_not_open_the_microphone()
    {
        var rig = new Rig();
        rig.Engine.HasModel = false;

        rig.Host.PressHotkey();

        Assert.Equal(0, rig.Mic.Starts);
        Assert.Equal(0, rig.Engine.Prepared);
        Assert.Equal("message", rig.Badge.State);
    }

    [Fact]
    public void A_missing_microphone_is_reported()
    {
        var rig = new Rig();
        rig.Mic.StartFails = new AudioCaptureException("no device");

        rig.Host.PressHotkey();

        Assert.Equal(DictationSession.State.Idle, rig.Session.Current);
        Assert.Contains(rig.Host.Reports, r => r.Contains("no device"));
        Assert.False(rig.Host.DictationActive);
    }

    [Fact]
    public void Before_macOS_has_asked_it_raises_the_permission_dialog_instead_of_recording()
    {
        var rig = new Rig();
        rig.Mic.Access = MicrophoneAccess.NotAsked;

        rig.Host.PressHotkey();

        Assert.Equal(1, rig.Mic.Requests);
        Assert.Equal(0, rig.Mic.Starts);
        Assert.Equal(DictationSession.State.Idle, rig.Session.Current);
        Assert.Equal("message", rig.Badge.State);
    }

    [Fact]
    public void A_denied_microphone_opens_its_settings_and_does_not_record()
    {
        var rig = new Rig();
        rig.Mic.Access = MicrophoneAccess.Denied;

        rig.Host.PressHotkey();

        Assert.Equal(1, rig.Mic.SettingsOpened);
        Assert.Equal(0, rig.Mic.Starts);
        Assert.Single(rig.Host.Reports);
    }

    [Fact]
    public async Task A_microphone_that_gives_only_zeros_is_reported_and_nothing_is_typed()
    {
        var rig = new Rig();
        rig.Mic.Recorded = new float[16000 * 2];

        rig.Host.PressHotkey();
        rig.Mic.Hear(0f);
        rig.Host.PressHotkey();
        await rig.Session.Pending!;

        Assert.Empty(rig.Host.Typed);
        Assert.Null(rig.Engine.LastRequest);
        Assert.Single(rig.Host.Reports);
    }

    [Fact]
    public async Task Nothing_heard_types_nothing()
    {
        var rig = new Rig();
        rig.Engine.Answer = "";

        await rig.DictateAsync();

        Assert.Empty(rig.Host.Typed);
        Assert.Equal("message", rig.Badge.State);
    }

    [Fact]
    public void Turned_off_the_hotkey_does_nothing()
    {
        var rig = new Rig { Enabled = false };

        rig.Host.PressHotkey();

        Assert.Equal(DictationSession.State.Idle, rig.Session.Current);
        Assert.Equal(0, rig.Mic.Starts);
    }

    [Fact]
    public async Task A_click_after_a_part_is_not_sent_to_the_model()
    {
        var rig = new Rig();
        rig.Engine.Answers.Enqueue("Первая часть.");
        rig.Engine.Answers.Enqueue("Thank you.");

        rig.Host.PressHotkey();
        await SayAPartAsync(rig);
        rig.Mic.Report(0f);
        rig.Mic.Report(0.3f);
        rig.Mic.Report(0f);
        rig.Now += TimeSpan.FromSeconds(1);
        rig.Host.PressHotkey();
        await rig.Session.Pending!;

        Assert.Equal(["Первая часть."], rig.Host.Typed);
        Assert.Single(rig.Engine.Requests);
    }

    [Fact]
    public async Task The_quiet_after_the_last_word_is_cut_off_before_recognition()
    {
        var rig = new Rig();
        rig.Mic.Recorded = Speech(3);

        rig.Host.HoldHotkey();
        rig.Mic.Hear(0.1f);
        rig.Now += TimeSpan.FromSeconds(1);
        rig.Mic.Hear(0.1f);
        rig.Now += TimeSpan.FromSeconds(2);
        rig.Host.LetGo();
        await rig.Session.Pending!;

        Assert.Equal([16000 * 3 - 16000 * 16 / 10], rig.Engine.PcmLengths);
    }

    [Fact]
    public async Task Long_silence_stops_the_recording_by_itself()
    {
        var rig = new Rig();

        rig.Mic.Recorded = Speech(61);
        rig.Host.PressHotkey();
        rig.Mic.Hear(0.1f);
        rig.Now += DictationSession.MaxSilence - TimeSpan.FromSeconds(1);
        rig.Session.Tick();
        Assert.Equal(DictationSession.State.Listening, rig.Session.Current);

        rig.Now += TimeSpan.FromSeconds(2);
        rig.Session.Tick();
        await rig.Session.Pending!;

        Assert.Equal(DictationSession.State.Idle, rig.Session.Current);
        Assert.Single(rig.Host.Typed);
    }

    [Fact]
    public async Task The_next_dictation_into_the_same_field_continues_the_last_one()
    {
        var rig = new Rig();

        await rig.DictateAsync();
        Assert.Null(rig.Engine.LastRequest!.PreviousText);

        await rig.DictateAsync();
        Assert.Equal("Закинул pull request.", rig.Engine.LastRequest!.PreviousText);

        rig.Host.Target = rig.Host.Focused = "telegram";
        await rig.DictateAsync();
        Assert.Null(rig.Engine.LastRequest!.PreviousText);
    }

    [Fact]
    public async Task A_dictation_that_lost_its_field_is_still_in_the_history()
    {
        var rig = new Rig();
        rig.Host.PressHotkey();
        rig.Mic.Hear(0.1f);
        rig.Host.Focused = "telegram";
        rig.Host.PressHotkey();
        await rig.Session.Pending!;

        Assert.Empty(rig.Host.Typed);
        Assert.Equal(["Закинул pull request."], rig.Session.History.Recent());
    }

    [Fact]
    public async Task What_was_typed_before_the_caret_is_the_context()
    {
        var rig = new Rig();
        rig.Host.Before = "Вчера я сказал коллеге, что ";

        await rig.DictateAsync();
        Assert.Equal("Вчера я сказал коллеге, что", rig.Engine.LastRequest!.PreviousText);

        rig.Host.Before = "Новая строка";
        await rig.DictateAsync();
        Assert.Equal("Новая строка", rig.Engine.LastRequest!.PreviousText);
    }
}

public class DictationHistoryTests
{
    [Fact]
    public void Keeps_the_text_half_an_hour_newest_first()
    {
        var now = new DateTime(2026, 11, 7, 12, 0, 0, DateTimeKind.Utc);
        var history = new DictationHistory(() => now);

        history.Add("Первая.");
        now += TimeSpan.FromMinutes(10);
        history.Add("Вторая.");
        Assert.Equal(["Вторая.", "Первая."], history.Recent());

        now += DictationHistory.Keep - TimeSpan.FromMinutes(5);
        Assert.Equal(["Вторая."], history.Recent());

        now += TimeSpan.FromMinutes(10);
        Assert.Empty(history.Recent());
    }
}

public class DictationInsertTests
{
    private static FakeInputBackend Backend() => new FakeInputBackend(new TableCorrector()).Focused();

    [Theory]
    [InlineData("Я думаю, что", "Мы пойдём.", " мы пойдём.")]
    [InlineData("Νομίζω ότι", "Θα πάμε.", " θα πάμε.")]
    [InlineData("Je pense que", "Nous irons.", " nous irons.")]
    [InlineData("Կարծում եմ, որ", "Մենք կգնանք։", " մենք կգնանք։")]
    [InlineData("אני חושב", "נלך מחר.", " נלך מחר.")]
    [InlineData("أعتقد أننا", "سنذهب غدا.", " سنذهب غدا.")]
    [InlineData("제 생각에는", "내일 갈게요.", " 내일 갈게요.")]
    public void Text_dictated_mid_sentence_continues_it(string typed, string dictated, string landed)
    {
        var backend = Backend();
        backend.Type(typed);

        Assert.True(backend.InsertDictatedText(dictated));

        Assert.Equal((0, landed), backend.Injected.Single());
        Assert.Equal(typed + landed, backend.DictationTextBefore());
    }

    [Fact]
    public void A_second_dictated_part_waits_for_the_first_paste_to_finish()
    {
        var backend = Backend();
        var first = new TaskCompletionSource<bool>();
        backend.HeldReplaces.Enqueue(first);

        Assert.True(backend.InsertDictatedText("Первая часть."));
        Assert.True(backend.InsertDictatedText("Вторая часть."));
        Assert.Equal(["Первая часть."], backend.ReplacesStarted);
        Assert.Equal("Первая часть. Вторая часть.", backend.DictationTextBefore());

        first.SetResult(true);

        Assert.Equal(["Первая часть.", " Вторая часть."], backend.ReplacesStarted);
    }

    [Fact]
    public void The_correction_hotkey_takes_the_dictation_back_and_retypes_it()
    {
        var backend = Backend();
        backend.Type("Итак,");
        backend.InsertDictatedText("Первая часть.");
        backend.InsertDictatedText("Вторая часть.");

        backend.PressHotkey();
        Assert.Equal((" первая часть. Вторая часть.".Length, ""), backend.Injected[^1]);
        Assert.Equal("Итак,", backend.DictationTextBefore());

        backend.PressHotkey();
        Assert.Equal((0, " первая часть. Вторая часть."), backend.Injected[^1]);
        Assert.Equal("Итак, первая часть. Вторая часть.", backend.DictationTextBefore());
    }

    [Fact]
    public void A_misheard_word_retyped_in_latin_joins_the_glossary()
    {
        var backend = Backend();
        var learned = new List<string>();
        backend.GlossaryTermSelected += learned.Add;
        backend.InsertDictatedText("Поправь конфиг для Кубнетис.");

        foreach (var _ in "Кубнетис.")
            backend.Backspace();
        backend.Type("Kubernetes ");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal(["Kubernetes|кубнетис"], learned);
    }

    [Fact]
    public void After_the_caret_moves_a_retyped_word_teaches_nothing()
    {
        var backend = Backend();
        var learned = new List<string>();
        backend.GlossaryTermSelected += learned.Add;
        backend.InsertDictatedText("Поправь конфиг для Кубнетис.");

        backend.DiscardLine();
        backend.Type("Kubernetes ");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Empty(learned);
    }

    [Fact]
    public void A_key_typed_after_the_dictation_keeps_it()
    {
        var backend = Backend();
        backend.InsertDictatedText("Готово.");
        backend.Type(" ok");
        var injected = backend.Injected.Count;

        backend.PressHotkey();

        Assert.DoesNotContain(backend.Injected.Skip(injected), i => i.Text.Length == 0);
    }

    [Fact]
    public async Task The_glossary_hotkey_hands_over_the_selected_term()
    {
        var backend = Backend().Listening();
        var terms = new List<string>();
        backend.GlossaryTermSelected += terms.Add;

        backend.Selection = "  Kubernetes ";
        await backend.RunSelectionAction(Lapsus.Core.Text.SelectionAction.AddToGlossary);
        backend.Selection = "Two lines\nare not a term";
        await backend.RunSelectionAction(Lapsus.Core.Text.SelectionAction.AddToGlossary);

        Assert.Equal(["Kubernetes"], terms);
        Assert.Empty(backend.Injected);
        Assert.Equal(2, backend.Diagnostics.Count);
    }
}

