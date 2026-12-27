using Lapsus.Core.Correction;
using Lapsus.Core.Layout;
using Lapsus.Core.Spelling;
using Lapsus.Input;

namespace Lapsus.Tests;

public sealed class CorrectionCycleTests : IDisposable
{
    private readonly string _enPath = WriteTemp("en", "hello 900", "text 800");
    private readonly string _ukPath = WriteTemp("uk", "привет 900");

    private readonly List<string> _settingsFiles = [];

    public void Dispose()
    {
        File.Delete(_enPath);
        File.Delete(_ukPath);
        foreach (var path in _settingsFiles)
            File.Delete(path);
    }

    public static TheoryData<string, string, string> Scripted => new()
    {
        { "ghbdsn", "привіт", "uk-UA" },
        { "kalhmera", "καλημερα", "el-GR" },
        { "akuo", "שלום", "he-IL" },
        { "lvpfh", "مرحبا", "ar-SA" },
        { "dkssud", "안녕", "ko-KR" }
    };

    private static InstalledLayout Installed(string id)
    {
        return new[] { FakeInputBackend.Uk, FakeInputBackend.El, FakeInputBackend.He, FakeInputBackend.Ar, FakeInputBackend.Ko }
            .Single(l => l.LayoutId == id);
    }

    [Theory]
    [MemberData(nameof(Scripted))]
    public void Cycling_past_the_last_hypothesis_restores_the_typed_text(string typed, string meant, string layout)
    {
        var backend = new FakeInputBackend(new ScriptedCorrector(typed, meant)).Listening();
        backend.InstalledLayouts = [FakeInputBackend.En, Installed(layout)];
        backend.Type(typed);

        backend.PressHotkey();
        Assert.Equal(meant, backend.Injected[^1].Text);

        backend.PressHotkey();
        Assert.Equal(typed, backend.Injected[^1].Text);
    }

    [Theory]
    [MemberData(nameof(Scripted))]
    public void A_failed_injection_does_not_switch_the_system_layout(string typed, string meant, string layout)
    {
        var backend = new FakeInputBackend(new ScriptedCorrector(typed, meant)).Listening();
        backend.InstalledLayouts = [FakeInputBackend.En, Installed(layout)];
        backend.SwitchSystemLayout = true;
        backend.InjectionFails = true;
        backend.Type(typed);

        backend.PressHotkey();

        Assert.Empty(backend.Injected);
        Assert.Empty(backend.LayoutSwitches);
    }

    [Theory]
    [MemberData(nameof(Scripted))]
    public void Cycling_wraps_around_instead_of_stopping(string typed, string meant, string layout)
    {
        var backend = new FakeInputBackend(new ScriptedCorrector(typed, meant)).Listening();
        backend.InstalledLayouts = [FakeInputBackend.En, Installed(layout)];
        backend.Type(typed);

        backend.PressHotkey();
        Assert.Equal(meant, backend.Injected[^1].Text);

        backend.PressHotkey();
        Assert.Equal(typed, backend.Injected[^1].Text);

        backend.PressHotkey();
        Assert.Equal(meant, backend.Injected[^1].Text);

        backend.PressHotkey();
        Assert.Equal(typed, backend.Injected[^1].Text);

    }

    [Theory]
    [MemberData(nameof(Scripted))]
    public void Wrapping_does_not_ask_the_brain_again(string typed, string meant, string layout)
    {
        var brain = new ScriptedCorrector(typed, meant);
        var backend = new FakeInputBackend(brain).Listening();
        backend.InstalledLayouts = [FakeInputBackend.En, Installed(layout)];
        backend.Type(typed);

        backend.PressHotkey();
        backend.PressHotkey();
        backend.PressHotkey();

        Assert.Equal(1, brain.Calls);
        Assert.Equal(meant, backend.Injected[^1].Text);
    }

    [Theory]
    [MemberData(nameof(Scripted))]
    public void Each_press_switches_the_os_layout_in_the_same_circle(string typed, string meant, string layout)
    {
        var backend = new FakeInputBackend(new ScriptedCorrector(typed, meant)).Listening();
        backend.InstalledLayouts = [FakeInputBackend.En, Installed(layout)];
        backend.Type(typed);

        backend.PressHotkey();
        Assert.Equal(layout, backend.LayoutSwitches[^1].Id);

        backend.PressHotkey();
        Assert.Equal("en-US", backend.LayoutSwitches[^1].Id);

        backend.PressHotkey();
        Assert.Equal(layout, backend.LayoutSwitches[^1].Id);
    }

    [Fact]
    public void The_typed_gibberish_comes_back_on_the_original_layout()
    {
        var backend = new FakeInputBackend(new PlainLayoutSwitcher()).Listening();
        backend.Type("xxxx");

        backend.PressHotkey();
        Assert.NotEqual("xxxx", backend.Injected[^1].Text);
        Assert.Equal("uk-UA", backend.LayoutSwitches[^1].Id);

        backend.PressHotkey();
        Assert.Equal("xxxx", backend.Injected[^1].Text);
        Assert.Equal("en-US", backend.LayoutSwitches[^1].Id);

        backend.PressHotkey();
        Assert.NotEqual("xxxx", backend.Injected[^1].Text);
        Assert.Equal("uk-UA", backend.LayoutSwitches[^1].Id);
    }

