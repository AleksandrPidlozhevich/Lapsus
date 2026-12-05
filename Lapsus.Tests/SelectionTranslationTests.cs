using Lapsus.Core.Input;
using Lapsus.Core.Text;

namespace Lapsus.Tests;

public class SelectionTranslationTests
{
    // Answers at once unless a test holds it; remembers what it was asked and for which app.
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

    private static (FakeInputBackend Backend, Translator Translator) Rig(Func<string, string>? translate = null)
    {
        var translator = new Translator(translate ?? (text => text == "Привіт" ? "Hello" : $"EN[{text}]"));
        var backend = new FakeInputBackend(new ScriptedCorrector("a", "b")).Listening().Focused();
        backend.Translator = translator;
        return (backend, translator);
    }

    [Fact]
    public async Task A_selection_is_replaced_by_its_translation_for_the_app_it_is_in()
    {
        var (backend, translator) = Rig();
        backend.Selection = "Привіт";

        await backend.RunSelectionAction(SelectionAction.Translate);

        Assert.Equal(["Hello"], backend.Pasted);
        Assert.Equal(("Привіт", "TestApp"), Assert.Single(translator.Asked));
    }

    [Fact]
    public async Task Pressed_again_on_the_translation_it_puts_the_original_back()
    {
        var (backend, translator) = Rig();
        backend.Selection = "Привіт";
        await backend.RunSelectionAction(SelectionAction.Translate);

        backend.Selection = "Hello ";
        await backend.RunSelectionAction(SelectionAction.Translate);

        Assert.Equal(["Hello", "Привіт "], backend.Pasted);
        Assert.Single(translator.Asked);
    }

    [Fact]
    public async Task With_nothing_selected_the_typed_line_is_translated_in_place_and_back()
    {
        var (backend, translator) = Rig();
        backend.Type("Привіт");

        await backend.RunSelectionAction(SelectionAction.Translate);
        await backend.RunSelectionAction(SelectionAction.Translate);

        Assert.Equal([(6, "Hello"), (5, "Привіт")], backend.Injected);
        Assert.Empty(backend.Pasted);
        Assert.Single(translator.Asked);
    }

    [Fact]
    public async Task A_key_typed_while_the_line_is_translated_keeps_the_line_as_it_is()
    {
        var (backend, translator) = Rig();
        translator.Holding = new TaskCompletionSource<string?>();
        backend.Type("Привіт");

        var pending = backend.RunSelectionAction(SelectionAction.Translate);
        backend.Type("!");
        translator.Holding.SetResult("Hello");
        await pending;

        Assert.Empty(backend.Injected);
    }

    [Fact]
    public async Task Show_translation_raises_it_for_the_window_and_changes_nothing()
    {
        var (backend, _) = Rig();
        backend.Selection = "Привіт";
        TranslationShownEventArgs? shown = null;
        backend.TranslationShown += (_, e) => shown = e;

        await backend.RunSelectionAction(SelectionAction.ShowTranslation);

        Assert.Equal(("Привіт", "Hello"), (shown?.Source, shown?.Translation));
        Assert.Empty(backend.Pasted);
        Assert.Empty(backend.Injected);
    }

    [Fact]
    public async Task Without_a_model_or_when_it_fails_nothing_is_changed_and_it_says_why()
    {
        var (backend, translator) = Rig();
        backend.Selection = "Привіт";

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
}
