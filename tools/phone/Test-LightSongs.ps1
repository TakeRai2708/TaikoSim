# 「曲を軽くする」を、作った音で確かめる（Test-PhoneZip.ps1 から動く。PC の本物の曲は触らない。ffmpeg がいる）
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$ffmpeg = (Get-Command ffmpeg -CommandType Application | Select-Object -First 1).Source
$base = Join-Path ([Environment]::GetFolderPath('UserProfile')) "lightsongs-$(Get-Random)"
$songs = Join-Path $base 'Songs'; $genre = Join-Path $songs '01 J-Pop'; $out = Join-Path $base 'Out'
$names = '重い %d ～Koi～ [新]', "重い 2's", '軽い', 'こわれた', 'つなげた'
foreach ($n in $names) { [void][IO.Directory]::CreateDirectory((Join-Path $genre $n)); [IO.File]::WriteAllText((Join-Path $genre "$n/a.tja"), "TITLE:$n`nWAVE:a.ogg") }
function Song([string]$n) { Join-Path $genre "$n/a.ogg" }
function Sound([string]$to, [string]$make, [int]$q, [double]$sec) {
    & $ffmpeg -nostdin -v error -y -f lavfi -i $make -t $sec -ac 2 -c:a libvorbis -q:a $q (Join-Path $base 'made.ogg'); if ($LASTEXITCODE -ne 0) { throw 'ためしの音を作れない' }
    Move-Item -LiteralPath (Join-Path $base 'made.ogg') -Destination $to -Force
}
Sound (Song $names[0]) 'anoisesrc=r=44100:a=0.5' 9 12.345
Sound (Song $names[1]) 'anoisesrc=r=48000:a=0.5:seed=5' 8 8.1
Sound (Song $names[2]) 'sine=440:r=44100' 0 6
[IO.File]::WriteAllText((Song $names[3]), 'ogg ではない')
$one = [IO.File]::ReadAllBytes((Song $names[0])); [IO.File]::WriteAllBytes((Song $names[4]), [byte[]]($one + $one))   # 2つの音をつなげた ogg は、長さがちがって読める → 元のまま入るはず
foreach ($n in $names) { [IO.File]::SetLastWriteTimeUtc((Song $n), [DateTime]::new(2026, 1, 2, 3, 4, 6, [DateTimeKind]::Utc)) }
function Hash([string]$path) { (Get-FileHash -LiteralPath $path).Hash }
$before = @($names | ForEach-Object { Hash (Song $_) })
. (Join-Path $PSScriptRoot 'Light-Songs.ps1')

function Make([string]$quality) {
    & (Join-Path $PSScriptRoot 'Make-PhoneZip.ps1') -Songs $songs -Skins (Join-Path $base 'no') -Out $out -Pick 'all' -Quality $quality -Ffmpeg $ffmpeg 6>&1 | Tee-Object -Variable said | Out-Host
    $script:said = "$said"
    if (Test-Path -LiteralPath (Join-Path $out '作業中')) { throw '作業中のフォルダが残っている' }
    $x = Join-Path $base 'x'; if (Test-Path -LiteralPath $x) { Remove-Item -LiteralPath $x -Recurse -Force }
    [IO.Compression.ZipFile]::ExtractToDirectory((Join-Path $out 'Songs/01 J-Pop.zip'), $x)
    $i = 0
    foreach ($n in $names) {
        $got = Join-Path $x "01 J-Pop/$n/a.ogg"; $same = (Hash $got) -eq $before[$i]
        if (-not (Test-Path -LiteralPath (Join-Path $x "01 J-Pop/$n/a.tja"))) { throw "譜面が無い：$n" }
        if ((Hash (Song $n)) -ne $before[$i]) { throw "PC の元の曲が変わった：$n" }
        if ($i -lt 2 -and $quality -ne 'same') {
            $a = Get-OggInfo (Song $n); $b = Get-OggInfo $got
            Write-Host ("$n：{0:N0} → {1:N0} kbps、長さ {2} → {3}" -f $a.Kbps, $b.Kbps, $a.Samples, $b.Samples)
            if ($same -or $b.Kbps -gt $a.Kbps * 0.9 -or $a.Samples -ne $b.Samples -or $a.Rate -ne $b.Rate) { throw "軽くなっていないか、長さがちがう：$n" }
        }
        elseif (-not $same) { throw "そのまま入るはずの曲が変わった：$n" }
        $i++
    }
}
$note = Join-Path $out 'Songs/01 J-Pop.light.txt'
Make 'normal'; if ($said -notmatch '軽くした 2 曲（うち前に作った分 0 曲）' -or $said -notmatch '元の音のまま入れる 1 曲') { throw '1回目の数がちがう' }
Make 'normal'; if ($said -notmatch '軽くした 2 曲（うち前に作った分 2 曲）') { throw '2回目に作り直している' }
Make 'light'; if ($said -notmatch '軽くした 2 曲（うち前に作った分 0 曲）') { throw '音質を変えたのに前のを使った' }
if (-not (Test-Path -LiteralPath $note)) { throw '控えが無い' }
Make 'same'; if (Test-Path -LiteralPath $note) { throw '元のままに戻したのに、軽くした控えが残っている' }
# 聴き比べ
$env:TAKE_NO_SHOW = '1'
$item = [pscustomobject]@{ Files = @(Get-ChildItem -LiteralPath $genre -Recurse -File) }
New-Samples @($item) $ffmpeg (Join-Path $out '聴き比べ')
if (@(Get-ChildItem -LiteralPath (Join-Path $out '聴き比べ') -File).Count -lt 8) { throw '聴き比べの数がちがう' }
# 「スマホに入れる.cmd」と同じ動かし方で、質問に答える（Windows だけ）：y → 1番の曲 → 0 聴き比べ → 1 ふつう
if ($env:OS -eq 'Windows_NT') {
    $answers = Join-Path $base 'answers.txt'; $asked = Join-Path $base 'asked.txt'
    function Ask([string]$text) {
        [IO.File]::WriteAllText($answers, $text)
        $bat = Join-Path $base 'ask.cmd'
        [IO.File]::WriteAllText($bat, "@chcp 65001 >nul`r`n@powershell -NoProfile -ExecutionPolicy Bypass -File `"$PSScriptRoot\Make-PhoneZip.ps1`" -Light -Songs `"$songs`" -Out `"$base\Out2`" < `"$answers`" > `"$asked`"`r`n@exit /b %errorlevel%`r`n")
        cmd /c $bat; if ($LASTEXITCODE -ne 0) { [IO.File]::ReadAllText($asked) | Out-Host; throw '質問に答える動かし方で止まった' }
    }
    Ask "`r`n"; if (Test-Path -LiteralPath "$base\Out2") { throw 'しないを選んだのに作った' }
    Ask "y`r`n1`r`n0`r`n1`r`n"; [IO.File]::ReadAllText($asked) | Out-Host
    if (-not (Test-Path -LiteralPath "$base\Out2\Songs\01 J-Pop.light.txt") -or -not (Test-Path -LiteralPath "$base\Out2\聴き比べ")) { throw '質問に答えても、軽い zip か聴き比べができていない' }
}
Remove-Item -LiteralPath $base -Recurse -Force
Write-Host 'OK：曲を軽くする'
