import Clutter from 'gi://Clutter';
import Gio from 'gi://Gio';
import GLib from 'gi://GLib';
import IBus from 'gi://IBus';
import Meta from 'gi://Meta';
import Shell from 'gi://Shell';
import St from 'gi://St';

import * as Main from 'resource:///org/gnome/shell/ui/main.js';
import * as Keyboard from 'resource:///org/gnome/shell/ui/status/keyboard.js';
import * as IBusManager from 'resource:///org/gnome/shell/misc/ibusManager.js';
import * as KeyboardManager from 'resource:///org/gnome/shell/misc/keyboardManager.js';
import {Extension} from 'resource:///org/gnome/shell/extensions/extension.js';

const NAME = 'com.lapsus.Shell';
const PATH = '/com/lapsus/Shell';

// State: window, pid, app id, input source type and id, whether a password field has the focus.
const INTERFACE = `
<node>
  <interface name="${NAME}">
    <method name="GetState">
      <arg type="t" direction="out"/><arg type="u" direction="out"/><arg type="s" direction="out"/>
      <arg type="s" direction="out"/><arg type="s" direction="out"/><arg type="b" direction="out"/>
    </method>
    <signal name="StateChanged">
      <arg type="t"/><arg type="u"/><arg type="s"/><arg type="s"/><arg type="s"/><arg type="b"/>
    </signal>
    <method name="GetKeyboard">
      <arg name="sources" type="a(ss)" direction="out"/>
      <arg name="options" type="s" direction="out"/>
      <arg name="repeatDelay" type="u" direction="out"/>
    </method>
    <signal name="KeyboardChanged"/>
    <method name="ActivateSource">
      <arg name="type" type="s" direction="in"/><arg name="id" type="s" direction="in"/>
      <arg name="marker" type="s" direction="in"/><arg type="b" direction="out"/>
    </method>
    <method name="ListApps"><arg type="a(ss)" direction="out"/></method>
    <method name="GetPointer"><arg type="i" direction="out"/><arg type="i" direction="out"/></method>
    <method name="GetClipboard">
      <arg name="serial" type="u" direction="out"/><arg name="text" type="s" direction="out"/>
    </method>
    <method name="SetClipboard"><arg type="s" direction="in"/></method>
    <method name="SaveClipboard"/>
    <method name="RestoreClipboard"/>
  </interface>
</node>`;

const CLIPBOARD = St.ClipboardType.CLIPBOARD;

// shortcut: one format is put back, so rich text returns plain; offer all once Meta has a multi-format memory source
const KEPT_FORMATS = [
    'x-special/gnome-copied-files', 'text/plain;charset=utf-8', 'UTF8_STRING', 'text/plain',
    'image/png', 'text/uri-list', 'text/html',
];

export default class LapsusExtension extends Extension {
    enable() {
        this._serial = 0;
        this._saved = null;
        this._contentPurpose = 0;
        this._last = '';
        this._sources = Keyboard.getInputSourceManager();
        this._inputSettings = new Gio.Settings({schema_id: 'org.gnome.desktop.input-sources'});
        this._repeatSettings = new Gio.Settings({schema_id: 'org.gnome.desktop.peripherals.keyboard'});

        this._links = [
            [global.display, 'notify::focus-window', () => this._changed()],
            [global.stage, 'notify::key-focus', () => this._changedSoon()],
            [global.display.get_selection(), 'owner-changed', (_selection, type) => {
                if (type === Meta.SelectionType.SELECTION_CLIPBOARD)
                    this._serial++;
            }],
            [this._sources, 'current-source-changed', () => this._changed()],
            [this._sources, 'sources-changed', () => this._emit('KeyboardChanged', null)],
            [this._inputSettings, 'changed::xkb-options', () => this._emit('KeyboardChanged', null)],
            [this._repeatSettings, 'changed', () => this._emit('KeyboardChanged', null)],
            [IBusManager.getIBusManager(), 'set-content-type', (_manager, purpose) => {
                this._contentPurpose = purpose;
                this._changed();
            }],
        ].map(([object, signal, run]) => [object, object.connect(signal, run)]);

        this._dbus = Gio.DBusExportedObject.wrapJSObject(INTERFACE, this);
        this._dbus.export(Gio.DBus.session, PATH);
        this._name = Gio.bus_own_name_on_connection(
            Gio.DBus.session, NAME, Gio.BusNameOwnerFlags.NONE, null, null);
    }

    // GNOME also calls this when the screen locks: the name goes away and Lapsus lets the keyboard go,
    // so it never sees the password typed there.
    disable() {
        if (this._name)
            Gio.bus_unown_name(this._name);
        this._dbus?.unexport();
        for (const [object, id] of this._links ?? [])
            object.disconnect(id);
        if (this._idle)
            GLib.source_remove(this._idle);
        this._name = this._dbus = this._links = this._idle = this._saved = null;
        this._sources = this._inputSettings = this._repeatSettings = null;
    }

    _emit(signal, value) {
        this._dbus?.emit_signal(signal, value);
    }

    _changed() {
        // the layout switcher and Alt+Tab pop up for a moment; the window under them is still the one typed in
        if (!this._dbus || Main.actionMode === Shell.ActionMode.POPUP)
            return;

        const state = this.GetState();
        const key = JSON.stringify(state);
        if (key === this._last)
            return;

        this._last = key;
        this._emit('StateChanged', new GLib.Variant('(tusssb)', state));
    }

    // the shell moves the key focus before it updates its action mode
    _changedSoon() {
        this._changed();
        this._idle ??= GLib.idle_add(GLib.PRIORITY_DEFAULT, () => {
            this._idle = null;
            this._changed();
            return GLib.SOURCE_REMOVE;
        });
    }

