using System;
using System.Collections.Generic;
using System.Linq;

namespace Lapsus.Speech;

public sealed record SpeechFile(string Repo, string Revision, string Path, long Size, string Sha256);

public enum SpeechEngine { Whisper, Nemo, Translation }

public sealed record SpeechModel(
    string Id, string DisplayName, IReadOnlyList<SpeechFile> Files, int RamMb, string License,
    SpeechEngine Engine = SpeechEngine.Whisper, IReadOnlySet<string>? Languages = null, bool WithoutGpu = false,
    string? ReplacedBy = null)
{
    public int SizeMb => (int)(Files.Sum(f => f.Size) / (1024 * 1024));

    public bool Hears(string language) => Languages is null || Languages.Contains(language);
}

public static class SpeechModelCatalog
{
    private const string WhisperRepo = "ggerganov/whisper.cpp";
    private const string WhisperRevision = "5359861c739e955e79d9a303bcbc70fb988958b1";

    private const string UltraRepo = "drakulavich/parakeet-tdt-0.6b-ultra-onnx";
    private const string UltraRevision = "2358d15a9854003c81547067b9f619c64c2696cd";
    public const string ParakeetId = "parakeet-ultra-int8";

    private const string GigaAmRepo = "istupakov/gigaam-multilingual-v2-onnx";
    private const string GigaAmRevision = "39b9977f675ece233cb98c6a6aad03262bc47165";
    public const string GigaAmId = "gigaam-multilingual-v2-int8";

    private const string ParakeetRepo = "istupakov/parakeet-tdt-0.6b-v3-onnx";
    private const string ParakeetRevision = "8f23f0c03c8761650bdb5b40aaf3e40d2c15f1ce";

    public const string DefaultId = "whisper-large-v3-turbo-q8";
    public const string ParakeetV3Id = "parakeet-tdt-v3-int8";

    private const string ParakeetEnglishRepo = "istupakov/parakeet-tdt-0.6b-v2-onnx";
    private const string ParakeetEnglishRevision = "0bbb45a3365852604aef28b538a8f066f4ccaa85";
    public const string ParakeetEnglishId = "parakeet-tdt-v2-en-int8";

    private const string HebrewRepo = "sivelsguy/whisper-large-v3-turbo-ivrit-q8_0-ggml";
    private const string HebrewRevision = "cb0198e7a043608f6a48ccfe41cfcc8de5321b95";
    public const string HebrewId = "whisper-large-v3-turbo-he-q8";

    // fp32: the int8 export needs ConvInteger, which has no CPU kernel
    private const string GeorgianRepo = "OpenVoiceOS/stt_ka_fastconformer_hybrid_large_pc_onnx";
    private const string GeorgianRevision = "fa19e061165a0238fe6477c65cdc3357d56f5788";
    public const string GeorgianId = "fastconformer-ka";
    private const string ArmenianRepo = "OpenVoiceOS/stt_hy_fastconformer_hybrid_large_pc_onnx";
    private const string ArmenianRevision = "f7db1fad9af6bd8a7a9e08fca02068c403b35468";
    public const string ArmenianId = "fastconformer-hy";
    private const string BelarusianRepo = "OpenVoiceOS/stt_be_fastconformer_hybrid_large_pc_onnx";
    private const string BelarusianRevision = "3b8ee6e9287481a49c013ad5b09828b74f1b4c8c";
    public const string BelarusianId = "fastconformer-be";
    private const string ArabicRepo = "OpenVoiceOS/stt_ar_fastconformer_hybrid_large_pc_v1.0_onnx";
    private const string ArabicRevision = "41ddc50c387c4b0f94cdc3c781f33f177fdf19ff";
    public const string ArabicId = "fastconformer-ar";

    private static readonly SpeechFile OnnxVad = new(
        "istupakov/silero-vad-onnx", "b3e3ee3cce4c11ceb63b1a0b229d916069c1ddf6", "silero_vad.onnx", 2327524,
        "1a153a22f4509e292a94e67d6f9b85e8deb25b4988682b7e174c65279d8788e3");

