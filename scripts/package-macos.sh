#!/usr/bin/env bash
set -euo pipefail

# Upload everything under build/macos/Releases/ to a GitHub Release with matching tag "v<version>" — that
# release IS the update feed, there is nothing else to host.

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
APP_NAME="Lapsus"
BUNDLE_ID="com.lapsus.app"

RID="${1:-osx-arm64}"
VERSION="${2:-$(cat "$ROOT/VERSION")}"

# Finder finds the disk image by its volume name, so with another one mounted it would style that one
# and leave the new image bare.
if [ -e "/Volumes/$APP_NAME" ]; then
  echo "Eject /Volumes/$APP_NAME first: the new disk image needs that name." >&2
  exit 1
fi

# vpk comes from dotnet-tools.json at the repository root, pinned to the Velopack version Lapsus.csproj
# references: a vpk of another version packs an update feed that version of the app may not read.
cd "$ROOT"
dotnet tool restore >/dev/null

BUILD_DIR="$ROOT/build/macos"
PUBLISH_DIR="$BUILD_DIR/publish-$RID"
OUTPUT_DIR="$BUILD_DIR/Releases"
ICNS="$BUILD_DIR/AppIcon.icns"

rm -rf "$PUBLISH_DIR"

echo "==> Publishing ($RID, v$VERSION)"
dotnet publish "$ROOT/Lapsus/Lapsus.csproj" -c Release -r "$RID" --self-contained \
  -p:PublishSingleFile=false -o "$PUBLISH_DIR"

echo "==> Generating icon from Assets/icon-light.svg"
"$ROOT/scripts/make-macos-icon.sh" "$BUILD_DIR" "$ICNS"

echo "==> Writing Info.plist"
# vpk's own Info.plist carries no usage descriptions, and macOS ends an app that opens the microphone
# without NSMicrophoneUsageDescription. So the plist is written here: the keys vpk writes (same values,
# from OsxBundleCommandRunner) plus the descriptions of what Lapsus asks for.
PLIST="$BUILD_DIR/Info.plist"
cat > "$PLIST" <<PLIST_END
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleName</key>
    <string>$APP_NAME</string>
    <key>CFBundleExecutable</key>
    <string>$APP_NAME</string>
    <key>CFBundleIdentifier</key>
    <string>$BUNDLE_ID</string>
    <key>CFBundlePackageType</key>
    <string>APPL</string>
    <key>CFBundleShortVersionString</key>
    <string>${VERSION%%-*}</string>
    <key>CFBundleVersion</key>
    <string>$VERSION</string>
    <key>CFBundleSignature</key>
    <string>????</string>
    <key>CFBundleIconFile</key>
    <string>$(basename "$ICNS")</string>
    <key>NSHighResolutionCapable</key>
    <true/>
    <key>NSAccessibilityUsageDescription</key>
    <string>Lapsus needs Accessibility access to capture keystrokes, find the text cursor, and type corrected text in other apps.</string>
    <key>NSInputMonitoringUsageDescription</key>
    <string>Lapsus needs Input Monitoring to receive keystrokes system-wide.</string>
    <key>NSMicrophoneUsageDescription</key>
    <string>Lapsus listens only while voice typing is on and you have pressed its hotkey, and turns your speech into text on this Mac.</string>
    <key>NSLocalNetworkUsageDescription</key>
    <string>Lapsus connects to a server on your local network only if you set one up for voice typing or AI correction.</string>
</dict>
</plist>
PLIST_END

