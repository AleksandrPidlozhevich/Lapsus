<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="Lapsus/Assets/theme-dark.svg">
  <img src="Lapsus/Assets/theme-light.svg" alt="Lapsus" width="320">
</picture>

### Types the word you meant, not the keys you hit.

Wrong-layout and typo corrector for Windows, macOS and Linux (Ubuntu). Works in any app, runs only on your machine.

[![Website](https://img.shields.io/badge/website-getlapsus.com-2f6fed)](https://getlapsus.com/)
[![Release](https://img.shields.io/github/v/release/AleksandrPidlozhevich/Lapsus?label=download&color=2f6fed)](https://github.com/AleksandrPidlozhevich/Lapsus/releases)
[![Platform](https://img.shields.io/badge/platform-Windows%20%7C%20macOS%20%7C%20Ubuntu-2f6fed)](#install)
[![Telemetry](https://img.shields.io/badge/telemetry-none-16a34a)](#privacy)

</div>

---

Press one hotkey — the line is fixed in place. No retyping, no waiting for the OS to switch layout.

| You typed | You get |
|-----------|---------|
| `dsnfyyz` | `вітання` |
| `ghbdtn` | `привет` |
| `kalhmera` | `καλημέρα` |
| `akuo` | `שלום` |
| `lvpfh` | `مرحبا` |
| `gamarjoba` | `გამარჯობა` |
| `ba8ev` | `բարև` |
| `dkssud` | `안녕` |
| `sch;n` | `schön` |
| `hello,` | `hello,` |

**Latin, Cyrillic, Greek, Hebrew, Arabic, Georgian, Armenian, Korean.**

## Install

<p>
  <a href="https://github.com/AleksandrPidlozhevich/Lapsus/releases/latest/download/Lapsus-win-Setup.exe"><img src="https://img.shields.io/badge/Windows-Installer%20(.exe)-2f6fed?style=for-the-badge&logo=windows&logoColor=white" alt="Windows Installer (.exe)"></a>
  <a href="https://github.com/AleksandrPidlozhevich/Lapsus/releases/latest/download/Lapsus-win-Portable.zip"><img src="https://img.shields.io/badge/Windows-Portable%20(.zip)-64748b?style=for-the-badge&logo=windows&logoColor=white" alt="Windows Portable (.zip)"></a>
  <a href="https://github.com/AleksandrPidlozhevich/Lapsus/releases/latest/download/Lapsus-win.msi"><img src="https://img.shields.io/badge/Windows-MSI%20(IT)-0f172a?style=for-the-badge&logo=windows&logoColor=white" alt="Windows MSI"></a>
</p>
<p>
  <a href="https://github.com/AleksandrPidlozhevich/Lapsus/releases/latest/download/Lapsus-osx.dmg"><img src="https://img.shields.io/badge/macOS-Apple%20silicon%20(.dmg)-111827?style=for-the-badge&logo=apple&logoColor=white" alt="macOS Apple silicon (.dmg)"></a>
  <a href="https://github.com/AleksandrPidlozhevich/Lapsus/releases/latest/download/Lapsus-linux-amd64.deb"><img src="https://img.shields.io/badge/Ubuntu-24.04%2B%20(.deb)-e95420?style=for-the-badge&logo=ubuntu&logoColor=white" alt="Ubuntu 24.04 or newer (.deb)"></a>
</p>

Also on [getlapsus.com](https://getlapsus.com/) and the [latest release](https://github.com/AleksandrPidlozhevich/Lapsus/releases/latest).

- **Windows** — `Setup.exe` installs per-user (no admin). Not code-signed, so SmartScreen may warn — *More info* → *Run anyway*. Portable `.zip` needs no installer. MSI is for IT ([msiexec notes](#msi-for-it)).
- **macOS** — Apple silicon `.dmg`, notarized by Apple. On first run, allow Lapsus in System Settings → Privacy & Security → **Accessibility** (macOS 27.0–27.2: **Device Control and Data Access**; 27.3 and later: **System & App Protection Override** — click **+**, choose Lapsus and override system protections; *Choose Apps* is not enough). Access given before an update to 27.3 stays.
- **Ubuntu** 24.04 or newer, 64-bit Intel/AMD, GNOME desktop — `sudo apt install ./Lapsus-linux-amd64.deb`, log out and back in, open Lapsus and press the button that switches its GNOME extension on ([what is different](#linux)).

Updates come from the tray menu; on Ubuntu, install the new `.deb`. Nothing else to install.

## What it can do

- **Fix the current line** on a hotkey. Press again to cycle other readings, again to restore exactly what you typed.
- **Fix a word after Space** (opt-in). Leaves `myVar`, URLs, ALL-CAPS and very short words alone — unless the line has already switched, then `d` follows as `в`. Out of the box only layouts switch; typo fixing on the fly is a second switch (a name one letter from a dictionary word is not a typo). Backspace right after a fix restores what you typed; a word you put back three times is left alone from then on (how many times, or never, is up to you: **Words to leave alone**). Opt-in, it can learn which word you write after which (kept in `%APPDATA%\Lapsus\pairs.tsv`), so a typo becomes the word you usually mean there.
- **Word hints** (opt-in). The likeliest word shows by the caret as you type — the commonest one in your layout's language that starts with your letters, or, with learning on, the word you usually write next. Tab types it; with nothing shown, Tab is just Tab. Off in password fields and in apps set to hotkey only.
- **Undo Caps Lock / Shift slips**: `hELLO HOW ARE YOU` → `Hello how are you`, `HEllo` → `Hello`. Same hotkey; with typo fixing on, also after Space. `iPhone`, `mRNA`, `IDs` stay as they are.
- **Fix a selection** — any text, any age, even after a mouse click. Clipboard is borrowed and handed back exactly as it was.
- **Three more selection keys** (no dictionary needed): cycle **case** (UPPER → lower → Sentence → Every Word, Greek final sigma included); **transliterate** Cyrillic/Greek ⇄ Latin (Ukrainian 2010, Bulgarian 2009, Belarusian, Macedonian, Russian, ELOT 743 for Greek); turn a **visually reversed** Hebrew or Arabic line the right way round.
- **Layout badge** (opt-in) next to the caret — so the mistake does not happen. In browsers and Electron apps the badge flashes by the pointer when the layout changes; it also flashes blue where a word was fixed without being asked.
- **Voice typing** (opt-in): hold Ctrl+Win (⌃⌥ on Mac) while you speak and let go; a short press records until the next one. English terms stay Latin (`pull request`, `GitHub`); a glossary teaches your own names. [More below.](#voice-typing-optional)
- **Translate** (opt-in, offline): select text and press a key — it is replaced by its translation into the one language you chose. A second voice key types what you said already translated. [More below.](#translation-optional)
- **Stay out of the way**: skip named apps entirely, or “Hotkey only” (hotkey + selection keys, no Space fix — for editors/terminals). Password fields never reach the buffer. Chinese / Japanese / Korean IME typing is left to the IME; with the English layout on, `dkssud` still fixes on the hotkey, and a selection fixes either way round.
- **Pause** from the tray (15 min, an hour, or until you bring it back). During a full-screen game it steps aside by itself: no keyboard hook, no floating microphone button, every AI model out of memory, and on Windows a low process priority.
- **New layout notice**: if a layout has no dictionary yet, Library offers it in one click — nothing downloads until you ask.
- **Export / import** settings, leave-alone words and excluded apps to another computer.
- **First launch** walks through what Lapsus does, downloads word lists for your layouts, and gives a field to try the hotkey. Settings can show it again and keeps a count of fixes.
- **26 UI languages**, right-to-left included.

### Three brains, one hotkey

| Brain | Needs | What it does |
|-------|-------|--------------|
| **Dictionary** (default) | a word list | Ranks every reading — as typed, remapped through each layout, each also typo-fixed — and switches only past a confidence threshold. |
| **Layout switch only** | nothing | One character for another. No word list, no threshold. |
| **Neural** (opt-in) | a local model | A small LLM picks among the same readings in context; the dictionary brain advises when a word list is installed, and stands in while the model is not loaded. |

## Screenshots

<table>
  <tr>
    <td width="50%"><img src="docs/images/settings-general.png" alt="General settings (Windows)"></td>
    <td width="50%"><img src="docs/images/settings-hotkeys.png" alt="Hotkeys (macOS)"></td>
  </tr>
  <tr>
    <td><img src="docs/images/settings-apps.png" alt="Excluded applications (Windows)"></td>
    <td><img src="docs/images/settings-library.png" alt="Dictionaries (macOS)"></td>
  </tr>
  <tr>
    <td><img src="docs/images/settings-ai.png" alt="Local models (Windows)"></td>
    <td><img src="docs/images/settings-voice.png" alt="Voice typing (macOS)"></td>
  </tr>
</table>

## Dictionaries

Not bundled — nothing downloads until you click Download in **Settings → Library**. **35** languages across the eight scripts: a frequency list, and for most of them also Hunspell so a rare word form still counts. Sources and licenses are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Files live in `%APPDATA%\Lapsus\dictionaries` (platform-equivalent on macOS), outside the install folder.

## Local models (optional)

**Settings → AI** turns the neural brain on. Two curated packs — Qwen3 0.6B (default) and Qwen3 1.7B — plus a Hugging Face search that keeps only runnable ONNX GenAI packs. Pick **Auto / CPU / GPU** (DirectML on Windows, WebGPU on Apple Silicon, CUDA where a pack ships it; always falls back to CPU). A short correction is roughly a third of a second on a small pack. After 15 minutes without corrections (or when you choose) the model leaves memory; the next correction brings it back, and the dictionary answers while it loads. When the computer runs short of memory, every idle AI model (voice and translation too) leaves after a minute; one set to “Never” stays. Files: `%APPDATA%\Lapsus\models\{id}`.

## Voice typing (optional)

**Settings → Voice** downloads the speech model; the hotkey is on the Hotkeys tab. Hold while you speak and let go, or tap once for hands-free and tap again to finish — Esc throws it away. A microphone badge sits at the cursor; a short tone marks start and end (can be turned off). On Windows a small button at the bottom of the screen starts or finishes without taking focus. The password-field setting does not apply — dictation only types into the field.

- **Whisper** large-v3-turbo (default), a smaller download of the same, full large-v3, or Whisper small — GPU where available (Vulkan / Metal), else CPU.
- **No GPU?** Parakeet Ultra is suggested (under a second a phrase on CPU, 24 European languages), or GigaAM v4 when your main language is Russian and any other is English (faster and a third of the size). Belarusian, Georgian and Armenian get GigaAM Multilingual v2 (21 languages, also on CPU); Greek and Arabic get Cohere Transcribe 2 Nano (14 languages, also on CPU, with Korean, Japanese, Chinese and Vietnamese); Hebrew gets ivrit.ai’s turbo fine-tune.
- **The model follows the layout** — each dictation picks a downloaded model for that language. Long speech is typed in chunks as you pause. English terms stay Latin (`пулл реквест` → `pull request`); the glossary takes your own (`Kubernetes|кубер`) and can learn from a backspace-and-retype right after dictating. Silence is cut with Silero VAD before recognition.
- On a Mac the first dictation asks for the microphone. Models land in `%APPDATA%\Lapsus\speech`.

## Translation (optional)

Turn on **Translation** in **Settings → AI**: its card then downloads the model and sets the one language everything is translated into. Then give keys to **Translate** (under selection actions) and, if you use voice typing, to **Voice typing with translation**.

- **Selection or the line you typed** — select text in any app, or just type a line, and press the key; it is replaced by the translation. Press again to put the original back. The spaces and line breaks around it stay; typing while it works cancels it; a long text goes paragraph by paragraph.
- **Both ways** — text already in the target language goes into your own (your first layout's, or the one you pick), so one key covers replies in both directions.
- **Show translation** — a second key shows the translation in a window by the pointer and changes nothing: for messages, pages and other text you cannot edit. Copy takes it.
- **What stays** — links, `code`, e-mail addresses, @mentions, #channels and {placeholders} are never translated. Terms: a word alone stays as written, `word = translation` is always translated that way. Style: as written, formal or informal. An app can have its own language (Slack → English, Telegram → Ukrainian).
- **Voice** — speak in your own language; nothing is typed while you talk, then the whole dictation goes in translated. If the translation fails, what you said is typed as it was. Needs voice typing to be on.
- **Model** — Tencent [Hy-MT3](https://huggingface.co/tencent/Hy-MT3-1.8B-GGUF) (Apache-2.0): any of its 102 languages can be the target, Lapsus’s own and the rest (Japanese, Chinese, Hindi, Swahili…). Sizes: 1.8B (1.3 GB, default), 1.8B Q8 (1.9 GB) or 7B (5.1 GB, for a graphics card). It runs through llama.cpp: on the graphics card where there is one (Vulkan on Windows, Metal on a Mac) — about 0.1 s a phrase — or on the processor if you pick that, a second or two. It loads on the first translation (a “…” badge shows while it does) and unloads after 15 minutes idle, or when you choose — never included. The tray keeps the last translations for 30 minutes (memory only); the Statistics tab counts them. Files: `%APPDATA%\Lapsus\translation`.

## Privacy

Everything runs on your computer. No telemetry, no account, no cloud for your text. Voice stays in memory until it is typed. The only typing Lapsus keeps is the word pairs you can let it learn: off by default, never sent, and one click forgets them.

Online only when you download dictionaries or models, check for updates, or activate a license. Full policy: [getlapsus.com/en/privacy/app](https://getlapsus.com/en/privacy/app/).

## Linux

Wayland shows an ordinary program neither the keys, nor the window in front, nor the clipboard, so Lapsus takes the keyboard from the kernel and asks a small GNOME extension of its own for the rest.

- **Keyboard access is per user, not per program.** The package lets the person sitting at the computer read its keyboards and mice, which means any program they run could do so too. Without that no hotkey can be swallowed on Wayland.
- On the lock screen and in another user's session Lapsus lets the keyboard go.
- Needs GNOME 46–50; KDE, Xfce and others do not work yet, nor do Snap and Flatpak.
- Not there yet: the layout badge and word hints at the caret, the floating microphone button, stepping aside for games, choosing a microphone (the one from GNOME's sound settings is used), AI on the graphics card.
- Files are in `~/.config/Lapsus`.

## Price

**Free for private use** (freelancers included). Organisations need a per-seat license after a 30-day trial — [pricing](https://getlapsus.com/en/pricing/). Reminder only on managed PCs; nothing is locked.

## MSI for IT

```cmd
msiexec /i Lapsus-win.msi /qn ALLUSERS=1 VELOPACK_INSTALLDIR="C:\Program Files\Lapsus"
msiexec /i Lapsus-win.msi /qn VELOPACK_INSTALLDIR="%LocalAppData%\Lapsus"
```

Always set `VELOPACK_INSTALLDIR`. Individuals should use `Setup.exe` (in-app updates without elevation).

## License & building

[Business Source License 1.1](LICENSE) — see [COMMERCIAL-USE.md](COMMERCIAL-USE.md). Third-party notices: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

```bash
dotnet run --project Lapsus/Lapsus.csproj
```

Installers: **[scripts/BUILDING.md](scripts/BUILDING.md)**.
