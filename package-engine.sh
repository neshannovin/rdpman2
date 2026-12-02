#!/usr/bin/env bash
# Run inside an MSYS2 UCRT64 shell, from the repository root.
set -euo pipefail
export LC_ALL=C
stage=$(mktemp -d); trap 'rm -rf "$stage"' EXIT
out="$PWD/app/engine.zip"
files=(/ucrt64/bin/sdl-freerdp.exe)
declare -A packages
for ((i=0;i<${#files[@]};i++)); do
  f=${files[i]}; base=${f##*/}; [[ ! -f "$stage/$base" ]] || continue
  cp "$f" "$stage/$base"
  pkg=$(pacman -Qqo "$f"); packages[$pkg]=1
  # Only collect redistributable MSYS2 imports; Windows supplies system DLLs.
  deps=$(/ucrt64/bin/objdump -p "$f" | awk '/DLL Name:/{gsub(/\r/,"",$3); print $3}')
  while IFS= read -r dep; do
    [[ -n "$dep" && -f "/ucrt64/bin/$dep" && ! -f "$stage/$dep" ]] || continue
    files+=("/ucrt64/bin/$dep")
  done <<< "$deps"
done
for pkg in "${!packages[@]}"; do
  pacman -Q "$pkg" >> "$stage/packages.txt"
  while read -r path; do
    [[ "$path" == /ucrt64/share/licenses/* && -f "$path" ]] || continue
    mkdir -p "$stage/licenses/$pkg/$(dirname "${path#/ucrt64/share/licenses/}")"
    cp "$path" "$stage/licenses/$pkg/${path#/ucrt64/share/licenses/}"
  done < <(pacman -Qlq "$pkg")
done
rm -f "$out"; (cd "$stage" && zip -qr "$out" .)
