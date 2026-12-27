using Lapsus.Settings;
using Lapsus.Speech;
using Lapsus.Translation;
using Lapsus.ViewModels;

namespace Lapsus.Tests;

public sealed class TranslationSwitchTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"lapsus-translation-{Guid.NewGuid():N}");
    private readonly SettingsStore _store;
    private readonly SpeechModelStore _models;
    private int _changes;

    public TranslationSwitchTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        _models = new SpeechModelStore(directory: Path.Combine(_dir, "models"));
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private TranslationViewModel Card(AppSettings settings) =>
        new(settings, _store, _models, () => _changes++, () => Task.CompletedTask);

    private void InstallModel()
    {
        var model = TranslationModelCatalog.Find(null);
        Directory.CreateDirectory(_models.FolderFor(model));
        foreach (var file in model.Files)
        {
            using var stream = File.Create(Path.Combine(_models.FolderFor(model), file.Path));
            stream.SetLength(file.Size);
        }
    }

    [Fact]
    public void Off_until_turned_on_and_the_choice_is_saved()
    {
        var card = Card(new AppSettings());
        Assert.False(card.Enabled);

        card.Enabled = true;

        Assert.Equal(1, _changes);
        Assert.True(_store.Load().TranslationEnabled);
    }

    [Fact]
    public void A_model_downloaded_before_the_switch_existed_keeps_translation_on()
    {
        if (OperatingSystem.IsWindows())
            return; // the stand-in model is a sparse file; NTFS would allocate it in full

        InstallModel();
        var card = Card(new AppSettings());
        Assert.True(card.Enabled);
        Assert.NotNull(card.ActiveModelPath);

        card.Enabled = false;

        Assert.Null(card.ActiveModelPath);
        Assert.False(Card(_store.Load()).Enabled);
    }
}
