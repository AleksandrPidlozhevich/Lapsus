using Lapsus.Core.Input;
using Lapsus.Core.Text;

namespace Lapsus.Tests;

public class SelectionTranslationTests
{
    private sealed class Translator(Func<string, string> translate) : ITextTranslator
    {
        public readonly List<(string Text, string? App)> Asked = [];
        public TaskCompletionSource<string?>? Holding;
        public Exception? Fails;

        public Task<string?> TranslateAsync(string text, string? app = null, CancellationToken cancellationToken = default)
        {
            Asked.Add((text, app));
            if (Fails is not null)
                return Task.FromException<string?>(Fails);
            return Holding?.Task ?? Task.FromResult<string?>(translate(text));
        }
    }

    private static readonly Dictionary<string, string> Greetings = new()
    {
        ["Привіт"] = "Hello", ["Bonjour"] = "Hello", ["こんにちは"] = "Hello", ["שלום"] = "Hello", ["Γεια σου"] = "Hello",
    };

    private static (FakeInputBackend Backend, Translator Translator) Rig(Func<string, string>? translate = null)
    {
        var translator = new Translator(translate ?? (text => Greetings.TryGetValue(text, out var hello) ? hello : $"EN[{text}]"));
        var backend = new FakeInputBackend(new ScriptedCorrector("a", "b")).Listening().Focused();
        backend.Translator = translator;
        return (backend, translator);
    }

    [Theory]
    [InlineData("Привіт")]
    [InlineData("こんにちは")]
    [InlineData("שלום")]
    public async Task A_selection_is_replaced_by_its_translation_for_the_app_it_is_in(string text)
    {
        var (backend, translator) = Rig();
        backend.Selection = text;

        await backend.RunSelectionAction(SelectionAction.Translate);

        Assert.Equal(["Hello"], backend.Pasted);
        Assert.Equal((text, "TestApp"), Assert.Single(translator.Asked));
    }

    [Theory]
    [InlineData("Bonjour")]
    [InlineData("Γεια σου")]
    public async Task Pressed_again_on_the_translation_it_puts_the_original_back(string text)
    {
        var (backend, translator) = Rig();
        backend.Selection = text;
        await backend.RunSelectionAction(SelectionAction.Translate);

        backend.Selection = "Hello ";
        await backend.RunSelectionAction(SelectionAction.Translate);

        Assert.Equal(["Hello", text + " "], backend.Pasted);
        Assert.Single(translator.Asked);
    }

    [Theory]
    [InlineData("Привіт")]
    [InlineData("Bonjour")]
    [InlineData("שלום")]
    public async Task With_nothing_selected_the_typed_line_is_translated_in_place_and_back(string text)
    {
        var (backend, translator) = Rig();
        backend.Type(text);

        await backend.RunSelectionAction(SelectionAction.Translate);
        await backend.RunSelectionAction(SelectionAction.Translate);

        Assert.Equal([(text.Length, "Hello"), (5, text)], backend.Injected);
        Assert.Empty(backend.Pasted);
        Assert.Single(translator.Asked);
    }

    [Fact]
    public async Task A_key_typed_while_the_line_is_translated_keeps_the_line_as_it_is()
    {
        var (backend, translator) = Rig();
        translator.Holding = new TaskCompletionSource<string?>();
        backend.Type("Γεια σου");

        var pending = backend.RunSelectionAction(SelectionAction.Translate);
        backend.Type("!");
        translator.Holding.SetResult("Hello");
        await pending;

        Assert.Empty(backend.Injected);
    }

    [Theory]
    [InlineData("こんにちは")]
    [InlineData("Bonjour")]
    public async Task Show_translation_raises_it_for_the_window_and_changes_nothing(string text)
    {
        var (backend, _) = Rig();
        backend.Selection = text;
        TranslationShownEventArgs? shown = null;
        backend.TranslationShown += (_, e) => shown = e;

        await backend.RunSelectionAction(SelectionAction.ShowTranslation);

        Assert.Equal((text, "Hello"), (shown?.Source, shown?.Translation));
        Assert.Empty(backend.Pasted);
        Assert.Empty(backend.Injected);
    }

    [Fact]
    public async Task Translate_on_read_only_text_shows_it_in_the_window_instead_of_pasting()
    {
        var (backend, _) = Rig();
        backend.Selection = "Bonjour";
        backend.SelectionReadOnly = true;
        TranslationShownEventArgs? shown = null;
        backend.TranslationShown += (_, e) => shown = e;

        await backend.RunSelectionAction(SelectionAction.Translate);

        Assert.Equal("Hello", shown?.Translation);
        Assert.Empty(backend.Pasted);
    }

