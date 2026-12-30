# スキンを丸ごとコピーして、キャラの絵だけ「色を256色にまとめた PNG」に軽くした別スキンを作る（12/30 たけらい）
#   元のスキンは読むだけで、変えない。できあがるまでは別の場所で作り、最後に Skins の中へ移す
#   pngquant.exe をこのファイルと同じ場所に置いて使う（https://pngquant.org　GPL v3。リポジトリにも配る ZIP にも入れない）
#   途中で閉じても、もう一度動かせば続きからできる
param(
    [string]$From = 'T-Style',
    [string]$To = 'T-StyleLite',
    [string]$Skins = (Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'TakeTaiko\Skins'),
    [string]$Work = (Join-Path $env:LOCALAPPDATA 'TakeTaiko-SkinLite'),
    [string]$Tool = (Join-Path $PSScriptRoot 'pngquant.exe')
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
function Stop-Here([string]$why) { Write-Host $why -ForegroundColor Red; exit 1 }

$src = Join-Path $Skins $From; $goal = Join-Path $Skins $To; $tmp = Join-Path $Work $To
$chara = '\Image\99.Common\Chara\'
if (-not (Test-Path -LiteralPath $Tool)) { Stop-Here "pngquant.exe がありません：$Tool" }
if (-not (Test-Path -LiteralPath $src)) { Stop-Here "$From が見つかりません：$src" }
if (Test-Path -LiteralPath $goal) { Stop-Here "$To はもうあります。作り直すときは、先にそのフォルダを消すか名前を変えてください：$goal" }

# PNG の頭だけ読む（幅・高さ・色の種類。3 が「256色にまとめた」形）。PNG でなければ null
function Read-Png([string]$path) {
    $f = [IO.File]::OpenRead($path)
    try {
        $b = New-Object byte[] 26
        if ($f.Read($b, 0, 26) -ne 26 -or $b[0] -ne 0x89 -or $b[1] -ne 0x50) { return $null }
        $e = New-Object byte[] 8; [void]$f.Seek(-8, 'End'); [void]$f.Read($e, 0, 8)
        if ([Text.Encoding]::ASCII.GetString($e, 0, 4) -ne 'IEND') { return $null }   # 途中で切れている
        return [pscustomobject]@{ Size = [BitConverter]::ToString($b, 16, 8); Color = $b[25] }
    } finally { $f.Dispose() }
}

Write-Host "調べています：$From"
$files = @(Get-ChildItem -LiteralPath $src -Recurse -File -Force)
$before = ($files | Measure-Object Length -Sum).Sum
$drive = New-Object IO.DriveInfo ([IO.Path]::GetPathRoot([IO.Path]::GetFullPath($Work)))
if ($drive.AvailableFreeSpace -lt $before + 1GB) { Stop-Here ('空きが足りません。{0:N1} GB 空けてください' -f (($before + 1GB) / 1GB)) }
Write-Host ('{0} 個・{1:N2} GB' -f $files.Count, ($before / 1GB))

# ① コピー（前に途中まで作った分は、そのまま使う）
$todo = New-Object Collections.Generic.List[object]; $n = 0; $made = @{}
foreach ($f in $files) {
    $rel = $f.FullName.Substring($src.Length); $out = $tmp + $rel; $n++
    if ($n % 200 -eq 0) { Write-Progress -Activity '① コピー' -Status "$n / $($files.Count)" -PercentComplete (100 * $n / $files.Count) }
    $isChara = $rel.StartsWith($chara, [StringComparison]::OrdinalIgnoreCase) -and $f.Extension -eq '.png'
    if ($isChara -and [IO.File]::Exists($out)) {
        $have = Read-Png $out
        if ($have -and $have.Color -eq 3) { continue }
    }
    $dir = [IO.Path]::GetDirectoryName($out)
    if (-not $made[$dir]) { [void][IO.Directory]::CreateDirectory($dir); $made[$dir] = $true }
    if ([IO.File]::Exists($out)) { [IO.File]::SetAttributes($out, 'Normal') }
    [IO.File]::Copy($f.FullName, $out, $true)
    [IO.File]::SetAttributes($out, 'Normal')   # 読み取り専用のままだと、軽くした絵を上書きできない
    if ($isChara) { $todo.Add($out) }
}
Write-Progress -Activity '① コピー' -Completed

# ② 軽くする。同じフォルダの絵を40枚ずつ渡す。日本語のフォルダ名は渡さず、そのフォルダの中で動かす
$jobs = New-Object Collections.Generic.Queue[object]
foreach ($g in ($todo | Group-Object { [IO.Path]::GetDirectoryName($_) })) {
    $names = @($g.Group | ForEach-Object { [IO.Path]::GetFileName($_) })
    for ($i = 0; $i -lt $names.Count; $i += 40) {
        $jobs.Enqueue([pscustomobject]@{ Dir = $g.Name; Names = @($names[$i..([Math]::Min($i + 39, $names.Count - 1))]) })
    }
}
$limit = [Math]::Max(1, [Environment]::ProcessorCount - 2); $running = @(); $done = 0
while ($jobs.Count -gt 0 -or $running.Count -gt 0) {
    while ($jobs.Count -gt 0 -and $running.Count -lt $limit) {
        $j = $jobs.Dequeue()
        $p = New-Object Diagnostics.ProcessStartInfo $Tool
        # 画質が80を下回る絵と、小さくならない絵は、元のまま残る
        $p.Arguments = '--quality=80-98 --speed 3 --skip-if-larger --force --ext .png -- ' + (($j.Names | ForEach-Object { '"' + $_ + '"' }) -join ' ')
        $p.WorkingDirectory = $j.Dir; $p.UseShellExecute = $false; $p.CreateNoWindow = $true
        $proc = [Diagnostics.Process]::Start($p); $proc.PriorityClass = 'BelowNormal'
        $running += [pscustomobject]@{ P = $proc; Count = $j.Names.Count; Dir = $j.Dir }
    }
    Start-Sleep -Milliseconds 100
    foreach ($r in @($running | Where-Object { $_.P.HasExited })) {
        if (0, 98, 99 -notcontains $r.P.ExitCode) { Write-Host "うまく軽くできなかった絵があります（元のまま使います）：$($r.Dir)　番号 $($r.P.ExitCode)" -ForegroundColor Yellow }
        $done += $r.Count
    }
    $running = @($running | Where-Object { -not $_.P.HasExited })
    if ($todo.Count) { Write-Progress -Activity '② キャラの絵を軽くする' -Status "$done / $($todo.Count) 枚" -PercentComplete (100 * $done / $todo.Count) }
}
Write-Progress -Activity '② キャラの絵を軽くする' -Completed

# ③ 確かめる：数が同じか・キャラの絵が壊れていないか・大きさ（幅と高さ）が元と同じか
Write-Host '確かめています'
$bad = 0; $lite = 0; $pics = 0
foreach ($f in $files) {
    $rel = $f.FullName.Substring($src.Length); $out = $tmp + $rel
    if (-not [IO.File]::Exists($out)) { $bad++; Write-Host "ありません：$rel" -ForegroundColor Red; continue }
    if ($rel.StartsWith($chara, [StringComparison]::OrdinalIgnoreCase) -and $f.Extension -eq '.png') {
        $pics++; $a = Read-Png $f.FullName; $b = Read-Png $out
        if ($a -and (-not $b -or $a.Size -ne $b.Size)) { $bad++; Write-Host "壊れています：$rel" -ForegroundColor Red } elseif ($b -and $b.Color -eq 3) { $lite++ }
    } elseif ((New-Object IO.FileInfo $out).Length -ne $f.Length) { $bad++; Write-Host "大きさがちがいます：$rel" -ForegroundColor Red }
}
if ($bad -gt 0) { Stop-Here "$bad 個おかしいので、Skins には入れませんでした。もう一度動かしてみてください" }

# スキンの名前だけ書きかえる（選ぶ画面で見分けるため）
$config = Join-Path $tmp 'SkinConfig.json'
if (Test-Path -LiteralPath $config) {
    $text = [IO.File]::ReadAllText($config)
    $text = [regex]::Replace($text, '("skinName"\s*:\s*")[^"]*(")', { param($m) $m.Groups[1].Value + $To + $m.Groups[2].Value })
    [IO.File]::WriteAllText($config, $text, (New-Object Text.UTF8Encoding $true))
}
$after = (Get-ChildItem -LiteralPath $tmp -Recurse -File -Force | Measure-Object Length -Sum).Sum
Move-Item -LiteralPath $tmp -Destination $goal
Write-Host ''
Write-Host ('できました：{0}' -f $goal) -ForegroundColor Green
Write-Host ('{0:N2} GB → {1:N2} GB　（キャラの絵 {2} 枚のうち {3} 枚を軽くした）' -f ($before / 1GB), ($after / 1GB), $pics, $lite)
