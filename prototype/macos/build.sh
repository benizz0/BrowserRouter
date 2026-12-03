#!/usr/bin/env bash
# Prototype macOS (7a) : publie la sonde en Native AOT et assemble prototype/macos/out/BrowserRouterProbe.app,
# signé ad hoc (codesign -s -). À lancer sur un Mac (ou macos-latest) avec le SDK .NET 8 et les outils Xcode.
# Usage : build.sh [--html]   (--html : ajoute CFBundleDocumentTypes public.html à Info.plist)
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
out="$here/out"
html=0
while [ $# -gt 0 ]; do
  case "$1" in
    --html) html=1; shift ;;
    *) echo "option inconnue : $1" >&2; exit 2 ;;
  esac
done

[ "$(uname -s)" = Darwin ] || { echo "build.sh : macOS uniquement" >&2; exit 1; }
case "$(uname -m)" in
  arm64) rid=osx-arm64 ;;
  x86_64) rid=osx-x64 ;;
  *) echo "architecture non prise en charge : $(uname -m)" >&2; exit 1 ;;
esac

app="$out/BrowserRouterProbe.app"
rm -rf "$out/publish" "$app"
mkdir -p "$out"

dotnet publish "$here/MacProbe/MacProbe.csproj" -c Release -r "$rid" -warnaserror -o "$out/publish"

mkdir -p "$app/Contents/MacOS"
cp "$here/Info.plist" "$app/Contents/Info.plist"
cp "$out/publish/BrowserRouterProbe" "$app/Contents/MacOS/BrowserRouterProbe"
if [ "$html" = 1 ]; then
  pb=/usr/libexec/PlistBuddy
  "$pb" -c "Add :CFBundleDocumentTypes array" \
        -c "Add :CFBundleDocumentTypes:0 dict" \
        -c "Add :CFBundleDocumentTypes:0:CFBundleTypeName string HTML document" \
        -c "Add :CFBundleDocumentTypes:0:CFBundleTypeRole string Viewer" \
        -c "Add :CFBundleDocumentTypes:0:LSHandlerRank string Alternate" \
        -c "Add :CFBundleDocumentTypes:0:LSItemContentTypes array" \
        -c "Add :CFBundleDocumentTypes:0:LSItemContentTypes:0 string public.html" \
        "$app/Contents/Info.plist"
fi
plutil -lint "$app/Contents/Info.plist"

# Le binaire arm64 est déjà signé ad hoc par l'éditeur de liens ; la signature du bundle scelle Info.plist.
codesign --force --sign - "$app"
codesign --verify --strict --verbose=2 "$app"

size=$(stat -f %z "$app/Contents/MacOS/BrowserRouterProbe")
echo "Bundle : $app ($rid, exécutable $((size / 1024)) Kio)"
