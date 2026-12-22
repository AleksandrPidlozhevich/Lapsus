using Avalonia.Threading;
using Lapsus.Core.Correction;
using Lapsus.Input;
using Lapsus.Settings;
using Lapsus.ViewModels;

namespace Lapsus.Tests;

public sealed class ExcludedWordsTests
{
    private readonly bool _onUiThread = UiThread.BindToThisThread();
    private readonly WordExceptions _words = new(["hello", "kubectl", "terra"], ["terra"]);
    private readonly ExclusionsViewModel _model;

    public ExcludedWordsTests()
    {
        _model = new ExclusionsViewModel(_words, new AppExclusions(), new AppSettings(),
            new SettingsStore(Path.Combine(Path.GetTempPath(), $"lapsus-{Guid.NewGuid():N}.json")));
    }

    private string[] Shown()
    {
        Dispatcher.UIThread.RunJobs();
        return [.. _model.ExcludedWords.Select(w => w.Word)];
    }

    [Fact]
    public void Clearing_can_be_taken_back_with_the_marks_kept()
    {
        _model.ClearExcludedWordsCommand.Execute(null);
        Assert.Empty(Shown());
        Assert.False(_model.HasExcludedWords);
        Assert.True(_model.CanRestoreWords);

        _model.RestoreWordsCommand.Execute(null);
        Assert.Equal(["hello", "kubectl", "terra"], Shown());
        Assert.Equal(["terra"], _words.AutoAdded());
        Assert.False(_model.CanRestoreWords);
    }

    [Fact]
    public void Words_removed_one_after_another_all_come_back()
    {
        _model.RemoveExcludedWordCommand.Execute(_model.ExcludedWords[0]);
        Shown();
        _model.RemoveExcludedWordCommand.Execute(_model.ExcludedWords[0]);
        Assert.Equal(["terra"], Shown());

        _model.RestoreWordsCommand.Execute(null);
        Assert.Equal(["hello", "kubectl", "terra"], Shown());
    }

    [Fact]
    public void Typing_filters_the_list_and_takes_the_remove_all_button_away()
    {
        _model.NewExcludedWord = "KUBE";
        Assert.Equal(["kubectl"], Shown());
        Assert.False(_model.CanClearExcludedWords);

        _model.NewExcludedWord = "nothing";
        Assert.Empty(Shown());
        Assert.True(_model.HasExcludedWords);

        _model.NewExcludedWord = "";
        Assert.Equal(3, Shown().Length);
        Assert.True(_model.CanClearExcludedWords);
    }

    [Fact]
    public void A_pasted_list_adds_every_word()
    {
        _model.NewExcludedWord = "helm, GitHub\r\nnginx;hello redis";
        _model.AddExcludedWordCommand.Execute(null);

        Assert.Equal(["github", "hello", "helm", "kubectl", "nginx", "redis", "terra"], Shown());
        Assert.Equal("", _model.NewExcludedWord);
    }

    [Fact]
    public void Separators_alone_add_nothing()
    {
        _model.NewExcludedWord = " ,\n";
        Assert.False(_model.CanAddExcludedWord);

        _model.AddExcludedWordCommand.Execute(null);
        Assert.Equal(3, Shown().Length);
        Assert.Equal("", _model.NewExcludedWord);
    }
}