    [Fact]
    public void A_real_word_still_walks_the_other_layout_and_back()
    {
        var backend = new FakeInputBackend(RealBrain(new WordExceptions())).Listening();
        backend.Type("hello");

        backend.PressHotkey();
        Assert.NotEqual("hello", backend.Injected[^1].Text);

        backend.PressHotkey();
        Assert.Equal("hello", backend.Injected[^1].Text);
    }

    [Fact]
    public void An_in_place_typo_fix_is_the_first_step_before_other_layouts()
    {
        var backend = new FakeInputBackend(RealBrain(new WordExceptions())).Listening();
        backend.Type("helo");

        backend.PressHotkey();
        Assert.Equal("hello", backend.Injected[^1].Text);
        Assert.Equal("en-US", backend.LayoutSwitches[^1].Id);

        backend.PressHotkey();
        Assert.NotEqual("hello", backend.Injected[^1].Text);
        Assert.Equal("uk-UA", backend.LayoutSwitches[^1].Id);

        backend.PressHotkey();
        Assert.Equal("helo", backend.Injected[^1].Text);
        Assert.Equal("en-US", backend.LayoutSwitches[^1].Id);
    }

    [Theory]
    [InlineData(false, "helo ")]
    [InlineData(true, "hello ")]
    public void Auto_mode_fixes_a_typo_only_when_asked_to(bool fixTypos, string expected)
    {
        var backend = new FakeInputBackend(RealBrain(new WordExceptions())).Listening().Focused();
        backend.AutoMode = true;
        backend.AutoFixTypos = fixTypos;

        backend.Type("helo ");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        var landed = backend.Injected.Count > 0 ? backend.Injected[^1].Text : "helo ";
        Assert.Equal(expected, landed);

        backend.DiscardLine();
        backend.Type("ghbdtn ");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal("привет ", backend.Injected[^1].Text);
    }

    [Fact]
    public void Typo_fixes_on_space_work_without_auto_layout_switching()
    {
        var backend = new FakeInputBackend(RealBrain(new WordExceptions())).Listening().Focused();
        backend.AutoMode = false;
        backend.AutoFixTypos = true;

        backend.Type("helo ");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal("hello ", Assert.Single(backend.Injected).Text);

        backend.DiscardLine();
        backend.Type("ghbdtn ");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Single(backend.Injected);
        Assert.Empty(backend.LayoutSwitches);
    }

    [Fact]
    public void Typo_fix_still_lands_when_another_layout_also_reads_the_word_as_a_word()
    {
        var enPath = WriteTemp("en-want", "want 900");
        var ukPath = WriteTemp("uk-te", "це 900");
        try
        {
            var brain = new LayoutCorrector(new SpellChecker(
            [
                new DictionarySource("en", enPath, Script.Latin),
                new DictionarySource("uk", ukPath, Script.Cyrillic)
            ]));
            var backend = new FakeInputBackend(brain).Listening().Focused();
            backend.AutoMode = false;
            backend.AutoFixTypos = true;

            backend.Type("wnt ");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Assert.Equal("want ", Assert.Single(backend.Injected).Text);
            Assert.Empty(backend.LayoutSwitches);
        }
        finally
        {
            File.Delete(enPath);
            File.Delete(ukPath);
        }
    }

    [Fact]
    public void Typo_only_never_turns_a_layout_word_into_latin_noise()
    {
        var enPath = WriteTemp("en-hello", "hello 900", "help 800");
        var ukPath = WriteTemp("uk-hi", "привіт 900");
        try
        {
            var brain = new LayoutCorrector(new SpellChecker(
            [
                new DictionarySource("en", enPath, Script.Latin),
                new DictionarySource("uk", ukPath, Script.Cyrillic)
            ]));
            var backend = new FakeInputBackend(brain).Listening().Focused();
            backend.AutoMode = false;
            backend.AutoFixTypos = true;

            backend.Type("ghbdsn ");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Assert.Empty(backend.Injected);
            Assert.Empty(backend.LayoutSwitches);
        }
        finally
        {
            File.Delete(enPath);
            File.Delete(ukPath);
        }
    }

    [Fact]
    public void A_phrase_with_a_leading_oem_letter_rewrites_the_whole_line()
    {
        var ukPath = WriteTemp("uk-phrase", "я 100", "хочу 100");
        try
        {
            var backend = new FakeInputBackend(new LayoutCorrector(
                new SpellChecker(
                [
                    new DictionarySource("en", _enPath, Script.Latin),
                    new DictionarySource("uk", ukPath, Script.Cyrillic)
                ]))).Listening();
            backend.Type("z [jxe");

            backend.PressHotkey();

            var injected = Assert.Single(backend.Injected);
            Assert.Equal(6, injected.Backspaces);
            Assert.Equal("я хочу", injected.Text);
        }
        finally
        {
            File.Delete(ukPath);
        }
    }

    [Fact]
    public void A_real_brain_wraps_the_same_way()
    {
        var backend = new FakeInputBackend(RealBrain(new WordExceptions())).Listening();
        backend.Type("ghbdtn");

        backend.PressHotkey();
        Assert.Equal("привет", backend.Injected[^1].Text);

        backend.PressHotkey();
        Assert.Equal("ghbdtn", backend.Injected[^1].Text);

        backend.PressHotkey();
        Assert.Equal("привет", backend.Injected[^1].Text);
    }

