#!/usr/bin/env bash
set -euo pipefail

# Builds the .deb for Ubuntu. Not a Snap or Flatpak: their sandboxes allow neither /dev/uinput nor a GNOME extension.

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
VERSION="${1:-$(tr -d '[:space:]' < "$ROOT/VERSION")}"
EXTENSION="lapsus@getlapsus.com"

BUILD_DIR="$ROOT/build/linux"
PACKAGE="$BUILD_DIR/package"
OUTPUT="$BUILD_DIR/Releases/Lapsus-linux-amd64.deb"
FILES="$ROOT/Lapsus/Packaging/Linux"

rm -rf "$PACKAGE"
mkdir -p "$PACKAGE/DEBIAN" "$BUILD_DIR/Releases"

echo "==> Publishing (linux-x64, v$VERSION)"
dotnet publish "$ROOT/Lapsus/Lapsus.csproj" -c Release -r linux-x64 --self-contained \
  -p:PublishSingleFile=false -o "$PACKAGE/opt/lapsus"

echo "==> Adding the desktop entry, udev rule and GNOME extension"
install -Dm644 "$FILES/lapsus.desktop" "$PACKAGE/usr/share/applications/lapsus.desktop"
install -Dm644 "$ROOT/Lapsus/Assets/icon-light.svg" "$PACKAGE/usr/share/icons/hicolor/scalable/apps/lapsus.svg"
install -Dm644 "$FILES/70-lapsus.rules" "$PACKAGE/usr/lib/udev/rules.d/70-lapsus.rules"
install -Dm644 /dev/stdin "$PACKAGE/usr/lib/modules-load.d/lapsus.conf" <<< "uinput"
install -Dm644 -t "$PACKAGE/usr/share/gnome-shell/extensions/$EXTENSION" "$FILES/extension/"*
install -Dm644 "$ROOT/LICENSE" "$PACKAGE/usr/share/doc/lapsus/copyright"
install -Dm644 "$ROOT/THIRD-PARTY-NOTICES.md" "$PACKAGE/usr/share/doc/lapsus/THIRD-PARTY-NOTICES.md"

# group-writable or owner-only bits of the build machine must not reach /opt
find "$PACKAGE/opt" -type d -exec chmod 755 {} + -o -type f -exec chmod 644 {} +
chmod 755 "$PACKAGE/opt/lapsus/Lapsus"

cat > "$PACKAGE/DEBIAN/control" <<CONTROL
Package: lapsus
Version: $VERSION
Architecture: amd64
Maintainer: Lapsus <info@getlapsus.com>
Homepage: https://getlapsus.com/
Section: utils
Priority: optional
Installed-Size: $(du -sk "$PACKAGE/opt" | cut -f1)
Depends: gnome-shell (>= 46), xwayland | xserver-xorg-core, libc6, libgcc-s1, libstdc++6, libgomp1, libicu74 | libicu76 | libicu78, libssl3t64 | libssl3, libxkbcommon0, libpulse0, libfontconfig1, libx11-6, libxext6, libxi6, libxrandr2, libxcursor1, libice6, libsm6
Description: keyboard layout and typo corrector
 Fixes a line typed in the wrong keyboard layout, and typos, on one hotkey.
 Works in any application on the GNOME desktop and runs only on this computer.
CONTROL

cat > "$PACKAGE/DEBIAN/postinst" <<'POSTINST'
#!/bin/sh
set -e
if [ "$1" = configure ] && [ -d /run/udev ]; then
    modprobe uinput || true
    udevadm control --reload || true
    udevadm trigger --subsystem-match=input --subsystem-match=misc --action=change || true
fi
POSTINST
chmod 755 "$PACKAGE/DEBIAN/postinst"

echo "==> Packing"
dpkg-deb --build --root-owner-group "$PACKAGE" "$OUTPUT"
echo "Done: $OUTPUT"
