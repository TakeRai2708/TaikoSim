#!/usr/bin/env bash
# 本体をコンパイルして、画面・音のいらないテストを全部流す（Linux 用。NuGet につながらなくてもよい）
#   使い方：bash tools/run-checks.sh      説明は tools/CHECKS.md
#   リポジトリは変えない（テストは一時フォルダのコピーで流す）
set -uo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
work="$(mktemp -d)"
server=""
cleanup() { [ -n "$server" ] && { pkill -P "$server"; kill "$server"; } 2>/dev/null; rm -rf "$work"; }
trap cleanup EXIT

# Mac：データの場所が 書類/TakeTaiko なので、そのまま流すと本物の設定・記録を触る。書類の場所を一時フォルダに変える
if [ "$(uname)" = Darwin ]; then
  mkdir -p "$work/home/Documents"
  export CFFIXED_USER_HOME="$work/home"
fi
# Mac には timeout が無い
command -v timeout >/dev/null || timeout() { perl -e 'alarm shift; exec @ARGV' "$@"; }

echo "== 本体のコンパイル"
bash "$root/tools/build-check/setup.sh" >/dev/null || exit 1
if ! dotnet build "$root/tools/build-check/Check.csproj" >"$work/build.log" 2>&1; then
  grep ' error ' "$work/build.log" | sort -u
  echo "コンパイル：不合格"; exit 1
fi
echo "コンパイル：合格（EOS の部分は含まない）"

mkdir "$work/src"
cp -r "$root/TakeTaikoSimulator" "$work/src/"
rsync -a --exclude bin --exclude obj --exclude .deps --exclude .obj "$root/tools" "$work/src/" 2>/dev/null || cp -r "$root/tools" "$work/src/"
cd "$work/src/tools"

# Windows 用にビルドした dll を使うテストは、build-check の dll を使うように、コピーだけ書きかえる
for p in fast-check record-check display-index-check chara-check; do
  python3 - "$p"/*.csproj <<'PY'
import re, sys
path = sys.argv[1]
s = open(path, encoding='utf-8-sig').read()
s = re.sub(r'\s*<Reference Include="Raylib-cs"[^>]*>.*?</Reference>', '', s, flags=re.S)
s = s.replace('../../TaikoSim/bin/Release/net10.0-windows/TakeTaiko.dll', '../build-check/.bin/net10.0/TakeTaikoSimulator.dll')
s = s.replace('Include="TakeTaiko"', 'Include="TakeTaikoSimulator"').replace('net10.0-windows', 'net10.0')
s = re.sub(r'\s*<EnableWindowsTargeting>.*?</EnableWindowsTargeting>', '', s)
open(path, 'w', encoding='utf-8').write(s)
PY
done

# room-check・duel-check は中継サーバーが要る
dotnet run --project duel-server --urls http://127.0.0.1:5189 >"$work/server.log" 2>&1 &
server=$!
for _ in $(seq 60); do grep -q "Now listening" "$work/server.log" && break; sleep 1; done

ok=0; bad=0
run() {
  local name="$1"; shift
  if timeout 240 dotnet run --project "$name" "$@" >"$work/out.log" 2>&1; then
    ok=$((ok + 1)); echo "合格    $name"
  else
    bad=$((bad + 1)); echo "不合格  $name"; grep -v warning "$work/out.log" | tail -8
  fi
}
echo "== テスト"
for t in fast-check record-check nameplate-check training-check search-check search-input-check \
         selection-skip-check display-index-check chara-check bot-check manage-check room-check duel-check; do run "$t"; done
run dan-check -- --requirements-test
# Android の音の出口（偽の AAudio を gcc で作る。Linux だけ）
[ "$(uname)" = Linux ] && command -v gcc >/dev/null && run aaudio-check
echo "== 合格 $ok / 不合格 $bad"
[ "$bad" -eq 0 ]