    [Fact]
    public void A_half_and_half_line_is_finished_in_the_script_it_was_started_in()
    {
        var backend = new FakeInputBackend(new PlainLayoutSwitcher()).Listening();
        backend.Type("вітання мир ntrcn");

        backend.PressHotkey();

        Assert.Equal("вітання мир текст", backend.Injected[^1].Text);
        Assert.Equal(KeyboardLayout.Uk, backend.LayoutSwitches[^1].Target);
    }

    [Fact]
    public void The_typed_text_is_one_press_away_on_a_half_and_half_line()
    {
        var backend = new FakeInputBackend(new PlainLayoutSwitcher()).Listening();
        backend.Type("вітання мир ntrcn");

        backend.PressHotkey();
        backend.PressHotkey();

        Assert.Equal("вітання мир ntrcn", backend.Injected[^1].Text);
    }

    [Fact]
    public void A_step_of_the_circle_leaves_the_half_already_in_that_script_alone()
    {
        var backend = new FakeInputBackend(new PlainLayoutSwitcher())
        {
            InstalledLayouts = [FakeInputBackend.En, FakeInputBackend.Uk, FakeInputBackend.Ru]
        }.Listening();

        backend.Type("вітання мир ntrcn");

        var seen = new List<string>();
        for (var i = 0; i < 4; i++)
        {
            backend.PressHotkey();
            seen.Add(backend.Injected[^1].Text);
        }

        Assert.DoesNotContain("вытання мир текст", seen);
        Assert.Contains("вітання мир текст", seen);
        Assert.Contains("вітання мир ntrcn", seen);
    }

    [Fact]
    public void A_step_of_the_circle_leaves_a_word_that_is_already_right_alone()
    {
        var backend = new FakeInputBackend(RealBrain(new WordExceptions()))
        {
            InstalledLayouts = [FakeInputBackend.En, FakeInputBackend.Uk, FakeInputBackend.Ru]
        }.Listening();

        backend.Type("ghbdtn hello");

        var seen = new List<string>();
        for (var i = 0; i < 4; i++)
        {
            backend.PressHotkey();
            seen.Add(backend.Injected[^1].Text);
        }

        Assert.All(seen, text => Assert.DoesNotContain("руддщ", text));
        Assert.Contains("привет hello", seen);
        Assert.Contains("ghbdtn hello", seen);
    }

    [Fact]
    public void The_circle_never_re_encodes_a_word_on_the_leave_alone_list()
    {
        var backend = new FakeInputBackend(RealBrain(new WordExceptions(["hello"])))
        {
            InstalledLayouts = [FakeInputBackend.En, FakeInputBackend.Uk, FakeInputBackend.Ru]
        }.Listening();

        backend.Type("ghbdtn hello");

        var seen = new List<string>();
        for (var i = 0; i < 4; i++)
        {
            backend.PressHotkey();
            seen.Add(backend.Injected[^1].Text);
        }

        Assert.All(seen, text => Assert.Contains("hello", text));
    }

    [Fact]
    public void A_line_that_is_already_right_still_walks_the_other_layouts()
    {
        var backend = new FakeInputBackend(RealBrain(new WordExceptions()))
        {
            InstalledLayouts = [FakeInputBackend.En, FakeInputBackend.Uk, FakeInputBackend.Ru]
        }.Listening();

        backend.Type("привет hello");

        backend.PressHotkey();

        Assert.NotEmpty(backend.Injected);
        Assert.NotEqual("привет hello", backend.Injected[^1].Text);
    }

    [Fact]
    public void The_hotkey_reads_only_what_was_typed_after_the_last_correction()
    {
        var brain = new TableCorrector(("ghbdtn", "привет"), (" rfr", " как"));
        var backend = new FakeInputBackend(brain).Listening();

        backend.Type("ghbdtn");
        backend.PressHotkey();
        backend.Type(" rfr");
        backend.PressHotkey();

        Assert.Equal(["ghbdtn", " rfr"], brain.Asked);
        Assert.Equal((4, " как"), backend.Injected[^1]);
    }

    [Fact]
    public void A_correction_walked_back_to_the_typed_text_is_not_corrected_again()
    {
        var brain = new TableCorrector(("ghbdtn", "привет"), (" rfr", " как"));
        var backend = new FakeInputBackend(brain).Listening();

        backend.Type("ghbdtn");
        backend.PressHotkey();
        backend.PressHotkey();
        Assert.Equal("ghbdtn", backend.Injected[^1].Text);

        backend.Type(" rfr");
        backend.PressHotkey();

        Assert.Equal(["ghbdtn", " rfr"], brain.Asked);
        Assert.Equal((4, " как"), backend.Injected[^1]);
    }

    [Fact]
    public void Nothing_new_after_a_correction_is_nothing_to_correct()
    {
        var brain = new TableCorrector(("ghbdtn", "привет"));
        var backend = new FakeInputBackend(brain).Listening();

        backend.Type("ghbdtn");
        backend.PressHotkey();
        backend.Type(" ");
        backend.PressHotkey();

        Assert.Single(brain.Asked);
        Assert.Single(backend.Injected);
    }

    [Fact]
    public void Enter_after_a_correction_starts_the_next_line_fresh()
    {
        var brain = new TableCorrector(("ghbdtn", "привет"));
        var backend = new FakeInputBackend(brain).Listening();

        backend.Type("ghbdtn");
        backend.PressHotkey();
        backend.Type("\n");

        backend.Type("ghbdtn");
        backend.PressHotkey();

        Assert.Equal(["ghbdtn", "ghbdtn"], brain.Asked);
        Assert.Equal((6, "привет"), backend.Injected[^1]);
    }

