#!/usr/bin/env bash
# Builds a self-contained Linux release: no .NET installation needed to play.
#   tools/package_linux.sh [output directory] [runtime id]
# Beside the archive it writes the SHA-256 of it; `sha256sum -c` checks one against the other.
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
out="$(realpath -m "${1:-$root/artifacts}")"
rid="${2:-linux-x64}"
version="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["version"])' "$root/content/core/pack.json")"
name="SpaceProgram-$version-$rid"
stage="$out/$name"
appid="io.github.noahfreelove.SpaceProgram"

rm -rf "$stage"
mkdir -p "$stage"
# Line numbers for crash reports, without the folder this was built in.
# Compiled ahead of time together with the runtime, or the first staging of a session stops the picture to compile 200 methods.
dotnet publish "$root/src/Game.Client/Game.Client.csproj" -c Release -r "$rid" --self-contained true \
  -p:PublishReadyToRun=true -p:PublishReadyToRunComposite=true -p:DebugType=embedded "-p:PathMap=$root=/" -p:GenerateDocumentationFile=false -o "$stage/game" -v quiet --nologo -clp:ErrorsOnly

cat > "$stage/spaceprogram" <<'LAUNCH'
#!/usr/bin/env bash
exec "$(dirname "$(readlink -f "$0")")/game/SpaceProgram" "$@"
LAUNCH
chmod +x "$stage/spaceprogram"
cp "$root/packaging/linux/spaceprogram.svg" "$stage/"
sed -e "s/@VERSION@/$version/" -e "s/@DATE@/$(git -C "$root" log -1 --format=%cs)/" "$root/packaging/linux/$appid.metainfo.xml" > "$stage/$appid.metainfo.xml"

# Everything that was made by somebody else, with its licence. The runtime's own come from the package it was published from.
mkdir -p "$stage/licenses"
cp "$root"/packaging/licenses/* "$stage/licenses/"
cp "$root/content/core/assets/fonts/OFL.txt" "$stage/licenses/Inter.txt"
cp "$root/LICENSE" "$stage/licenses/SpaceProgram.txt"
runtime="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["runtimeOptions"]["includedFrameworks"][0]["version"])' "$stage/game/SpaceProgram.runtimeconfig.json")"
pack="$(dotnet nuget locals global-packages -l | sed 's/^global-packages: //')/microsoft.netcore.app.runtime.$rid/$runtime"
cp "$pack/LICENSE.TXT" "$stage/licenses/dotnet.txt"
cp "$pack/THIRD-PARTY-NOTICES.TXT" "$stage/licenses/dotnet-third-party.txt"

cat > "$stage/install.sh" <<'INSTALL'
#!/usr/bin/env bash
# Installs for the current user only: no root, and `install.sh --remove` undoes it.
set -euo pipefail
here="$(dirname "$(readlink -f "$0")")"
data="${XDG_DATA_HOME:-$HOME/.local/share}"
app="$data/spaceprogram-app"; bin="$HOME/.local/bin/spaceprogram"
desktop="$data/applications/spaceprogram.desktop"; icon="$data/icons/hicolor/scalable/apps/spaceprogram.svg"
about="io.github.noahfreelove.SpaceProgram.metainfo.xml"; metainfo="$data/metainfo/$about"
if [[ "${1:-}" == "--remove" ]]; then
  rm -rf "$app"; rm -f "$bin" "$desktop" "$icon" "$metainfo"
  echo "Removed. Saves and mods are kept in $data/SpaceProgram."
  exit 0
fi
[[ "$here" == "$app" ]] && { echo "Already installed at $app."; exit 0; }
rm -rf "$app"
mkdir -p "$app" "$(dirname "$bin")" "$(dirname "$desktop")" "$(dirname "$icon")" "$(dirname "$metainfo")" "$data/SpaceProgram/mods"
cp -r "$here/." "$app/"
ln -sf "$app/spaceprogram" "$bin"
cp "$here/spaceprogram.svg" "$icon"
cp "$here/$about" "$metainfo"
# Quoted the way desktop entries want it, whatever the home folder is called.
command="$(printf '%s' "$app/spaceprogram" | sed -e 's/[\\"`$]/\\\\&/g' -e 's/%/%%/g')"
while IFS= read -r line; do
  [[ "$line" == Exec=* ]] && line="Exec=\"$command\""
  printf '%s\n' "$line"
done < "$here/spaceprogram.desktop" > "$desktop"
echo "Installed. Run 'spaceprogram' or start Space Program from your menu."
echo "Mods go in $data/SpaceProgram/mods."
INSTALL
chmod +x "$stage/install.sh"
cp "$root/packaging/linux/spaceprogram.desktop" "$stage/"
[[ -d "$root/examples/mods" ]] && cp -r "$root/examples/mods" "$stage/example-mods"
[[ -f "$root/docs/MODDING.md" ]] && cp "$root/docs/MODDING.md" "$stage/"

tar -C "$out" --sort=name --owner=0 --group=0 --numeric-owner -czf "$out/$name.tar.gz" "$name"
echo "$out/$name.tar.gz ($(du -h "$out/$name.tar.gz" | cut -f1))"
# To be published beside the download, so that whoever fetched it can tell that it is the one that was made here.
(cd "$out" && sha256sum "$name.tar.gz" > "$name.tar.gz.sha256")
echo "SHA-256 $(cut -d' ' -f1 "$out/$name.tar.gz.sha256"), also in $out/$name.tar.gz.sha256"
