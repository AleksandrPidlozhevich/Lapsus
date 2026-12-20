using Lapsus.Core.Layout;
using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using System.Text;
using static Lapsus.Input.LinuxNative;

namespace Lapsus.Input;

internal readonly record struct LinuxStroke(int Code, bool Shift, bool AltGr);

// One GNOME input source compiled by libxkbcommon: what its keys type, and which key types a character.
[SupportedOSPlatform("linux")]
internal sealed class LinuxKeymap : IDisposable
{
    // the order of InstalledLayouts.KeyScanCodes; on these keys the kernel's codes are the scan codes
    private static readonly int[] SlotCodes =
    [
        0x1E, 0x30, 0x2E, 0x20, 0x12, 0x21, 0x22, 0x23, 0x17, 0x24, 0x25, 0x26, 0x32,
        0x31, 0x18, 0x19, 0x10, 0x13, 0x1F, 0x14, 0x16, 0x2F, 0x11, 0x2D, 0x15, 0x2C,
        0x0B, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A,
        0x27, 0x0D, 0x33, 0x0C, 0x34, 0x35, 0x29, 0x1A, 0x2B, 0x1B, 0x28,
        0x56
    ];

    private const int EvdevOffset = 8;
    private const int LockedModifiers = 1 << 2;

    private static readonly Lazy<nint> Context = new(() => xkb_context_new(0));

    private readonly nint _keymap;
    private readonly nint _state;
    private readonly Dictionary<char, LinuxStroke> _strokes = [];

    private LinuxKeymap(string type, string id, nint keymap)
    {
        (Type, Id, _keymap) = (type, id, keymap);
        _state = xkb_state_new(keymap);
        ReadStrokes();
        Layout = BuildLayout();
    }

    public string Type { get; }

    public string Id { get; }

    public string LayoutId => Layout.LayoutId;

    public InstalledLayout Layout { get; }

    public static string LayoutIdOf(string type, string id) => $"{type}:{id}";

    // "us", "us+dvorak", or an IBus engine that only echoes a layout: "xkb:us:dvorak:eng"
    public static LinuxKeymap? Create(string type, string id, string options)
    {
        string layout, variant;
        if (type == "ibus")
        {
            if (!IsPlainEngine(id))
                return null;
            var parts = id.Split(':');
            (layout, variant) = (parts[1], parts.Length > 2 ? parts[2] : "");
        }
        else
        {
            var parts = id.Split('+', 2);
            (layout, variant) = (parts[0], parts.Length > 1 ? parts[1] : "");
        }

        var names = new RuleNames { Rules = "evdev", Model = "pc105", Layout = layout, Variant = variant, Options = options };
        var keymap = Context.Value == 0 ? 0 : xkb_keymap_new_from_names(Context.Value, names, 0);
        return keymap == 0 ? null : new LinuxKeymap(type, id, keymap);
    }

    public static bool IsPlainEngine(string id) => id.StartsWith("xkb:", StringComparison.Ordinal);

    public bool CapsLocked => xkb_state_mod_name_is_active(_state, "Lock", LockedModifiers) > 0;

    public void Update(int code, bool down) => xkb_state_update_key(_state, Key(code), down ? 1 : 0);

    public uint Symbol(int code) => xkb_state_key_get_one_sym(_state, Key(code));

    public bool TryStroke(char ch, out LinuxStroke stroke) => _strokes.TryGetValue(ch, out stroke);

    public bool CanType(string text)
    {
        foreach (var ch in text)
            if (!_strokes.ContainsKey(ch))
                return false;
        return true;
    }

    public void Dispose()
    {
        xkb_state_unref(_state);
        xkb_keymap_unref(_keymap);
    }

    private static uint Key(int code) => (uint)(code + EvdevOffset);

    private void ReadStrokes()
    {
        _strokes['\t'] = new LinuxStroke(LinuxKeys.Tab, false, false);
        foreach (var (shift, altGr) in new[] { (false, false), (true, false), (false, true), (true, true) })
            WithModifiers(shift, altGr, () =>
            {
                for (var code = 0; code <= 86; code++)
                    if (LinuxKeys.IsTyping(code) && CharOf(Symbol(code)) is var ch and not '\0')
                        _strokes.TryAdd(ch, new LinuxStroke(code, shift, altGr));
            });
    }

