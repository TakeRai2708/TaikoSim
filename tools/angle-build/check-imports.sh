#!/usr/bin/env bash
# GNU objdump で Windows x64 版の静的な関数名を照合する。実機での起動確認は別途必要。
set -euo pipefail
export LC_ALL=C
root="$(cd "$(dirname "$0")/../../TakeTaikoSimulator" && pwd)"
gles="${1:-$root/libGLESv2.dll}"
dump="${OBJDUMP:-objdump}"
work="$(mktemp -d)"
trap 'rm -f "$work/imports" "$work/exports" "$work/missing"; rmdir "$work"' EXIT
for dll in "$root/raylib_angle.dll" "$gles"; do
    "$dump" -f "$dll" | grep 'file format pei-x86-64' >/dev/null
done
"$dump" -p "$root/raylib_angle.dll" | awk '
    /DLL Name:/ { gles = tolower($NF) == "libglesv2.dll"; next }
    gles && !NF { gles = 0 }
    gles && $1 ~ /^[0-9a-fA-F]+$/ {
        if ($NF !~ /^gl[A-Za-z0-9_]+$/) exit 1
        print $NF
    }' | sort -u > "$work/imports"
"$dump" -p "$gles" | awk '
    /Ordinal\/Name Pointer/ { names = 1; next }
    names && /^[[:space:]]*\[ *[0-9]+\]/ { print $NF }
' | sort -u > "$work/exports"
grep -Fx glGetString "$work/imports" >/dev/null
test -s "$work/exports"
comm -23 "$work/imports" "$work/exports" > "$work/missing"
echo "raylib_angle.dll → $gles: imports=$(wc -l < "$work/imports") missing=$(wc -l < "$work/missing")"
cat "$work/missing"
test ! -s "$work/missing"
