using System.Linq;
using Lapsus.Core.Layout;
using Lapsus.Core.Spelling;
using Lapsus.Localization;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WeCantSpell.Hunspell;

namespace Lapsus.Settings;

public sealed class DictionaryStore
{

    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Brotli
    })
    {
        Timeout = TimeSpan.FromMinutes(5)
    };

    public string Directory { get; }

    public DictionaryStore()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Lapsus", "dictionaries"))
    {
    }

    internal DictionaryStore(string directory)
    {
        Directory = directory;
    }

    public string PathFor(string code)
    {
        return Path.Combine(Directory, code + ".txt");
    }

    private string WordFormsPathFor(string code)
    {
        return Path.Combine(Directory, code + ".dic");
    }

    private string VersionPathFor(string code)
    {
        return Path.Combine(Directory, code + ".version");
    }

    public bool IsInstalled(string code)
    {
        return File.Exists(PathFor(code));
    }

    public bool IsOutdated(DictionaryDescriptor descriptor)
    {
        return IsInstalled(descriptor.Code) && InstalledVersion(descriptor.Code) < descriptor.Version;
    }

    private int InstalledVersion(string code)
    {
        try
        {
            var path = VersionPathFor(code);
            return File.Exists(path) &&
                   int.TryParse(File.ReadAllText(path).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var version)
                ? version
                : 1;
        }
        catch (IOException)
        {
            return 1;
        }
    }

    public void CleanOutdatedLists()
    {
        foreach (var descriptor in DictionaryCatalog.Available)
        {
            if (!IsOutdated(descriptor))
                continue;

            try
            {
                if (IsInstalled(descriptor.Code))
                    FrequencyListCleaner.CleanFile(PathFor(descriptor.Code), descriptor.Script);

                File.WriteAllText(VersionPathFor(descriptor.Code),
                    descriptor.Version.ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException)
            {
                CrashLog.Log(ex, $"cleaning installed list {descriptor.Code}");
            }
        }
    }

    public IReadOnlyList<DictionarySource> Installed()
    {
        var sources = new List<DictionarySource>();
        foreach (var descriptor in DictionaryCatalog.Available)
        {
            if (!IsInstalled(descriptor.Code))
                continue;

            var wordForms = WordFormsPathFor(descriptor.Code);
            sources.Add(new DictionarySource(descriptor.Code, PathFor(descriptor.Code), descriptor.Script,
                File.Exists(wordForms) ? wordForms : null));
        }

        return sources;
    }

    // A layout whose language has no list yet gets a short built-in one, so a word of it typed on another layout
    // crosses back ("еру" is "the", not ему). Never with no list at all: then the hotkey only swaps keys. Only the
    // keyboard's languages: every language's list at once would read a Russian word as some Latin language's word.
    // keptWords: the user's own (WordPairs.KeptWords), known like a short list, one per script.
    public IReadOnlyList<DictionarySource> ForCorrection(
        IEnumerable<string?> layoutLanguages, IReadOnlyCollection<string>? keptWords = null)
    {
        var installed = Installed();
        if (installed.Count == 0)
            return installed;

        var sources = new List<DictionarySource>(installed);
        foreach (var descriptor in DictionaryCatalog.MissingFor(layoutLanguages, IsInstalled))
            if (BuiltInPath(descriptor.Code) is { } path)
                sources.Add(new DictionarySource(descriptor.Code, path, descriptor.Script, LookupOnly: true));

        foreach (var group in (keptWords ?? []).GroupBy(Scripts.Dominant))
            if (group.Key is { } script && WordsPath($"user-{script}", group.Select(word => word + " 1")) is { } path)
                sources.Add(new DictionarySource($"user-{script}", path, script, LookupOnly: true));

        // Count 0: known, yet no commoner than any word its keys spell on another layout ("jwt" is оце).
        if (sources.Exists(s => s.Script == Script.Latin) &&
            WordsPath(TermsCode, EnglishTerms.All.Select(term => term + " 0")) is { } terms)
            sources.Add(new DictionarySource(TermsCode, terms, Script.Latin, LookupOnly: true));

        return sources;
    }

    public const string TermsCode = "terms";

    // Rewritten only when the words changed, so the list cache keeps the loaded one otherwise.
    private string? WordsPath(string name, IEnumerable<string> lines)
    {
        var path = Path.Combine(Directory, $"{name}.words.txt");
        var text = string.Concat(lines.Select(line => line + "\n"));
        try
        {
            if (!File.Exists(path) || File.ReadAllText(path) != text)
            {
                System.IO.Directory.CreateDirectory(Directory);
                File.WriteAllText(path, text, new UTF8Encoding(false));
            }

            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CrashLog.Log(ex, $"writing the {name} words");
            return null;
        }
    }

    private string? BuiltInPath(string code)
    {
        var path = Path.Combine(Directory, code + ".builtin.txt");
        try
        {
            using var stream = typeof(SpellChecker).Assembly
                .GetManifestResourceStream($"Lapsus.Core.Spelling.Data.{code}.core.txt");
            if (stream is null)
                return null;

            if (!File.Exists(path) || new FileInfo(path).Length != stream.Length)
            {
                System.IO.Directory.CreateDirectory(Directory);
                using var file = File.Create(path);
                stream.CopyTo(file);
            }

            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CrashLog.Log(ex, $"writing the built-in {code} list");
            return null;
        }
    }

    public async Task DownloadAsync(DictionaryDescriptor descriptor, CancellationToken ct = default)
    {
        System.IO.Directory.CreateDirectory(Directory);

        var staging = Path.Combine(Directory, $".download-{descriptor.Code}");
        if (System.IO.Directory.Exists(staging))
            System.IO.Directory.Delete(staging, true);
        System.IO.Directory.CreateDirectory(staging);

        try
        {
            var list = Path.Combine(staging, $"{descriptor.Code}.txt");
            await DownloadFileAsync(descriptor.Url, list, ct);

            if (!SpellChecker.CanRead(list))
                throw new InvalidOperationException(Localizer.Instance["Dict_DownloadEmpty"]);

            string? stagedWords = null;
            if (descriptor.WordForms is { } wordForms)
            {
                stagedWords = Path.Combine(staging, $"{descriptor.Code}.dic");
                await DownloadFileAsync(wordForms.AffixUrl, Path.ChangeExtension(stagedWords, ".aff"), ct);
                await DownloadFileAsync(wordForms.WordsUrl, stagedWords, ct);

                if (descriptor.Neighbour is { } neighbour)
                    await RemoveNeighbourWordsAsync(descriptor, neighbour, list, stagedWords, staging, ct);
            }
            else if (descriptor.FormLists is { } formLists)
            {
                stagedWords = await BuildWordFormsAsync(descriptor, formLists, staging, ct);
            }

            FrequencyListCleaner.CleanFile(list, descriptor.Script);

            File.Move(list, PathFor(descriptor.Code), true);
            if (stagedWords is not null)
            {
                File.Move(Path.ChangeExtension(stagedWords, ".aff"), Path.ChangeExtension(WordFormsPathFor(descriptor.Code), ".aff"), true);
                File.Move(stagedWords, WordFormsPathFor(descriptor.Code), true);
            }
            else
            {
                DeleteWordForms(descriptor.Code);
            }

            await File.WriteAllTextAsync(VersionPathFor(descriptor.Code),
                descriptor.Version.ToString(CultureInfo.InvariantCulture), ct);
        }
        finally
        {
            try
            {
                System.IO.Directory.Delete(staging, true);
            }
            catch (IOException)
            {

            }
        }
    }

    private static async Task RemoveNeighbourWordsAsync(DictionaryDescriptor descriptor, WordFormsSource neighbour,
        string list, string ownWords, string staging, CancellationToken ct)
    {
        var neighbourWords = Path.Combine(staging, "neighbour.dic");
        try
        {
            await DownloadFileAsync(neighbour.AffixUrl, Path.ChangeExtension(neighbourWords, ".aff"), ct);
            await DownloadFileAsync(neighbour.WordsUrl, neighbourWords, ct);
            await Task.Run(() =>
            {
                var own = WordList.CreateFromFiles(ownWords, Path.ChangeExtension(ownWords, ".aff"));
                var theirs = WordList.CreateFromFiles(neighbourWords, Path.ChangeExtension(neighbourWords, ".aff"));
                var kept = NeighbourWords.Remove(File.ReadLines(list), own, theirs, out _);
                File.WriteAllLines(list, kept, new UTF8Encoding(false));
            }, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException
                                       or TaskCanceledException && !ct.IsCancellationRequested)
        {
            CrashLog.Log(ex, $"taking {neighbour.WordsUrl} words out of {descriptor.Code}");
        }
    }

    private static async Task<string?> BuildWordFormsAsync(
        DictionaryDescriptor descriptor, FormListsSource formLists, string staging, CancellationToken ct)
    {
        var builder = new WordFormsBuilder(descriptor.Code, descriptor.Script);
        var sources = new List<(string Url, bool IsWiktionary)>();
        if (formLists.WiktionaryUrl is { } wiktionary)
            sources.Add((wiktionary, true));
        foreach (var url in formLists.UniMorphUrls)
            sources.Add((url, false));

        for (var i = 0; i < sources.Count; i++)
        {
            var file = Path.Combine(staging, $"forms{i}.txt");
            try
            {
                await DownloadFileAsync(sources[i].Url, file, ct);
                var isWiktionary = sources[i].IsWiktionary;
                await Task.Run(() =>
                {
                    if (isWiktionary)
                        builder.AddWiktionary(File.ReadLines(file));
                    else
                        builder.AddUniMorph(File.ReadLines(file));
                }, ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException
                                           or System.Text.Json.JsonException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                CrashLog.Log(ex, $"word forms for {descriptor.Code} from {sources[i].Url}");
            }
            finally
            {
                File.Delete(file);
            }
        }

        if (builder.Count == 0)
            return null;

        var words = Path.Combine(staging, $"{descriptor.Code}.dic");
        builder.Write(words);
        return words;
    }

    private static async Task DownloadFileAsync(string url, string path, CancellationToken ct)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        await using var source = await response.Content.ReadAsStreamAsync(ct);
        await using var target = File.Create(path);
        await source.CopyToAsync(target, ct);

        if (target.Length == 0)
            throw new InvalidOperationException(Localizer.Instance["Dict_DownloadEmpty"]);
    }

    public void Remove(string code)
    {
        foreach (var path in new[] { PathFor(code), VersionPathFor(code) })
            if (File.Exists(path))
                File.Delete(path);

        DeleteWordForms(code);
    }

    private void DeleteWordForms(string code)
    {
        var words = WordFormsPathFor(code);
        foreach (var path in new[] { words, Path.ChangeExtension(words, ".aff") })
            if (File.Exists(path))
                File.Delete(path);
    }
}