echo "==> vpk pack"
# "-" binds the signature to $BUNDLE_ID (taken from the Info.plist above: vpk refuses --bundleId
# together with --plist); otherwise macOS sees "apphost" and an Accessibility grant never reaches
# CGEventPost. A Developer ID (LAPSUS_MAC_APP_IDENTITY) keeps that grant stable across builds.
#
# The entitlements are vpk's own .NET defaults plus the microphone (voice typing); see the file.
ENTITLEMENTS="$ROOT/Lapsus/Packaging/Mac/Lapsus.entitlements"
SIGN_ARGS=(--signAppIdentity "-" --signEntitlements "$ENTITLEMENTS")
if [ -n "${LAPSUS_MAC_APP_IDENTITY:-}" ]; then
  SIGN_ARGS=(--signAppIdentity "$LAPSUS_MAC_APP_IDENTITY" --signEntitlements "$ENTITLEMENTS")
  [ -n "${LAPSUS_MAC_INSTALL_IDENTITY:-}" ] && SIGN_ARGS+=(--signInstallIdentity "$LAPSUS_MAC_INSTALL_IDENTITY")
  [ -n "${LAPSUS_NOTARY_PROFILE:-}" ] && SIGN_ARGS+=(--notaryProfile "$LAPSUS_NOTARY_PROFILE")
  [ -n "${LAPSUS_KEYCHAIN:-}" ] && SIGN_ARGS+=(--keychain "$LAPSUS_KEYCHAIN")
else
  echo "    (no LAPSUS_MAC_APP_IDENTITY: ad-hoc signature, not notarized)"
fi

# --yes: re-running the same version locally while testing is the common case, and this only
# overwrites local build output (build/ is gitignored) — never anything already uploaded to GitHub.
dotnet vpk pack \
  --packId "$APP_NAME" \
  --packVersion "$VERSION" \
  --packDir "$PUBLISH_DIR" \
  --mainExe "$APP_NAME" \
  --packTitle "$APP_NAME" \
  --icon "$ICNS" \
  --plist "$PLIST" \
  --outputDir "$OUTPUT_DIR" \
  --runtime "$RID" \
  "${SIGN_ARGS[@]}" \
  --yes

echo "==> Building disk image"
# The drag-to-Applications .dmg most Mac users expect, beside vpk's .pkg. The .app comes out of the
# portable zip rather than $PUBLISH_DIR: that bundle is the one vpk signed and gave its update
# metadata, so a copy installed from the image updates itself like one installed from the .pkg.
# ditto, not unzip: it keeps the bundle's extended attributes and signature intact.
DMG_STAGE="$BUILD_DIR/dmg"
DMG_RW="$BUILD_DIR/$APP_NAME-rw.dmg"
DMG="$OUTPUT_DIR/$APP_NAME-osx.dmg"
DMG_BG_SVG="$ROOT/Lapsus/Packaging/Mac/dmg-background.svg"
rm -rf "$DMG_STAGE" "$DMG_RW" "$DMG"
mkdir -p "$DMG_STAGE/.background"
ditto -x -k "$OUTPUT_DIR/$APP_NAME-osx-Portable.zip" "$DMG_STAGE"
APP_BUNDLE="$(find "$DMG_STAGE" -maxdepth 2 -name '*.app' -type d | head -n 1)"
if [ -z "$APP_BUNDLE" ]; then
  echo "No .app bundle inside $APP_NAME-osx-Portable.zip" >&2
  exit 1
fi
if [ "$(dirname "$APP_BUNDLE")" != "$DMG_STAGE" ]; then
  mv "$APP_BUNDLE" "$DMG_STAGE/"
fi
APP_BUNDLE_NAME="$(basename "$APP_BUNDLE")"
ln -s /Applications "$DMG_STAGE/Applications"

# Render the Finder background at 1x and 2x and pack both into a single multi-resolution TIFF so
# Retina Macs get a crisp image while standard displays still match the 660x400 window bounds.
sips -s format png "$DMG_BG_SVG" --out "$BUILD_DIR/dmg-bg.png" --resampleHeightWidth 400 660 >/dev/null
sips -s format png "$DMG_BG_SVG" --out "$BUILD_DIR/dmg-bg@2x.png" --resampleHeightWidth 800 1320 >/dev/null
tiffutil -cathidpicheck "$BUILD_DIR/dmg-bg.png" "$BUILD_DIR/dmg-bg@2x.png" \
  -out "$DMG_STAGE/.background/background.tiff" >/dev/null
rm -f "$BUILD_DIR/dmg-bg.png" "$BUILD_DIR/dmg-bg@2x.png"

# Give the mounted volume the app's own icon instead of the generic white disk icon.
cp "$ICNS" "$DMG_STAGE/.VolumeIcon.icns"