    [Fact]
    public void A_shorter_line_after_Enter_is_read_whole_and_does_not_throw()
    {
        var brain = new TableCorrector(("ghbdtn", "привет"), ("ab", "фи"));
        var backend = new FakeInputBackend(brain).Listening();

        backend.Type("ghbdtn");
        backend.PressHotkey();
        backend.Type("\n");
        backend.Type("ab");

        backend.PressHotkey();

        Assert.Equal("ab", brain.Asked[^1]);
        Assert.Equal((2, "фи"), backend.Injected[^1]);
    }

    [Fact]
    public void Backspacing_through_a_committed_correction_reopens_the_line()
    {
        var brain = new TableCorrector(("ghbdtn", "привет"), ("rfr", "как"));
        var backend = new FakeInputBackend(brain).Listening();

        backend.Type("ghbdtn");
        backend.PressHotkey();
        backend.Type(" ");
        for (var i = 0; i < "привет ".Length; i++)
            backend.Backspace();

        backend.Type("rfr");
        backend.PressHotkey();

        Assert.Equal("rfr", brain.Asked[^1]);
        Assert.Equal((3, "как"), backend.Injected[^1]);
    }

    [Fact]
    public void Short_words_that_are_also_english_hits_are_one_press_from_the_russian_line()
    {
        var enPath = WriteTemp("en-short", "vs 500", "d 500");
        var ruPath = WriteTemp("ru-short", "мы 900", "в 900", "комнате 300");
        try
        {
            var seen = WalkCircle(EnRuBrain(enPath, ruPath), "vs d rjvyfnt");

            Assert.Contains("мы в комнате", seen);
        }
        finally
        {
            File.Delete(enPath);
            File.Delete(ruPath);
        }
    }

    [Fact]
    public void Auto_mode_follows_the_line_into_the_script_it_has_crossed_into()
    {
        var (enPath, ruPath) = ShortWordLists();
        try
        {
            var backend = AutoCorrectingEnRu(EnRuBrain(enPath, ruPath));

            backend.Type("ghbdtn ");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            backend.Type("d ");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Assert.Equal(2, backend.Injected.Count);
            Assert.Equal((2, "в "), backend.Injected[^1]);
        }
        finally
        {
            File.Delete(enPath);
            File.Delete(ruPath);
        }
    }

    [Fact]
    public void A_short_word_before_the_word_that_crosses_is_read_again_with_it()
    {
        var enPath = WriteTemp("en-retro", "hello 900");
        var ruPath = WriteTemp("ru-retro", "привет 900", "в 9000");
        try
        {
            var backend = AutoCorrectingEnRu(EnRuBrain(enPath, ruPath));

            backend.Type("d ");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            backend.Type("ghbdtn ");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Assert.Equal((9, "в привет "), Assert.Single(backend.Injected));
        }
        finally
        {
            File.Delete(enPath);
            File.Delete(ruPath);
        }
    }

    [Fact]
    public void A_short_word_before_a_word_left_standing_is_not_read_again()
    {
        var enPath = WriteTemp("en-retro-stay", "hello 900", "world 800");
        var ruPath = WriteTemp("ru-retro-stay", "привет 900", "в 9000");
        try
        {
            var backend = AutoCorrectingEnRu(EnRuBrain(enPath, ruPath));

            foreach (var chunk in new[] { "d ", "hello ", "ghbdtn " })
            {
                backend.Type(chunk);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            }

            Assert.Equal((7, "привет "), Assert.Single(backend.Injected));
        }
        finally
        {
            File.Delete(enPath);
            File.Delete(ruPath);
        }
    }

    [Fact]
    public void A_short_word_alone_is_still_left_to_the_hotkey()
    {
        var (enPath, ruPath) = ShortWordLists();
        try
        {
            var backend = AutoCorrectingEnRu(EnRuBrain(enPath, ruPath));

            backend.Type("d ");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Assert.Empty(backend.Injected);
        }
        finally
        {
            File.Delete(enPath);
            File.Delete(ruPath);
        }
    }

    [Fact]
    public void A_real_english_word_left_standing_ends_the_line_direction()
    {
        var (enPath, ruPath) = ShortWordLists();
        try
        {
            var backend = AutoCorrectingEnRu(EnRuBrain(enPath, ruPath));

            foreach (var chunk in new[] { "ghbdtn ", "hello ", "d " })
            {
                backend.Type(chunk);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            }

            Assert.Equal("привет ", Assert.Single(backend.Injected).Text);
        }
        finally
        {
            File.Delete(enPath);
            File.Delete(ruPath);
        }
    }

    [Fact]
    public void The_hotkey_ends_the_line_direction()
    {
        var (enPath, ruPath) = ShortWordLists();
        try
        {
            var backend = AutoCorrectingEnRu(EnRuBrain(enPath, ruPath));

            backend.Type("ghbdtn ");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            backend.PressHotkey();
            var pressed = backend.Injected.Count;

            backend.Type("d ");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Assert.Equal(pressed, backend.Injected.Count);
        }
        finally
        {
            File.Delete(enPath);
            File.Delete(ruPath);
        }
    }

    private static (string EnPath, string RuPath) ShortWordLists()
    {
        return (WriteTemp("en-line", "hello 900", "d 40"), WriteTemp("ru-line", "привет 900", "в 9000"));
    }

