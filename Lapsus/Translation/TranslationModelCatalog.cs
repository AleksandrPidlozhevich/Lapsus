using Lapsus.Speech;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Lapsus.Translation;

public static class TranslationModelCatalog
{
    private const string License = "Apache-2.0";
    private const string SmallRepo = "tencent/Hy-MT3-1.8B-GGUF";
    private const string SmallRevision = "02969629feae5b30a9c084179517a5de188f8862";
    private const string LargeRepo = "tencent/Hy-MT3-7B-GGUF";
    private const string LargeRevision = "4447cb3fa166b0a9b7219fe942a7fa979ac46423";

    public const string DefaultId = "hy-mt3-1.8b-q4";

    public static readonly IReadOnlyList<SpeechModel> Available =
    [
        new(DefaultId, "Hy-MT3 1.8B",
            [new SpeechFile(SmallRepo, SmallRevision, "Hy-MT3-1.8B-Q4_K_M.gguf", 1348432160,
                "bae6e591103654ff43ef0de7d1492f6e6df1f955505f6bb2cc52e86fc399a942")],
            RamMb: 1800, License: License, Engine: SpeechEngine.Translation),
        new("hy-mt3-1.8b-q8", "Hy-MT3 1.8B Q8",
            [new SpeechFile(SmallRepo, SmallRevision, "Hy-MT3-1.8B-Q8_0.gguf", 1908528448,
                "03e246991a57d31fe01ac203331e032eabd327ffd0098e570411b811f6119af8")],
            RamMb: 2400, License: License, Engine: SpeechEngine.Translation),
        new("hy-mt3-7b-q4", "Hy-MT3 7B",
            [new SpeechFile(LargeRepo, LargeRevision, "Hy-MT3-7B-Q4_K_M.gguf", 5145531232,
                "e08a5098918c6615e1a84fbe714637237bfdc832e17761bdde4bb65878eb17c9")],
            RamMb: 6000, License: License, Engine: SpeechEngine.Translation),
    ];

    public static SpeechModel Find(string? id) =>
        Available.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.Ordinal)) ?? Available[0];

    public static SpeechModelStore CreateStore() => new(directory: Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Lapsus", "translation"));
}