    private void WithModifiers(bool shift, bool altGr, Action read)
    {
        if (shift) Update(LinuxKeys.LeftShift, true);
        if (altGr) Update(LinuxKeys.RightAlt, true);
        read();
        if (altGr) Update(LinuxKeys.RightAlt, false);
        if (shift) Update(LinuxKeys.LeftShift, false);
    }

    private InstalledLayout BuildLayout()
    {
        var deadKeys = new List<DeadKey>();
        var ligatures = new List<Ligature>();
        var slots = BuildSlots(false, deadKeys, ligatures);
        var shiftedSlots = BuildSlots(true, deadKeys, ligatures);
        var script = Scripts.Dominant(slots);
        var (language, target) = LayoutLanguageResolver.Resolve(
            script, slots, LayoutLanguageResolver.FromXkbLayout(Id, script));
        var shifted = script is { } s && Scripts.IsCaseless(s)
            ? shiftedSlots
            : KeyboardMap.ShiftedSymbolsOnly(slots, shiftedSlots);

        return new InstalledLayout(LayoutIdOf(Type, Id), 0, script, language, target,
            new KeyboardMap(slots, shifted, script is Script.Latin or null ? null : deadKeys, ligatures));
    }

    private char[] BuildSlots(bool shifted, List<DeadKey> deadKeys, List<Ligature> ligatures)
    {
        var slots = new char[SlotCodes.Length];
        WithModifiers(shifted, false, () =>
        {
            for (var i = 0; i < slots.Length; i++)
            {
                var symbol = Symbol(SlotCodes[i]);
                if (AccentOf(symbol) is { } accent)
                {
                    deadKeys.Add(new DeadKey(i, shifted, accent));
                    continue;
                }

                var ch = CharOf(symbol);
                // Arabic lam-alef is one presentation form here, two letters in the word lists
                if (ch is >= '\uFEF5' and <= '\uFEFC')
                    ligatures.Add(new Ligature(i, shifted, ch.ToString().Normalize(NormalizationForm.FormKC)));
                else
                    slots[i] = shifted ? ch : char.ToLowerInvariant(ch);
            }
        });
        return slots;
    }

    private static char CharOf(uint symbol) =>
        xkb_keysym_to_utf32(symbol) is var code and >= ' ' and not 0x7F and <= 0xFFFF ? (char)code : '\0';

    private static char? AccentOf(uint symbol) => symbol switch
    {
        0xFE50 => '`',
        0xFE51 => '´',
        0xFE52 => '^',
        0xFE53 => '~',
        0xFE55 => '˘',
        0xFE56 => '˙',
        0xFE57 => '¨',
        0xFE58 => '˚',
        0xFE59 => '˝',
        0xFE5A => 'ˇ',
        0xFE5B => '¸',
        0xFE5C => '˛',
        _ => null
    };

    // Turns key symbols into what the application gets, dead keys and Compose included.
    public sealed class Composer
    {
        private readonly nint _compose;

        public Composer()
        {
            var locale = "C";
            foreach (var name in new[] { "LC_ALL", "LC_CTYPE", "LANG" })
                if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value)
                {
                    locale = value;
                    break;
                }

            var table = Context.Value == 0 ? 0 : xkb_compose_table_new_from_locale(Context.Value, locale, 0);
            _compose = table == 0 ? 0 : xkb_compose_state_new(table, 0);
        }

        public void Reset()
        {
            if (_compose != 0)
                xkb_compose_state_reset(_compose);
        }

        public string Feed(uint symbol)
        {
            const int composing = 1, composed = 2, cancelled = 3;
            if (_compose != 0)
            {
                xkb_compose_state_feed(_compose, symbol);
                switch (xkb_compose_state_get_status(_compose))
                {
                    case composing:
                    case cancelled:
                        return "";
                    case composed:
                        var buffer = new byte[32];
                        var length = xkb_compose_state_get_utf8(_compose, buffer, (nuint)buffer.Length);
                        return Encoding.UTF8.GetString(buffer, 0, Math.Min(length, buffer.Length - 1));
                }
            }

            return CharOf(symbol) is var ch and not '\0' ? ch.ToString() : "";
        }
    }
}