    private static FakeInputBackend AutoCorrectingEnRu(IPhraseCorrector brain)
    {
        var backend = new FakeInputBackend(brain)
        {
            InstalledLayouts = [FakeInputBackend.En, FakeInputBackend.Ru]
        }.Listening().Focused();
        backend.AutoMode = true;
        return backend;
    }

    [Fact]
    public void Every_press_but_the_restore_changes_the_text()
    {
        var enPath = WriteTemp("en-mixed", "hello 900", "world 800");
        var ruPath = WriteTemp("ru-mixed", "привет 900");
        try
        {
            var seen = WalkCircle(EnRuBrain(enPath, ruPath), "hello world ghbdtn");

            Assert.Equal("hello world привет", seen[0]);
            for (var i = 1; i < seen.Count; i++)
                Assert.NotEqual(seen[i - 1], seen[i]);
        }
        finally
        {
            File.Delete(enPath);
            File.Delete(ruPath);
        }
    }

    [Fact]
    public void The_circle_leaves_unlisted_and_short_words_that_read_right_as_typed()
    {
        
        var enPath = WriteTemp("en-svg", "svg 500", "hello 900");
        var ruPath = WriteTemp("ru-svg", "если 900", "нужны 500", "или 800", "из 900", "приложения 300", "бери 200");
        try
        {
            var seen = WalkCircle(EnRuBrain(enPath, ruPath),
                "если нужны скриншоты или иконки из приложения бери ымп",
                [FakeInputBackend.Ru, FakeInputBackend.En, FakeInputBackend.Uk]);

            Assert.Equal("если нужны скриншоты или иконки из приложения бери svg", seen[0]);
            Assert.All(seen, text => Assert.StartsWith("если нужны скриншоты или иконки из приложения бери ", text));
        }
        finally
        {
            File.Delete(enPath);
            File.Delete(ruPath);
        }
    }

    [Theory]
    [InlineData("לפני שאני מראה הקופה")]
    [InlineData("לפני, שאני מראה הקופה, אשמח")]
    [InlineData("לפני שאני מראה הקופה אשמח לעבור איתך על")]
    public void The_hotkey_leaves_a_word_no_list_knows_among_words_typed_right(string line)
    {
        var he = WriteTemp("he-short", "לפני 900", "שאני 800", "מראה 700", "אשמח 600", "לעבור 500", "איתך 400", "על 300");
        try
        {
            var brain = new LayoutCorrector(new SpellChecker(
            [
                new DictionarySource("he", he, Script.Hebrew, LookupOnly: true),
                new DictionarySource("en", _enPath, Script.Latin)
            ]));
            var backend = new FakeInputBackend(brain).Listening().Focused();
            backend.InstalledLayouts = [FakeInputBackend.He, FakeInputBackend.En];
            backend.AutoMode = true;

            backend.Type(line + " ");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            backend.PressHotkey();
            Assert.Empty(backend.Injected);

            backend.DiscardLine();
            backend.Type("הקופה ");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Empty(backend.Injected);

            backend.PressHotkey();
            Assert.Equal("veupv ", backend.Injected[^1].Text);
        }
        finally
        {
            File.Delete(he);
        }
    }

    private static List<string> WalkCircle(
        IPhraseCorrector brain, string typed, List<Lapsus.Input.InstalledLayout>? layouts = null)
    {
        var backend = new FakeInputBackend(brain)
        {
            InstalledLayouts = layouts ?? [FakeInputBackend.En, FakeInputBackend.Ru]
        }.Listening();
        backend.Type(typed);

        var seen = new List<string>();
        for (var i = 0; i < 6; i++)
        {
            backend.PressHotkey();
            seen.Add(backend.Injected.Count > 0 ? backend.Injected[^1].Text : typed);
            if (seen[^1] == typed)
                break;
        }

        return seen;
    }

    private static LayoutCorrector EnRuBrain(string enPath, string ruPath)
    {
        return new LayoutCorrector(new SpellChecker(
        [
            new DictionarySource("en", enPath, Script.Latin),
            new DictionarySource("ru", ruPath, Script.Cyrillic)
        ]));
    }

    [Theory]
    [InlineData(true, "hELLO ", "Hello ")]
    [InlineData(true, "HEllo ", "Hello ")]
    [InlineData(false, "hELLO ", null)]
    public void A_caps_lock_slip_is_fixed_on_space_only_with_typo_fixing_on(bool fixTypos, string typed, string? expected)
    {
        var backend = new FakeInputBackend(RealBrain(new WordExceptions())).Listening().Focused();
        backend.AutoMode = true;
        backend.AutoFixTypos = fixTypos;

        backend.Type(typed);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal(expected, backend.Injected.Count > 0 ? backend.Injected[^1].Text : null);
    }

    [Fact]
    public void An_app_set_to_hotkey_only_gets_no_fix_after_space_but_keeps_the_hotkey()
    {
        var apps = new AppExclusions();
        apps.AutoFixOff.Add("TestApp");
        var backend = new FakeInputBackend(RealBrain(new WordExceptions()), apps).Listening().Focused();
        backend.AutoMode = true;
        backend.AutoFixTypos = true;

        backend.Type("ghbdtn ");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Empty(backend.Injected);

        backend.DiscardLine();
        backend.Type("ghbdtn");
        backend.PressHotkey();
        Assert.Equal("привет", backend.Injected[^1].Text);
    }

