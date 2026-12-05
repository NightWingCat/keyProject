#!/bin/bash
# Makes the GitHub Release files for the version in ./VERSION:
#   build/release/DinoPet-mac.zip, DinoPet-win-x64.exe, SHA256SUMS
# Nothing is uploaded unless you pass --publish (needs the GitHub CLI `gh`, logged in).
set -euo pipefail
cd "$(dirname "$0")"
V="$(tr -d '[:space:]' < VERSION)"
OUT=build/release
rm -rf "$OUT"; mkdir -p "$OUT"

./build.sh
ditto -c -k --keepParent build/DinoPet.app "$OUT/DinoPet-mac.zip"

# Windows: one exe with the .NET runtime inside (runs on PCs without .NET; ~70 MB).
# (windows/dist/DinoPet.exe in git stays the small framework-dependent build for testing.)
(cd windows && dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true \
   -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o ../build/obj/win-full >/dev/null)
cp build/obj/win-full/DinoPet.exe "$OUT/DinoPet-win-x64.exe"

(cd "$OUT" && shasum -a 256 DinoPet-mac.zip DinoPet-win-x64.exe > SHA256SUMS)
echo "✅ v$V 릴리스 파일:"; ls -l "$OUT"; cat "$OUT/SHA256SUMS"

if [ "${1:-}" = "--publish" ]; then
  command -v gh >/dev/null || { echo "gh(GitHub CLI)가 필요해요: brew install gh && gh auth login"; exit 1; }
  NOTES="${2:-DinoPet v$V}"
  NOTEARG=(--notes "$NOTES"); [ -f "$NOTES" ] && NOTEARG=(--notes-file "$NOTES")   # a file path works too
  # the tag goes on the exact commit these files were built from (pushed first)
  git fetch -q origin && git merge-base --is-ancestor HEAD "origin/$(git branch --show-current)" || { echo "먼저 커밋을 push 하세요"; exit 1; }
  gh release create "v$V" "$OUT/DinoPet-mac.zip" "$OUT/DinoPet-win-x64.exe" "$OUT/SHA256SUMS" \
     -R NightWingCat/keyProject --target "$(git rev-parse HEAD)" --title "DinoPet v$V" "${NOTEARG[@]}"
else
  echo "올리려면: ./release.sh --publish \"바뀐 점 한두 줄\"   (먼저 VERSION을 올리고 커밋·push 하세요)"
fi