    [Fact]
    public async Task The_translation_is_recognised_when_the_app_copies_it_back_with_other_line_breaks()
    {
        var (backend, translator) = Rig(_ => "Hello\nGood day");
        backend.Selection = "Bonjour\nBonne journée";
        await backend.RunSelectionAction(SelectionAction.Translate);

        backend.Selection = "Hello\r\nGood day\r\n";
        await backend.RunSelectionAction(SelectionAction.Translate);

        Assert.Single(translator.Asked);
        Assert.StartsWith("Bonjour\nBonne journée", backend.Pasted[1]);
    }

    [Fact]
    public async Task Moving_to_another_window_while_it_translates_shows_it_instead_of_pasting_there()
    {
        var (backend, translator) = Rig();
        translator.Holding = new TaskCompletionSource<string?>();
        backend.Selection = "Bonjour";
        TranslationShownEventArgs? shown = null;
        backend.TranslationShown += (_, e) => shown = e;

        var pending = backend.RunSelectionAction(SelectionAction.Translate);
        backend.MoveFocus(new FakeFocus(2, 1));
        translator.Holding.SetResult("Hello");
        await pending;

        Assert.Empty(backend.Pasted);
        Assert.Equal("Hello", shown?.Translation);
    }

    [Fact]
    public async Task A_paste_the_app_never_reads_falls_back_to_the_window()
    {
        var (backend, _) = Rig();
        backend.Selection = "Bonjour";
        backend.PasteIgnored = true;
        TranslationShownEventArgs? shown = null;
        backend.TranslationShown += (_, e) => shown = e;

        await backend.RunSelectionAction(SelectionAction.Translate);

        Assert.Equal(("Bonjour", "Hello"), (shown?.Source, shown?.Translation));
    }

    [Fact]
    public async Task Without_a_model_or_when_it_fails_nothing_is_changed_and_it_says_why()
    {
        var (backend, translator) = Rig();
        backend.Selection = "שלום";

        translator.Fails = new InvalidOperationException("boom");
        await backend.RunSelectionAction(SelectionAction.Translate);
        Assert.Contains(backend.Diagnostics, d => d.Contains("boom"));

        backend.Translator = null;
        await backend.RunSelectionAction(SelectionAction.Translate);

        Assert.Empty(backend.Pasted);
        Assert.Equal(2, backend.Diagnostics.Count);
    }

    [Fact]
    public void The_translating_dictation_chord_says_so_and_the_plain_one_does_not()
    {
        var backend = new FakeInputBackend(new ScriptedCorrector("a", "b"))
        {
            DictationHotkey = HotkeyCombo.Encode(0, HotkeyModifiers.Control | HotkeyModifiers.Meta),
            DictationTranslateHotkey = HotkeyCombo.Encode(0, HotkeyModifiers.Control | HotkeyModifiers.Alt)
        };
        var presses = new List<bool>();
        backend.DictationHotkeyPressed += () => presses.Add(backend.DictationTranslates);

        backend.Modifiers(HotkeyModifiers.Control, HotkeyModifiers.Control | HotkeyModifiers.Alt,
            HotkeyModifiers.Control, HotkeyModifiers.None);
        backend.Modifiers(HotkeyModifiers.Control, HotkeyModifiers.Control | HotkeyModifiers.Meta,
            HotkeyModifiers.Control, HotkeyModifiers.None);

        Assert.Equal([true, false], presses);
    }

    [Theory]
    [InlineData(200u, 100u, 200u, "Target")]
    [InlineData(0u, 100u, 200u, "Target")]
    [InlineData(100u, 100u, 200u, "Ourselves")]
    [InlineData(300u, 100u, 200u, "Nobody")]
    public void PastedTextGoesOnlyToItsTarget(uint reader, uint ourselves, uint target, string expected)
    {
        if (!OperatingSystem.IsWindows())
            return;

        Assert.Equal(expected, Lapsus.Input.WindowsClipboard.Decide(reader, ourselves, target).ToString());
    }

    [Theory]
    [InlineData(1u, true)]
    [InlineData(8u, true)]
    [InlineData(13u, true)]
    [InlineData(0xC100u, true)]
    [InlineData(2u, false)]
    [InlineData(14u, false)]
    [InlineData(0x0300u, false)]
    public void SnapshotSkipsHandleFormats(uint format, bool memory)
    {
        if (!OperatingSystem.IsWindows())
            return;

        Assert.Equal(memory, Lapsus.Input.WindowsClipboard.IsMemoryFormat(format));
    }
}