    private static readonly HashSet<string> EnglishOnly = new(StringComparer.OrdinalIgnoreCase) { "en" };
    private static readonly HashSet<string> HebrewOnly = new(StringComparer.OrdinalIgnoreCase) { "he" };
    private static readonly HashSet<string> GeorgianOnly = new(StringComparer.OrdinalIgnoreCase) { "ka" };
    private static readonly HashSet<string> ArmenianOnly = new(StringComparer.OrdinalIgnoreCase) { "hy" };
    private static readonly HashSet<string> BelarusianOnly = new(StringComparer.OrdinalIgnoreCase) { "be" };
    private static readonly HashSet<string> ArabicOnly = new(StringComparer.OrdinalIgnoreCase) { "ar" };

    private static readonly Dictionary<string, string> ForMainLanguage = new(StringComparer.OrdinalIgnoreCase)
    {
        ["he"] = HebrewId, ["ka"] = GigaAmId, ["hy"] = GigaAmId, ["be"] = GigaAmId,
    };

    public static readonly SpeechFile Vad = new(
        "ggml-org/whisper-vad", "9ffd54a1e1ee413ddf265af9913beaf518d1639b", "ggml-silero-v6.2.0.bin",
        885098, "2aa269b785eeb53a82983a20501ddf7c1d9c48e33ab63a41391ac6c9f7fb6987");

