#!/usr/bin/env bash
# Builds a self-contained Linux release: no .NET installation needed to play.
#   tools/package_linux.sh [output directory] [runtime id]
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
out="$(realpath -m "${1:-$root/artifacts}")"
rid="${2:-linux-x64}"
version="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["version"])' "$root/content/core/pack.json")"
name="SpaceProgram-$version-$rid"
stage="$out/$name"

rm -rf "$stage"
mkdir -p "$stage"
dotnet publish "$root/src/Game.Client/Game.Client.csproj" -c Release -r "$rid" --self-contained true \
  -p:DebugType=none -p:GenerateDocumentationFile=false -o "$stage/game" -v quiet --nologo -clp:ErrorsOnly

cat > "$stage/spaceprogram" <<'LAUNCH'
#!/usr/bin/env bash
exec "$(dirname "$(readlink -f "$0")")/game/SpaceProgram" "$@"
LAUNCH
chmod +x "$stage/spaceprogram"
cp "$root/packaging/linux/spaceprogram.svg" "$stage/"

cat > "$stage/install.sh" <<'INSTALL'
#!/usr/bin/env bash
# Installs for the current user only: no root, and `install.sh --remove` undoes it.
set -euo pipefail
here="$(dirname "$(readlink -f "$0")")"
data="${XDG_DATA_HOME:-$HOME/.local/share}"
app="$data/spaceprogram-app"; bin="$HOME/.local/bin/spaceprogram"
desktop="$data/applications/spaceprogram.desktop"; icon="$data/icons/hicolor/scalable/apps/spaceprogram.svg"
if [[ "${1:-}" == "--remove" ]]; then
  rm -rf "$app"; rm -f "$bin" "$desktop" "$icon"
  echo "Removed. Saves and mods are kept in $data/SpaceProgram."
  exit 0
fi
[[ "$here" == "$app" ]] && { echo "Already installed at $app."; exit 0; }
rm -rf "$app"
mkdir -p "$app" "$(dirname "$bin")" "$(dirname "$desktop")" "$(dirname "$icon")" "$data/SpaceProgram/mods"
cp -r "$here/." "$app/"
ln -sf "$app/spaceprogram" "$bin"
cp "$here/spaceprogram.svg" "$icon"
sed "s|^Exec=.*|Exec=$app/spaceprogram|" "$here/spaceprogram.desktop" > "$desktop"
echo "Installed. Run 'spaceprogram' or start Space Program from your menu."
echo "Mods go in $data/SpaceProgram/mods."
INSTALL
chmod +x "$stage/install.sh"
cp "$root/packaging/linux/spaceprogram.desktop" "$stage/"
[[ -d "$root/examples/mods" ]] && cp -r "$root/examples/mods" "$stage/example-mods"
[[ -f "$root/docs/MODDING.md" ]] && cp "$root/docs/MODDING.md" "$stage/"

tar -C "$out" -czf "$out/$name.tar.gz" "$name"
echo "$out/$name.tar.gz ($(du -h "$out/$name.tar.gz" | cut -f1))"
