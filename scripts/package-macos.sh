#!/bin/sh
# Packs a published macOS build into MatBiz.app, a zip (for the update of installed versions) and a disk image
# (for the first installation: drag MatBiz into "Programme").
#
#   scripts/package-macos.sh <publish folder> <rid: osx-arm64|osx-x64> <version> <build number> <output folder>
#
# Out: MatBiz-macOS-<arch>.zip and MatBiz-macOS-<arch>.dmg.
#
# Runs on macOS (iconutil, codesign, ditto, hdiutil). The app has a window (and with "Anwendung ins Tray minimieren" a menu bar icon); whether
# it shows in the Dock is not in Info.plist: that option decides at run time (TrayBehavior – on: in the Dock only while the window is open, off – the
# default –: an ordinary app in the Dock).
# Without an Apple Developer ID the app is signed ad hoc (needed on Apple Silicon); Gatekeeper then asks once
# (System Settings > Privacy & Security > Open Anyway).
set -eu

publish="$1"
rid="$2"
version="$3"
build="$4"
out="$5"

root="$(cd "$(dirname "$0")/.." && pwd)"
arch="${rid#osx-}"
major=$(sed -n 's:.*<MatBizMajor>\(.*\)</MatBizMajor>.*:\1:p' "$root/Directory.Build.props")
minor=$(sed -n 's:.*<MatBizMinor>\(.*\)</MatBizMinor>.*:\1:p' "$root/Directory.Build.props")
work="$(mktemp -d)"
app="$work/MatBiz.app"

mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources" "$out"
cp -R "$publish/." "$app/Contents/MacOS/"
chmod +x "$app/Contents/MacOS/MatBiz"

# App icon from the rendered branding (tools/render-icons.js): the macOS variant keeps Apple's margin around the tile.
iconset="$work/MatBiz.iconset"
mkdir -p "$iconset"
for size in 16 32 128 256 512; do
  cp "$root/branding/png/matbiz-mac-${size}.png" "$iconset/icon_${size}x${size}.png"
  double=$((size * 2))
  cp "$root/branding/png/matbiz-mac-${double}.png" "$iconset/icon_${size}x${size}@2x.png"
done
iconutil -c icns "$iconset" -o "$app/Contents/Resources/MatBiz.icns"

cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleIdentifier</key>
  <string>info.schmoldt.matbiz.desktop</string>
  <key>CFBundleName</key>
  <string>MatBiz</string>
  <key>CFBundleDisplayName</key>
  <string>MatBiz</string>
  <key>LSHasLocalizedDisplayName</key>
  <true/>
  <key>CFBundleExecutable</key>
  <string>MatBiz</string>
  <key>CFBundleIconFile</key>
  <string>MatBiz</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleShortVersionString</key>
  <string>${major}.${minor}.${build}</string>
  <key>CFBundleVersion</key>
  <string>${build}</string>
  <key>CFBundleGetInfoString</key>
  <string>MatBiz Desktop ${version}</string>
  <key>NSHumanReadableCopyright</key>
  <string>© Matthias Schmoldt</string>
  <key>LSMinimumSystemVersion</key>
  <string>13.0</string>
  <key>LSApplicationCategoryType</key>
  <string>public.app-category.business</string>
  <key>NSHighResolutionCapable</key>
  <true/>
  <key>CFBundleDevelopmentRegion</key>
  <string>de</string>
</dict>
</plist>
PLIST

# The bundle stays MatBiz.app (updates and the launcher find it there, Matthix.Apps docs/NAMING.md §5); Finder, Dock and Launchpad show
# the name of the product through the localized display name.
for lang in de en Base; do
  mkdir -p "$app/Contents/Resources/$lang.lproj"
  printf '"CFBundleDisplayName" = "MatBiz";\n"CFBundleName" = "MatBiz";\n' > "$app/Contents/Resources/$lang.lproj/InfoPlist.strings"
done

# A UUID of its own, before signing: with the one of every .NET program macOS takes the app for another one and never asks for "Lokales Netzwerk" (Apple TN3179).
perl "$root/scripts/macho-uuid.pl" "$app/Contents/MacOS/MatBiz" "info.schmoldt.matbiz.desktop/$rid"

# Ad-hoc signature: Apple Silicon runs only signed code. A Developer ID signature + notarization can replace it later.
codesign --force --deep --sign - "$app"
codesign --verify --deep --strict "$app"

# Update package (MacAppBundle unpacks it with ditto) and disk image for the first installation.
ditto -c -k --keepParent "$app" "$out/MatBiz-macOS-${arch}.zip"

dmg_root="$work/dmg"
mkdir -p "$dmg_root"
cp -R "$app" "$dmg_root/"
ln -s /Applications "$dmg_root/Programme"
# hdiutil fails now and then with "Resource busy" on the CI runners (Spotlight, a disk image of the run before): try again a few times
for attempt in 1 2 3 4 5; do
  if hdiutil create -volname "MatBiz" -srcfolder "$dmg_root" -ov -format UDZO "$out/MatBiz-macOS-${arch}.dmg" >/dev/null; then
    break
  fi
  if [ "$attempt" = 5 ]; then
    echo "hdiutil create failed five times" >&2
    exit 1
  fi
  echo "hdiutil create failed (attempt $attempt), trying again" >&2
  sleep $((attempt * 5))
done

rm -rf "$work"
ls -l "$out"