    [Fact]
    public void Another_app_on_the_hotkey_only_list_leaves_this_one_fixing_after_space()
    {
        var apps = new AppExclusions();
        apps.AutoFixOff.Add("SomethingElse");
        var backend = new FakeInputBackend(RealBrain(new WordExceptions()), apps).Listening().Focused();
        backend.AutoMode = true;

        backend.Type("ghbdtn ");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal("привет ", backend.Injected[^1].Text);
    }

    [Fact]
    public void A_correction_is_counted_once_however_many_times_the_hotkey_walks_its_circle()
    {
        var backend = new FakeInputBackend(RealBrain(new WordExceptions())).Listening().Focused();
        backend.AutoMode = true;
        backend.AutoFixTypos = true;
        var fixes = new List<bool>();
        backend.Fixed += (_, switchedLayout) => fixes.Add(switchedLayout);

        backend.Type("ghbdtn");
        backend.PressHotkey();
        backend.PressHotkey();
        backend.PressHotkey();
        Assert.Equal([true], fixes);

        backend.DiscardLine();
        backend.Type("helo ");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal([true, false], fixes);
    }

    [Fact]
    public void Only_a_fix_nobody_asked_for_is_announced()
    {
        var backend = new FakeInputBackend(RealBrain(new WordExceptions())).Listening().Focused();
        backend.AutoMode = true;
        var announced = 0;
        backend.AutoFixApplied += (_, _) => announced++;

        backend.Type("hello ");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, announced);