    GetState() {
        const source = this._sources.currentSource;
        // in the overview or a shell dialog (polkit's password) the keys do not reach the window
        const inWindow = Main.actionMode === Shell.ActionMode.NORMAL || Main.actionMode === Shell.ActionMode.POPUP;
        const window = inWindow ? global.display.focus_window : null;
        const app = window ? Shell.WindowTracker.get_default().get_window_app(window) : null;
        const id = app && !app.is_window_backed() ? app.get_id() : window?.get_wm_class();
        const password = this._contentPurpose === IBus.InputPurpose.PASSWORD ||
            this._contentPurpose === IBus.InputPurpose.PIN ||
            Main.inputMethod?._purpose === IBus.InputPurpose.PASSWORD;
        return [
            window?.get_id() ?? 0, Math.max(0, window?.get_pid() ?? 0), appName(id),
            source?.type ?? '', source?.id ?? '', password,
        ];
    }

    GetKeyboard() {
        const sources = Object.values(this._sources.inputSources).map(s => [s.type, s.id]);
        const delay = this._repeatSettings.get_boolean('repeat')
            ? this._repeatSettings.get_uint('delay') : 0xffffffff;
        return [sources, this._inputSettings.get_strv('xkb-options').join(','), delay];
    }

    async ActivateSourceAsync([type, id, marker], invocation) {
        const source = Object.values(this._sources.inputSources).find(s => s.type === type && s.id === id);
        if (source) {
            await keysDelivered(Number(marker));
            await Promise.race([activate(source), sleep(500)]);
            // GNOME 49+ applies the keymap asynchronously; keys sent before that would use the old layout
            const keyboard = KeyboardManager.getKeyboardManager();
            for (let i = 0; i < 40 && keyboard._current && keyboard._current.id !== source.xkbId; i++)
                await sleep(5);
            // older ones hand it to the input thread and do not say when it got there
            await sleep(10);
        }
        invocation.return_value(new GLib.Variant('(b)', [!!source]));
    }

    ListApps() {
        return Shell.AppSystem.get_default().get_running().map(app => [appName(app.get_id()), app.get_name()]);
    }

    GetPointer() {
        const [x, y] = global.get_pointer();
        return [Math.round(x), Math.round(y)];
    }

    async GetClipboardAsync(_params, invocation) {
        const serial = this._serial;
        const text = await new Promise(done =>
            St.Clipboard.get_default().get_text(CLIPBOARD, (_clipboard, value) => done(value)));
        invocation.return_value(new GLib.Variant('(us)', [serial, text ?? '']));
    }

    SetClipboard(text) {
        St.Clipboard.get_default().set_text(CLIPBOARD, text);
    }

    // kept here, so what the user copied never leaves the shell
    async SaveClipboardAsync(_params, invocation) {
        const clipboard = St.Clipboard.get_default();
        const offered = clipboard.get_mimetypes(CLIPBOARD);
        const format = KEPT_FORMATS.find(f => offered.includes(f));
        this._saved = null;
        if (format) {
            // the bytes are freed after the callback, so they are copied inside it
            const bytes = await new Promise(done =>
                clipboard.get_content(CLIPBOARD, format, (_clipboard, value) =>
                    done(value?.get_size() > 0 ? Uint8Array.from(value.toArray()) : null)));
            if (bytes)
                this._saved = [format, bytes];
        }
        invocation.return_value(null);
    }

    RestoreClipboard() {
        const clipboard = St.Clipboard.get_default();
        if (!this._saved) {
            clipboard.set_text(CLIPBOARD, '');
            return;
        }

        const [format, bytes] = this._saved;
        this._saved = null;
        if (format.startsWith('text/plain') || format === 'UTF8_STRING')
            clipboard.set_text(CLIPBOARD, new TextDecoder().decode(bytes));
        else
            clipboard.set_content(CLIPBOARD, format, new GLib.Bytes(bytes));
    }
}

function appName(id) {
    return (id ?? '').replace(/\.desktop$/, '');
}

// IBus loses the keys it gets while it changes engines, and GNOME changes the engine with every layout.
// The shell does not say when that is done, so its call is caught on the way.
function activate(source) {
    const manager = IBusManager.getIBusManager();
    const setEngine = manager.setEngine;
    let done;
    manager.setEngine = (...args) => (done = setEngine.apply(manager, args));
    try {
        source.activate(true);
    } finally {
        delete manager.setEngine;
    }
    return done;
}

// The keys before the switch. Lapsus taps the marker key after the last of them; once it is here, they are all with IBus,
// where one more is sent after them and waited for: the release of a key that means nothing.
async function keysDelivered(marker) {
    let filter;
    const seen = new Promise(done => {
        filter = Clutter.Event.add_filter(global.stage, event => {
            if (event.type() === Clutter.EventType.KEY_PRESS && event.get_key_code() - 8 === marker)
                done();
            return Clutter.EVENT_PROPAGATE;
        });
    });
    await Promise.race([seen, sleep(300)]);
    Clutter.Event.remove_filter(filter);

    const context = Main.inputMethod?._context;
    if (!context)
        return;

    const answered = new Promise(done => context.process_key_event_async(
        IBus.KEY_VoidSymbol, 0, IBus.ModifierType.RELEASE_MASK, 300, null, () => done()));
    await Promise.race([answered, sleep(300)]);
}

function sleep(ms) {
    return new Promise(done => GLib.timeout_add(GLib.PRIORITY_DEFAULT, ms, () => {
        done();
        return GLib.SOURCE_REMOVE;
    }));
}