# Create a read-write image first so Finder can write .DS_Store with window geometry, icon positions,
# and the background picture; then convert it to a compressed read-only UDZO image.
# hdiutil now and then fails with "Resource busy" on CI runners; a retry is the usual cure.
for attempt in 1 2 3; do
  if hdiutil create -volname "$APP_NAME" -srcfolder "$DMG_STAGE" -ov -format UDRW "$DMG_RW" >/dev/null; then
    break
  fi
  [ "$attempt" = 3 ] && { echo "hdiutil create (UDRW) failed" >&2; exit 1; }
  sleep 5
done

ATTACH_OUT="$(hdiutil attach -readwrite -noverify -noautoopen "$DMG_RW")"
DEVICE="$(echo "$ATTACH_OUT" | awk 'NR==1{print $1}')"
MOUNT_DIR="$(echo "$ATTACH_OUT" | sed -n 's/^.*\(\/Volumes\/.*\)$/\1/p' | head -n 1)"
if [ -z "$DEVICE" ] || [ -z "$MOUNT_DIR" ]; then
  echo "Failed to mount $DMG_RW" >&2
  exit 1
fi

# Again, as one may have been opened during the build.
if [ "$MOUNT_DIR" != "/Volumes/$APP_NAME" ]; then
  hdiutil detach "$DEVICE" >/dev/null 2>&1 || true
  echo "The new disk image mounted as $MOUNT_DIR: eject /Volumes/$APP_NAME and run again." >&2
  exit 1
fi

# Mark the volume as having a custom icon if SetFile (Xcode CLT) is present.
if command -v SetFile >/dev/null 2>&1; then
  SetFile -a C "$MOUNT_DIR" || true
fi

# Style the Finder window: hide chrome, set exact bounds (660x400 content + 28px titlebar),
# place Lapsus.app on the left card and Applications on the right card.
osascript <<APPLESCRIPT
tell application "Finder"
  tell disk "$APP_NAME"
    open
    set current view of container window to icon view
    set toolbar visible of container window to false
    set statusbar visible of container window to false
    set the bounds of container window to {100, 100, 760, 528}
    set viewOptions to the icon view options of container window
    set arrangement of viewOptions to not arranged
    set icon size of viewOptions to 128
    set background picture of viewOptions to file ".background:background.tiff"
    set position of item "$APP_BUNDLE_NAME" of container window to {180, 190}
    set position of item "Applications" of container window to {480, 190}
    close
    open
    update without registering applications
    delay 2
    close
  end tell
end tell
APPLESCRIPT

# Finder saves the layout a moment later, and slower on CI runners.
for _ in $(seq 15); do
  grep -qa backgroundImageAlias "$MOUNT_DIR/.DS_Store" 2>/dev/null && break
  sleep 1
done
if ! grep -qa backgroundImageAlias "$MOUNT_DIR/.DS_Store" 2>/dev/null; then
  hdiutil detach "$DEVICE" >/dev/null 2>&1 || true
  echo "Finder did not save the window layout, so the disk image would open bare." >&2
  exit 1
fi

# Ask macOS to auto-open the Finder window when the user double-clicks the .dmg.
bless --folder "$MOUNT_DIR" --openfolder "$MOUNT_DIR" >/dev/null 2>&1 || true
sync

for attempt in 1 2 3; do
  if hdiutil detach "$DEVICE" >/dev/null 2>&1; then
    break
  fi
  [ "$attempt" = 3 ] && hdiutil detach -force "$DEVICE" >/dev/null 2>&1 || true
  sleep 3
done

for attempt in 1 2 3; do
  if hdiutil convert "$DMG_RW" -format UDZO -imagekey zlib-level=9 -ov -o "$DMG" >/dev/null; then
    break
  fi
  [ "$attempt" = 3 ] && { echo "hdiutil convert failed" >&2; exit 1; }
  sleep 5
done

rm -rf "$DMG_STAGE" "$DMG_RW"

echo "==> Done: $OUTPUT_DIR"
echo "    Upload every file in that folder to a GitHub Release tagged v$VERSION."