        backend.Type("ghbdtn ");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, announced);

        backend.DiscardLine();
        backend.Type("ghbdtn");
        backend.PressHotkey();
        Assert.Equal(1, announced);
    }

    [Fact]
    public void The_hotkey_undoes_caps_lock_on_the_whole_line()
    {
        var backend = new FakeInputBackend(RealBrain(new WordExceptions())).Listening().Focused();

        backend.Type("hELLO TEXT");
        backend.PressHotkey();

        Assert.Equal("Hello text", backend.Injected[^1].Text);
    }

    [Fact]
    public void Backspace_right_after_an_auto_fix_puts_back_what_was_typed()
    {
        var backend = new FakeInputBackend(RealBrain(new WordExceptions())).Listening().Focused();
        backend.AutoMode = true;
        backend.SwitchSystemLayout = true;
        var rejected = new List<string>();
        backend.AutoFixRejected += (_, word) => rejected.Add(word);

        backend.Type("ghbdtn ");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal("привет ", backend.Injected[^1].Text);

        backend.Backspace();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal((6, "ghbdtn "), backend.Injected[^1]);
        Assert.Equal("en-US", backend.LayoutSwitches[^1].Id);
        Assert.Equal(["ghbdtn"], rejected);

        backend.Type("text ");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal((6, "ghbdtn "), backend.Injected[^1]);
    }

    [Fact]
    public void Backspace_after_more_typing_is_an_ordinary_backspace()
    {
        var backend = new FakeInputBackend(RealBrain(new WordExceptions())).Listening().Focused();
        backend.AutoMode = true;

        backend.Type("ghbdtn ");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var injections = backend.Injected.Count;

        backend.Type("h");
        backend.Backspace();
        backend.Backspace();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal(injections, backend.Injected.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_fix_is_made_until_taken_back_three_times_then_the_word_is_excluded_or_the_fix_only_offered(bool exclude)
    {
        var (settings, exceptions, memory) = Memory();
        settings.ExcludeRejectedWords = exclude;
        var backend = new FakeInputBackend(RealBrain(exceptions)).Listening().Focused();
        backend.AutoMode = true;
        backend.Memory = memory;
        var offers = new List<string?>();
        backend.WordHintChanged += (_, hint) => offers.Add(hint);

        for (var time = 0; time < 3; time++)
        {
            Assert.False(exceptions.Contains("ghbdtn"));
            backend.DiscardLine();
            backend.Type("ghbdtn ");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal("привет ", backend.Injected[^1].Text);
            backend.Backspace();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }

        var injected = backend.Injected.Count;
        backend.DiscardLine();
        backend.Type("ghbdtn ");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal(injected, backend.Injected.Count);
        Assert.Equal(exclude, exceptions.Contains("ghbdtn"));
        Assert.Equal(!exclude, backend.TabTaken);
        if (exclude)
            return;

        Assert.Equal("→ привет", offers[^1]);
        backend.Type("hello ");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Null(offers[^1]);
        Assert.Equal(3, settings.RejectedAutoFixes["ghbdtn"]);
    }

    [Fact]
    public void With_adding_off_a_rejected_word_is_never_excluded_and_one_yes_is_not_drowned()
    {
        var (settings, exceptions, memory) = Memory();
        settings.ExcludeRejectedWords = false;

        for (var time = 0; time < 10; time++)
            memory.Rejected("ghbdtn");

        Assert.False(exceptions.Contains("ghbdtn"));
        Assert.True(memory.Doubts("ghbdtn"));

        memory.Accepted("ghbdtn");
        Assert.False(memory.Doubts("ghbdtn"));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    public void A_word_is_excluded_after_as_many_noes_as_the_user_set(int times)
    {
        var (settings, exceptions, memory) = Memory();
        settings.RejectionsToExclude = times;

        for (var time = 1; time < times; time++)
            memory.Rejected("ghbdtn");
        Assert.False(exceptions.Contains("ghbdtn"));

        memory.Rejected("ghbdtn");
        Assert.True(exceptions.Contains("ghbdtn"));
        Assert.Equal(["ghbdtn"], exceptions.AutoAdded());
    }

    [Fact]
    public void A_word_the_line_leaves_in_doubt_is_offered_not_changed()
    {
        var brain = new DoubtingCorrector();
        var backend = new FakeInputBackend(brain).Listening().Focused();
        backend.AutoMode = true;

        var counted = new List<string>();
        backend.FixCounted += (_, outcome) => counted.Add(outcome);

        backend.Type("один два her ");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal("один два ", brain.Before);
        Assert.Empty(backend.Injected);

        backend.Tab();

        Assert.Equal((4, "рук "), Assert.Single(backend.Injected));
        Assert.Equal(["offered layout rules", "taken layout rules"], counted);
    }

    [Fact]
    public void A_short_word_is_offered_once_the_line_shows_its_language()
    {
        var (enPath, ruPath) = ShortWordLists();
        var backend = AutoCorrectingEnRu(EnRuBrain(enPath, ruPath));

        backend.Type("привет привет d ");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Empty(backend.Injected);
        backend.Tab();
        Assert.Equal((2, "в "), Assert.Single(backend.Injected));
        File.Delete(enPath);
        File.Delete(ruPath);
    }

    [Theory]
    [InlineData("рук", "рук ")]
    [InlineData("руки", "руки ")]
    [InlineData("her", null)]
    [InlineData(null, null)]
    public void The_pairs_this_user_writes_settle_a_doubtful_word(string? learned, string? injected)
    {
        var backend = new FakeInputBackend(new DoubtingCorrector()).Listening().Focused();
        backend.AutoMode = true;
        backend.Pairs = new WordPairs();
        if (learned is not null)
            for (var time = 0; time < WordPairs.MinEvidence; time++)
                backend.Pairs.Note("два", learned);

        backend.Type("один два her ");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal(injected, backend.Injected.Count == 0 ? null : backend.Injected[^1].Text);
        Assert.Equal(learned is null, backend.TabTaken);
    }

    [Fact]
    public void A_term_left_standing_in_a_line_is_learned_though_alone_it_reads_as_a_slip()
    {
        var backend = new FakeInputBackend(new DoubtingCorrector()).Listening().Focused();
        backend.Pairs = new WordPairs();

        backend.Type("один два her\r");
        backend.LearningKeptWords.GetAwaiter().GetResult();

        Assert.Equal(1, backend.Pairs.KeptCount("her"));
    }

    private sealed class DoubtingCorrector : IPhraseCorrector
    {
        public string? Before { get; private set; }

        public bool IsReady => true;

        public bool SupportsLayoutCycle => true;

        public bool PreferAsync => false;

        public bool SupportsAutoMode => true;

        public IReadOnlyList<(string Word, int Edits)> SpellSuggestions(string word, Script script)
        {
            return word == "рук" ? [("руки", 1)] : [];
        }

        public PhraseCorrection CorrectPhrase(string text, LayoutSource active, IReadOnlyList<LayoutSource> installed,
            IReadOnlyList<LayoutCandidate> candidates, KeyboardLayout? preferred = null)
        {
            return new PhraseCorrection(text, text, false, null);
        }

        public PhraseCorrection CorrectPhrase(string text, LayoutSource active, IReadOnlyList<LayoutSource> installed,
            IReadOnlyList<LayoutCandidate> candidates, KeyboardLayout? preferred, CorrectionHints hints)
        {
            Before = hints.Before;
            return text == "her"
                ? new PhraseCorrection(text, "рук", true, KeyboardLayout.Uk, "uk-UA", Doubtful: true)
                : CorrectPhrase(text, active, installed, candidates, preferred);
        }
    }

    [Fact]
    public void Tab_takes_an_offered_fix_and_lifts_the_doubt()
    {
        var (settings, _, memory) = Memory();
        settings.RejectedAutoFixes["ghbdtn"] = 3;
        var backend = new FakeInputBackend(new ScriptedCorrector("ghbdtn", "привет")).Listening().Focused();
        backend.AutoMode = true;
        backend.Memory = memory;

        backend.Type("ghbdtn ");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Empty(backend.Injected);

        backend.Tab();

        Assert.Equal((7, "привет "), Assert.Single(backend.Injected));
        Assert.False(memory.Doubts("ghbdtn"));
    }

    [Fact]
    public void Ctrl_z_right_after_a_fix_counts_as_taking_it_back()
    {
        var (settings, _, memory) = Memory();
        var backend = new FakeInputBackend(new ScriptedCorrector("ghbdtn", "привет")).Listening().Focused();
        backend.AutoMode = true;
        backend.Memory = memory;

        var counted = new List<string>();
        backend.FixCounted += (_, outcome) => counted.Add(outcome);

        backend.Type("ghbdtn ");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        backend.UndoShortcut();

        Assert.Equal(1, settings.RejectedAutoFixes["ghbdtn"]);
        Assert.Equal(["made", "undone"], counted.Select(c => c.Split(' ')[0]));
    }

    [Fact]
    public void A_fixed_word_erased_and_typed_again_as_it_was_is_not_fixed_again()
    {
        var (settings, _, memory) = Memory();
        var backend = new FakeInputBackend(new ScriptedCorrector("ghbdtn", "привет")).Listening().Focused();
        backend.AutoMode = true;
        backend.Memory = memory;

        backend.Type("ghbdtn ");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        backend.Backspace(withModifier: true);
        backend.Type("ghbdtn ");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Single(backend.Injected);
        Assert.Equal(1, settings.RejectedAutoFixes["ghbdtn"]);
    }

    [Fact]
    public void The_hotkey_walking_a_fix_back_to_the_typed_word_counts_as_taking_it_back()
    {
        var (settings, _, memory) = Memory();
        var backend = new FakeInputBackend(new ScriptedCorrector("ghbdtn", "привет")).Listening().Focused();
        backend.AutoMode = true;
        backend.Memory = memory;

        backend.Type("ghbdtn ");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        backend.PressHotkey();
        Assert.Equal("ghbdtn ", backend.Injected[^1].Text);

        backend.Type("x");

        Assert.Equal(1, settings.RejectedAutoFixes["ghbdtn"]);
    }

    [Fact]
    public void A_reading_picked_twice_in_the_hotkey_circle_becomes_the_word_s_own()
    {
        var (settings, _, memory) = Memory();
        var backend = new FakeInputBackend(new CyclingCorrector()).Listening().Focused();
        backend.InstalledLayouts = [FakeInputBackend.En, FakeInputBackend.Ru];
        backend.Memory = memory;

        for (var time = 0; time < AutoFixRejections.ChoicesToHabit; time++)
        {
            backend.DiscardLine();
            backend.Type("ghbdtn");
            backend.PressHotkey();
            Assert.Equal("ПРИВЕТ", backend.Injected[^1].Text);
            backend.PressHotkey();
            Assert.Equal("привет", backend.Injected[^1].Text);
            backend.Type(" ");
        }

        Assert.Equal(new ChosenReading("привет", FakeInputBackend.Ru.LayoutId), memory.ChoiceFor("ghbdtn"));

        backend.DiscardLine();
        backend.Type("ghbdtn");
        backend.PressHotkey();
        Assert.Equal("привет", backend.Injected[^1].Text);

        backend.AutoMode = true;
        backend.DiscardLine();
        backend.Type("ghbdtn ");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal("привет ", backend.Injected[^1].Text);
    }

    [Fact]
    public void A_fix_into_a_language_whose_list_lacks_the_word_is_offered_not_made()
    {
        var ru = WriteTemp("ru-core", "привет 900", "как 800");
        try
        {
            var brain = new LayoutCorrector(new SpellChecker(
            [
                new DictionarySource("en", _enPath, Script.Latin),
                new DictionarySource("ru", ru, Script.Cyrillic, LookupOnly: true)
            ]));
            var backend = new FakeInputBackend(brain).Listening().Focused();
            backend.InstalledLayouts = [FakeInputBackend.En, FakeInputBackend.Ru];
            backend.AutoMode = true;
            var (settings, _, memory) = Memory();
            backend.Memory = memory;
            var offers = new List<string?>();
            backend.WordHintChanged += (_, hint) => offers.Add(hint);

            backend.Type("ghbdtn ");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal("привет ", backend.Injected[^1].Text);

            var injected = backend.Injected.Count;
            backend.DiscardLine();
            backend.Type("ntrcn ");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(injected, backend.Injected.Count);
            Assert.Equal("→ текст", offers[^1]);

            backend.Type("hello ");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Null(offers[^1]);
            Assert.Empty(settings.RejectedAutoFixes);
        }
        finally
        {
            File.Delete(ru);
        }
    }

    private (Lapsus.Settings.AppSettings Settings, WordExceptions Exceptions, AutoFixRejections Memory) Memory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lapsus-rejections-{Guid.NewGuid():N}.json");
        _settingsFiles.Add(path);
        var settings = new Lapsus.Settings.AppSettings();
        var exceptions = new WordExceptions();
        return (settings, exceptions, new AutoFixRejections(settings, new Lapsus.Settings.SettingsStore(path), exceptions));
    }

    // Answers in capitals, so the layout's own reading of the keys is a second, different option.
    private sealed class CyclingCorrector : IPhraseCorrector
    {
        public bool IsReady => true;

        public bool SupportsLayoutCycle => true;

        public bool PreferAsync => false;

        public bool SupportsAutoMode => true;

        public PhraseCorrection CorrectPhrase(
            string text,
            LayoutSource active,
            IReadOnlyList<LayoutSource> installed,
            IReadOnlyList<LayoutCandidate> candidates,
            KeyboardLayout? preferred = null)
        {
            return text.Trim() == "ghbdtn"
                ? new PhraseCorrection(text, "ПРИВЕТ", true, KeyboardLayout.Ru, FakeInputBackend.Ru.LayoutId)
                : new PhraseCorrection(text, text, false, null);
        }
    }

    private LayoutCorrector RealBrain(WordExceptions exceptions)
    {
        return new LayoutCorrector(
            new SpellChecker(
            [
                new DictionarySource("en", _enPath, Script.Latin),
                new DictionarySource("uk", _ukPath, Script.Cyrillic)
            ]),
            exceptions: exceptions);
    }

    private static string WriteTemp(string tag, params string[] lines)
    {
        var path = Path.Combine(Path.GetTempPath(), $"lapsus-{tag}-{Guid.NewGuid():N}.txt");
        File.WriteAllLines(path, lines);
        return path;
    }
}
