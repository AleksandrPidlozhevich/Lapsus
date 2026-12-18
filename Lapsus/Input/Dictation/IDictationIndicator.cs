namespace Lapsus.Input.Dictation;

// UI thread, except SetLevel, which may come from any thread
internal interface IDictationIndicator
{
    void ShowListening();

    void SetLevel(float level);

    void ShowHeard(string text);

    void ShowWorking();

    void ShowTranslating();

    void ShowMessage(string message);

    void Hide();
}
