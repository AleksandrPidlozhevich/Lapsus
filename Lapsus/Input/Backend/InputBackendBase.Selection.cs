using Avalonia.Threading;
using Lapsus.Core.Correction;
using Lapsus.Core.Input;
using Lapsus.Core.Layout;
using Lapsus.Core.Text;
using Lapsus.Input.Dictation;
using Lapsus.Localization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Lapsus.Input;

internal abstract partial class InputBackendBase<TFocus>
{
    protected async Task ApplySelectionActionAsync(SelectionAction action)
    {

        if (_selectionActionRunning)
            return;

        if (SelectionBlockedReason() is { } blocked)
        {
            RaiseDiagnostic(blocked);
            return;
        }

        if (action == SelectionAction.Correct && !Corrector.IsReady)
        {
            RaiseDiagnostic(Localizer.Instance[Corrector.PreferAsync ? "Diag_NoModel" : "Diag_NoDictionaries"]);
            return;
        }

        if (action is SelectionAction.Translate or SelectionAction.ShowTranslation)
        {
            if (Translator is null)
            {
                RaiseDiagnostic(Localizer.Instance["Diag_NoTranslationModel"]);
                return;
            }
            Translator.Prepare();
        }

        // A typed line is translated in place; caret moves, clicks and shortcuts clear it, so it never meets a selection.
        if (action == SelectionAction.Translate && TypedLine() is { } line)
        {
            _selectionActionRunning = true;
            try
            {
                await TranslateLineAsync(line).ConfigureAwait(true);
            }
            finally
            {
                _selectionActionRunning = false;
            }
            return;
        }

        _selectionActionRunning = true;
        try
        {
            string? selection;
            try
            {
                selection = await CopySelectionAsync().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                RaiseDiagnosticFormat("Diag_ClipboardFailed", ex.Message);
                return;
            }

            if (string.IsNullOrWhiteSpace(selection))
            {
                RaiseDiagnosticFormat("Diag_NoSelection", ForegroundAppName());
                return;
            }

            try
            {
                if (action == SelectionAction.AddToGlossary)
                {
                    AddSelectionToGlossary(selection);
                    return;
                }

                if (action is SelectionAction.Translate or SelectionAction.ShowTranslation)
                {
                    await TranslateSelectionAsync(selection, show: action == SelectionAction.ShowTranslation)
                        .ConfigureAwait(true);
                    return;
                }

                if (action != SelectionAction.Correct)
                {
                    await ApplySelectionTransformAsync(action, selection).ConfigureAwait(true);
                    return;
                }

                var layouts = ReadLayouts();
                var generation = _asyncCorrectionGeneration;
                var request = BeginModelRequest();
                var hints = new CorrectionHints(Cancellation: request.Token);
                (PhraseCorrection Phrase, InstalledLayout? Source) result;
                try
                {
                    result = await Task.Run(
                        () => (Phrase: CorrectWith(selection, layouts.Active, layouts.All, hints),
                            Source: layouts.Active)).ConfigureAwait(true);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                finally
                {
                    EndModelRequest(request);
                }

                if (generation != _asyncCorrectionGeneration)
                    return;

                if (!result.Phrase.Changed)
                {
                    RaiseDiagnosticFormat("Diag_NoChange", Shorten(selection));
                    return;
                }

                if (!await PasteTextAsync(result.Phrase.Corrected).ConfigureAwait(true))
                    return;

                RaiseCorrected(Shorten(selection), Shorten(result.Phrase.Corrected),
                    result.Source?.Target, result.Phrase.TargetLayout);
                SwitchLayoutIfRequested(result.Phrase.TargetLayout, result.Phrase.TargetLayoutId);
                RaiseFixed(result.Phrase.TargetLayout, result.Phrase.TargetLayoutId);
            }
            catch (Exception ex)
            {
                RaiseDiagnosticFormat(Corrector.PreferAsync ? "Diag_NeuralFailed" : "Diag_CorrectionFailed", ex.Message);
            }
        }
        finally
        {

            try
            {
                await RestoreClipboardAsync().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                RaiseDiagnosticFormat("Diag_ClipboardFailed", ex.Message);
            }
            finally
            {
                _selectionActionRunning = false;
            }
        }
    }

    private (string Source, string Result, TFocus Field)? _lastTranslation;

    private async Task TranslateSelectionAsync(string selection, bool show)
    {
        if (!show && _lastTranslation is { } last
            && EqualityComparer<TFocus>.Default.Equals(last.Field, CurrentFocus())
            && string.Equals(selection.Trim(), last.Result.Trim(), StringComparison.Ordinal))
        {
            var original = TranslationPrompt.KeepEdges(selection, last.Source);
            if (await PasteTextAsync(original).ConfigureAwait(true))
            {
                _lastTranslation = null;
                RaiseCorrected(Shorten(selection), Shorten(original), null, null);
            }
            return;
        }

        if (await RunTranslationAsync(selection) is not { } translated)
            return;

        if (show)
        {
            TranslationShown?.Invoke(this, new TranslationShownEventArgs(selection, translated));
            return;
        }

        if (string.Equals(translated, selection, StringComparison.Ordinal))
        {
            RaiseDiagnosticFormat("Diag_NoChange", Shorten(selection));
            return;
        }

        if (!await PasteTextAsync(translated).ConfigureAwait(true))
            return;

        _lastTranslation = (selection, translated, CurrentFocus());
        RaiseCorrected(Shorten(selection), Shorten(translated), null, null);
    }

    private string? TypedLine()
    {
        DropTypingBufferIfIdle();
        var line = _buffer.Segment;
        return string.IsNullOrWhiteSpace(line) ? null : line;
    }

    private async Task TranslateLineAsync(string line)
    {
        if (_lastTranslation is { } last && line.EndsWith(last.Result, StringComparison.Ordinal))
        {
            if (!TryInject(last.Result.Length, last.Source))
                return;
            _lastTranslation = null;
            ReplaceLine(line[..^last.Result.Length] + last.Source);
            RaiseCorrected(Shorten(last.Result), Shorten(last.Source), null, null);
            return;
        }

        // Typing cancels the request, so a result means the line is unchanged.
        if (await RunTranslationAsync(line) is not { } translated)
            return;
        if (string.Equals(translated, line, StringComparison.Ordinal))
        {
            RaiseDiagnosticFormat("Diag_NoChange", Shorten(line));
            return;
        }
        if (!TryInject(line.Length, translated))
            return;
        _lastTranslation = (line, translated, CurrentFocus());
        ReplaceLine(translated);
        RaiseCorrected(Shorten(line), Shorten(translated), null, null);
    }

    private void ReplaceLine(string text)
    {
        ResetTypingBuffer();
        foreach (var ch in text)
            _buffer.Append(ch);
        _committedLength = _buffer.Length;
    }

    // Cancelled by any input that changes the buffer (keys, caret moves, clicks, focus changes).
    private CancellationTokenSource? _translationRequest;

    private void CancelTranslation() => _translationRequest?.Cancel();

    private async Task<string?> RunTranslationAsync(string text)
    {
        var generation = _asyncCorrectionGeneration;
        using var request = _translationRequest = new CancellationTokenSource();
        string? translated;
        try
        {
            translated = await Translator!.TranslateAsync(text, ForegroundProcessName(), request.Token)
                .ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            RaiseDiagnosticFormat("Diag_TranslationFailed", ex.Message);
            return null;
        }
        finally
        {
            if (ReferenceEquals(_translationRequest, request))
                _translationRequest = null;
        }

        if (generation != _asyncCorrectionGeneration || request.IsCancellationRequested)
            return null;
        if (translated is null)
            RaiseDiagnostic(Localizer.Instance["Diag_NoTranslationModel"]);
        return translated;
    }

    private async Task ApplySelectionTransformAsync(SelectionAction action, string selection)
    {

        var (latinTarget, language) = action == SelectionAction.Transliterate
            ? LatinTransliterationTarget()
            : (Script.Cyrillic, null);

        var transformed = SelectionTransforms.Apply(action, selection, latinTarget, language);
        if (string.Equals(transformed, selection, StringComparison.Ordinal))
        {
            RaiseDiagnosticFormat("Diag_NoChange", Shorten(selection));
            return;
        }

        if (!await PasteTextAsync(transformed).ConfigureAwait(true))
            return;

        RaiseCorrected(Shorten(selection), Shorten(transformed), null, null);
    }

    private (Script Script, string? Language) LatinTransliterationTarget()
    {

        switch (PreferredLayout)
        {
            case KeyboardLayout.El: return (Script.Greek, "el");
            case KeyboardLayout.He: return (Script.Hebrew, "he");
            case KeyboardLayout.Ar: return (Script.Arabic, "ar");
        }

        var preferredLanguage = PreferredLayout is { } preferred ? LayoutLanguage.FromKeyboardLayout(preferred) : null;

        Script? other = null;
        foreach (var layout in ReadLayouts().All)
        {
            if (layout.Script == Script.Cyrillic)
                return (Script.Cyrillic, preferredLanguage ?? layout.LanguageCode);

            if (layout.Script is Script.Greek or Script.Hebrew or Script.Arabic)
                other ??= layout.Script;
        }

        return other switch
        {
            Script.Greek => (Script.Greek, "el"),
            Script.Hebrew => (Script.Hebrew, "he"),
            Script.Arabic => (Script.Arabic, "ar"),
            _ => (Script.Cyrillic, preferredLanguage)
        };
    }

    private static string Shorten(string text)
    {
        const int limit = 60;
        var flat = text.ReplaceLineEndings(" ");
        return flat.Length <= limit ? flat : flat[..limit] + "…";
    }
}