    // it takes Greek too, but gets a third of the words wrong
    private static readonly HashSet<string> ParakeetLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        "bg", "cs", "da", "de", "en", "es", "et", "fi", "fr", "hr", "hu", "it", "lt", "lv", "mt", "nl",
        "pl", "pt", "ro", "ru", "sk", "sl", "sv", "uk",
    };

    private static readonly HashSet<string> GigaAmLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        "az", "ba", "be", "de", "en", "es", "fr", "hy", "it", "ka", "kk", "ky", "nl", "pl", "pt", "ro", "ru",
        "tg", "tk", "tt", "uz",
    };

    public static readonly IReadOnlyList<SpeechModel> Available =
    [
        new(DefaultId, "Whisper large-v3-turbo",
            [new SpeechFile(WhisperRepo, WhisperRevision, "ggml-large-v3-turbo-q8_0.bin", 874188075,
                "317eb69c11673c9de1e1f0d459b253999804ec71ac4c23c17ecf5fbe24e259a1")],
            RamMb: 1100, License: "MIT"),
        new(ParakeetId, "Parakeet Ultra",
            [
                new SpeechFile(UltraRepo, UltraRevision, "encoder-model.int8.onnx", 655248516,
                    "8124da5362adb8d340a02c0a7a4d5f02946592401651a3f3e75beb6f245181f1"),
                new SpeechFile(UltraRepo, UltraRevision, "decoder_joint-model.onnx", 72520893,
                    "87cdaae0a1102f6be1cb2bb45d6a7d4d914b23b764d5fba704a82960f988f958"),
                // not in LFS, hash taken from the file at that commit
                new SpeechFile(UltraRepo, UltraRevision, "vocab.txt", 93939,
                    "d58544679ea4bc6ac563d1f545eb7d474bd6cfa467f0a6e2c1dc1c7d37e3c35d"),
            ],
            RamMb: 1000, License: "CC-BY-4.0", Engine: SpeechEngine.Nemo, Languages: ParakeetLanguages),
        new(GigaAmId, "GigaAM Multilingual v2",
            [
                new SpeechFile(GigaAmRepo, GigaAmRevision, "multilingual_v2_rnnt_encoder.int8.onnx", 796124069,
                    "dc27136594f12c6584ce9f71e24a09c915056586fb4fdcf124044fd237e3b5cf"),
                new SpeechFile(GigaAmRepo, GigaAmRevision, "multilingual_v2_rnnt_e2e_decoder.int8.onnx", 5999257,
                    "962c905310387da180527fc46c5ede8b603faf8877a30a7f5e1a60236dfdb52e"),
                new SpeechFile(GigaAmRepo, GigaAmRevision, "multilingual_v2_rnnt_e2e_joint.int8.onnx", 1775018,
                    "67cbbafbd22625012f25bce351add925f62cff7bfb7b73238676a5a57374cd92"),
                // not in LFS, hashes taken from the files at that commit
                new SpeechFile(GigaAmRepo, GigaAmRevision, "multilingual_v2_rnnt_e2e_vocab.txt", 40401,
                    "0d6873073f5ba056dcd2ecd57654f27ff84c2474c7b399b6d39a9dfecdf533f1"),
                new SpeechFile(GigaAmRepo, GigaAmRevision, "config.json", 747,
                    "4fcfd475591690a69ac45701efe44d12f435f7db12fef2200a80d88dc0699bdb"),
            ],
            RamMb: 1200, License: "MIT", Engine: SpeechEngine.Nemo, Languages: GigaAmLanguages),
        new(ParakeetV3Id, "Parakeet TDT v3",
            [
                new SpeechFile(ParakeetRepo, ParakeetRevision, "encoder-model.int8.onnx", 652183999,
                    "6139d2fa7e1b086097b277c7149725edbab89cc7c7ae64b23c741be4055aff09"),
                new SpeechFile(ParakeetRepo, ParakeetRevision, "decoder_joint-model.int8.onnx", 18202004,
                    "eea7483ee3d1a30375daedc8ed83e3960c91b098812127a0d99d1c8977667a70"),
                new SpeechFile(ParakeetRepo, ParakeetRevision, "nemo128.onnx", 139764,
                    "a9fde1486ebfcc08f328d75ad4610c67835fea58c73ba57e3209a6f6cf019e9f"),
                // not in LFS, hash taken from the file at that commit
                new SpeechFile(ParakeetRepo, ParakeetRevision, "vocab.txt", 93939,
                    "d58544679ea4bc6ac563d1f545eb7d474bd6cfa467f0a6e2c1dc1c7d37e3c35d"),
            ],
            RamMb: 900, License: "CC-BY-4.0", Engine: SpeechEngine.Nemo, Languages: ParakeetLanguages,
            ReplacedBy: ParakeetId),
        new(ParakeetEnglishId, "Parakeet TDT v2",
            [
                new SpeechFile(ParakeetEnglishRepo, ParakeetEnglishRevision, "encoder-model.int8.onnx", 652184014,
                    "3e0581fda6ab843888b51e56d7ee78b6d5bc3237ec113af1f732d1d5286aa155"),
                new SpeechFile(ParakeetEnglishRepo, ParakeetEnglishRevision, "decoder_joint-model.int8.onnx", 8998286,
                    "a449f49acd68979d418651dd2dcb737cc0f1bf0225e009e29ee326354edbf7d3"),
                new SpeechFile(ParakeetEnglishRepo, ParakeetEnglishRevision, "nemo128.onnx", 139764,
                    "a9fde1486ebfcc08f328d75ad4610c67835fea58c73ba57e3209a6f6cf019e9f"),
                // not in LFS, hash taken from the file at that commit
                new SpeechFile(ParakeetEnglishRepo, ParakeetEnglishRevision, "vocab.txt", 9384,
                    "ec182b70dd42113aff6c5372c75cac58c952443eb22322f57bbd7f53977d497d"),
            ],
            RamMb: 900, License: "CC-BY-4.0", Engine: SpeechEngine.Nemo, Languages: EnglishOnly,
            ReplacedBy: ParakeetId),
        // the fine-tune broke language detection, every phrase comes out as Hebrew
        new(HebrewId, "Whisper large-v3-turbo Hebrew (ivrit.ai)",
            [new SpeechFile(HebrewRepo, HebrewRevision, "ggml-ivrit-large-v3-turbo-q8_0.bin", 874188075,
                "123a936e686b06d45b52dc1790251a1418841352ca94079ae643d57893ffc9a6")],
            RamMb: 1100, License: "Apache-2.0", Languages: HebrewOnly),
        new(GeorgianId, "NVIDIA FastConformer Georgian",
            [
                new SpeechFile(GeorgianRepo, GeorgianRevision, "model.onnx", 458160971,
                    "48b5224bdcc229f2eb0ef8175eb0314fd6181f88073ac8c3a9a7201779916764"),
                // not in LFS, hash taken from the file at that commit
                new SpeechFile(GeorgianRepo, GeorgianRevision, "vocab.txt", 23251,
                    "a56cd6fbb72e8666ae3f8aab3752b3637a11a97de56724bfa25ba3915dd2f988"),
                OnnxVad,
            ],
            RamMb: 700, License: "CC-BY-4.0", Engine: SpeechEngine.Nemo, Languages: GeorgianOnly,
            ReplacedBy: GigaAmId),
        new(ArmenianId, "NVIDIA FastConformer Armenian",
            [
                new SpeechFile(ArmenianRepo, ArmenianRevision, "model.onnx", 458160971,
                    "09ed4278c8536193f5324ae5b1e21be3ef1abaa92779e8c7b4577644071b131a"),
                new SpeechFile(ArmenianRepo, ArmenianRevision, "vocab.txt", 12946,
                    "221b1dd978a2d8f4fe8a8e185e400c09f98d71c887de9099cb2f1154d321416b"),
                OnnxVad,
            ],
            RamMb: 700, License: "CC-BY-4.0", Engine: SpeechEngine.Nemo, Languages: ArmenianOnly,
            ReplacedBy: GigaAmId),
        new(BelarusianId, "NVIDIA FastConformer Belarusian",
            [
                new SpeechFile(BelarusianRepo, BelarusianRevision, "model.onnx", 458160971,
                    "dc68a87c0f7baf0151b4313fdef5910d22dbc2a60c388db53067bb11833f4813"),
                new SpeechFile(BelarusianRepo, BelarusianRevision, "vocab.txt", 14834,
                    "4f269128aa00ae362a159a42e90c00dbb252ac4b35646bc056061eff255e0c54"),
                OnnxVad,
            ],
            RamMb: 700, License: "CC-BY-4.0", Engine: SpeechEngine.Nemo, Languages: BelarusianOnly,
            ReplacedBy: GigaAmId),
        new(ArabicId, "NVIDIA FastConformer Arabic",
            [
                new SpeechFile(ArabicRepo, ArabicRevision, "model.onnx", 458160971,
                    "8a8f9bf632e26dc9e19f44a253db3cc8bb25678e36a3535c73407bc4be5e2533"),
                new SpeechFile(ArabicRepo, ArabicRevision, "vocab.txt", 12924,
                    "b5d39b52143723e71d997ed5dd8a68aa5facbd0a7c84a47669f83b0033d33164"),
                OnnxVad,
            ],
            RamMb: 700, License: "CC-BY-4.0", Engine: SpeechEngine.Nemo, Languages: ArabicOnly, WithoutGpu: true),
        new("whisper-large-v3-turbo-q5", "Whisper large-v3-turbo q5",
            [new SpeechFile(WhisperRepo, WhisperRevision, "ggml-large-v3-turbo-q5_0.bin", 574041195,
                "394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2")],
            RamMb: 800, License: "MIT"),
        new("whisper-large-v3-q5", "Whisper large-v3",
            [new SpeechFile(WhisperRepo, WhisperRevision, "ggml-large-v3-q5_0.bin", 1081140203,
                "d75795ecff3f83b5faa89d1900604ad8c780abd5739fae406de19f23ecd98ad1")],
            RamMb: 1900, License: "MIT"),
        new("whisper-small-q5", "Whisper small",
            [new SpeechFile(WhisperRepo, WhisperRevision, "ggml-small-q5_1.bin", 190085487,
                "ae85e4a935d7a567bd102fe55afc16bb595bdb618e11b2fc7591bc08120411bb")],
            RamMb: 350, License: "MIT"),
    ];

    public static SpeechModel? Find(string? id) =>
        Available.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.Ordinal));

    public static SpeechModel Default => Find(DefaultId)!;

    public static SpeechModel ForLanguage(SpeechModel chosen, string language, Func<SpeechModel, bool> installed)
    {
        bool Have(SpeechModel m) => m == chosen || installed(m);
        if (OwnModel(language) is { } own && Have(own))
            return own;
        return Available.FirstOrDefault(m => m.Languages is { Count: 1 } && m.Hears(language) && Have(m))
               ?? (chosen.Hears(language)
                   ? chosen
                   : Available.Where(m => m.Hears(language) && installed(m))
                         .OrderBy(m => m.Languages?.Count ?? int.MaxValue)
                         .FirstOrDefault() ?? chosen);
    }

    public static SpeechModel? OwnModel(string language) =>
        ForMainLanguage.TryGetValue(language, out var id) ? Find(id) : null;

    public static SpeechModel Recommended(bool hasGpu, IReadOnlyCollection<string> languages)
    {
        if (languages.FirstOrDefault() is { } main && ForMainLanguage.TryGetValue(main, out var own))
            return Find(own)!;
        if (hasGpu || languages.Count == 0)
            return Default;
        if (Available.FirstOrDefault(m => m.WithoutGpu && m.Hears(languages.First())) is { } fast)
            return fast;
        return new[] { Find(ParakeetId)!, Find(GigaAmId)! }.FirstOrDefault(m => languages.All(m.Hears)) ?? Default;
    }
}
