# PC の曲とスキンを、スマホ（TakeTaiko の Android 版）に入れる zip にする（12/25 たけらい「pc読んでzipして」）
#   元のファイルは読むだけで、変えない。できた zip は「ダウンロード\TakeTaiko-スマホ用」に入る
#   Songs・Skins：場所がちがうときに指定する。Pick：選ぶ番号（"all" で全部、"fix" でスキンの「足りない分」だけ。空ならその場で聞く）
param(
    [string]$Songs = (Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'TaikoSongsANDdannidoujyou'),
    [string]$Skins = (Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'TakeTaiko\Skins'),
    [string]$Out = (Join-Path $env:USERPROFILE 'Downloads\TakeTaiko-スマホ用'),
    [string]$Pick = ''
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$partLimit = 3.5GB   # 1つの zip の大きさ。4GB をこえると、USB でのコピーが失敗することがある

# TakeTaiko が使わないもの：TaikoNauts の控え（.spritefont-cache）と、絵・動画の編集用ファイル
#   .aup2 は編集用に見えるけど、本体が背景や演出の動きを読むのに使う（12/25 外していて、スマホの背景が真っ黒になった）
$skip = '.ymmp', '.psd', '.zip', '.tmp'
function Get-Wanted([string]$root) {
    Get-ChildItem -LiteralPath $root -Recurse -File -Force | Where-Object {
        $inside = $_.FullName.Substring($root.Length)
        ($inside -notmatch '\\\.(spritefont-cache|update-cache)\\') -and ($skip -notcontains $_.Extension.ToLowerInvariant())
    }
}

$items = @()
foreach ($pair in @(@('Songs', '曲', $Songs), @('Skins', 'スキン', $Skins))) {
    if (-not (Test-Path -LiteralPath $pair[2])) { Write-Host "$($pair[2]) がありません（とばします）" -ForegroundColor Yellow; continue }
    foreach ($dir in Get-ChildItem -LiteralPath $pair[2] -Directory | Sort-Object Name) {
        if ($dir.Name.StartsWith('.') -or $dir.Name -eq 'TaikoSim-Simple') { continue }   # シンプルスキンはアプリに入っている
        Write-Host "調べています：$($dir.Name)"
        $files = @(Get-Wanted $dir.FullName)
        if ($files.Count -eq 0) { continue }
        $items += [pscustomobject]@{ To = $pair[0]; Kind = $pair[1]; Name = $dir.Name; Root = $dir.FullName; Files = $files
            Size = ($files | Measure-Object Length -Sum).Sum; Tja = @($files | Where-Object Extension -eq '.tja').Count; Fix = $false }
    }
}
# 前に作った zip には .aup2 が入っていないので、それだけの小さい zip も作れるようにする（もう A-Style などを入れた人用）
foreach ($it in @($items | Where-Object To -eq 'Skins')) {
    $files = @($it.Files | Where-Object Extension -eq '.aup2')
    if ($files.Count -eq 0) { continue }
    $items += [pscustomobject]@{ To = 'Skins'; Kind = 'スキン'; Name = $it.Name; Root = $it.Root; Files = $files; Size = ($files | Measure-Object Length -Sum).Sum; Tja = 0; Fix = $true }
}
if ($items.Count -eq 0) { Write-Host '入れるものが見つかりませんでした' -ForegroundColor Red; exit 1 }

Write-Host ''
for ($i = 0; $i -lt $items.Count; $i++) {
    $it = $items[$i]; $count = if ($it.To -eq 'Songs') { "$($it.Tja)曲" } elseif ($it.Fix) { 'スキンの足りない分だけ（背景・演出の動き）' } else { 'スキン' }
    Write-Host ('{0,3}  {1}　{2}　{3:N2} GB' -f ($i + 1), $it.Name, $count, ($it.Size / 1GB))
}
Write-Host ('     全部で {0:N2} GB' -f (($items | Where-Object { -not $_.Fix } | Measure-Object Size -Sum).Sum / 1GB))
Write-Host ''
if ($Pick -eq '') { $Pick = Read-Host '入れたい番号を、スペースで区切って打って Enter（全部なら all）' }
$chosen = if ($Pick.Trim() -eq 'all') { @($items | Where-Object { -not $_.Fix }) } elseif ($Pick.Trim() -eq 'fix') { @($items | Where-Object Fix) } else {
    @([regex]::Matches($Pick, '\d+') | ForEach-Object { [int]$_.Value } | Sort-Object -Unique | Where-Object { $_ -ge 1 -and $_ -le $items.Count } | ForEach-Object { $items[$_ - 1] })
}
if (@($chosen).Count -eq 0) { Write-Host '番号が選ばれていないので、何もしないで終わります'; exit 0 }

$need = ($chosen | Measure-Object Size -Sum).Sum
$free = (New-Object IO.DriveInfo ([IO.Path]::GetPathRoot($Out))).AvailableFreeSpace
if ($free -lt $need + 1GB) { Write-Host ('PC の空きが足りません（いる {0:N1} GB / 空き {1:N1} GB）' -f ($need / 1GB), ($free / 1GB)) -ForegroundColor Red; exit 1 }

$bad = @()
foreach ($it in $chosen) {
    $folder = Join-Path $Out $it.To
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    # 大きすぎるときは、いくつかの zip に分ける
    $parts = @(); $now = New-Object Collections.Generic.List[object]; $sum = 0
    foreach ($file in $it.Files) {
        if ($now.Count -gt 0 -and $sum + $file.Length -gt $partLimit) { $parts += , $now; $now = New-Object Collections.Generic.List[object]; $sum = 0 }
        $now.Add($file); $sum += $file.Length
    }
    $parts += , $now
    for ($p = 0; $p -lt $parts.Count; $p++) {
        $name = $it.Name; if ($it.Fix) { $name += '_追加' }; if ($parts.Count -gt 1) { $name += "_$($p + 1)" }
        $path = Join-Path $folder "$name.zip"; $temp = "$path.part"
        if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp }
        $stream = [IO.File]::Open($temp, 'CreateNew')
        $zip = New-Object IO.Compression.ZipArchive($stream, [IO.Compression.ZipArchiveMode]::Create, $false, [Text.Encoding]::UTF8)
        try {
            $done = 0
            foreach ($file in $parts[$p]) {
                $entry = $it.Name + $file.FullName.Substring($it.Root.Length).Replace('\', '/')
                # 音と絵はもう縮んでいるので、そのまま入れる（速い）
                $level = if ('.tja', '.def', '.json', '.txt', '.wav' -contains $file.Extension.ToLowerInvariant()) { 'Fastest' } else { 'NoCompression' }
                try { [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file.FullName, $entry, [IO.Compression.CompressionLevel]$level) }
                catch { $bad += "$($file.FullName)：$($_.Exception.Message)" }
                $done++
                if ($done % 20 -eq 0) { Write-Progress -Activity "$name.zip" -Status "$done / $($parts[$p].Count)" -PercentComplete ($done * 100 / $parts[$p].Count) }
            }
        }
        finally { $zip.Dispose(); $stream.Dispose() }
        Write-Progress -Activity "$name.zip" -Completed
        Move-Item -LiteralPath $temp -Destination $path -Force
        Write-Host ('できた：{0}\{1}.zip　{2:N2} GB' -f $it.To, $name, ((Get-Item -LiteralPath $path).Length / 1GB)) -ForegroundColor Green
    }
}
if ($bad.Count -gt 0) { Write-Host "`n入れられなかったファイル：" -ForegroundColor Yellow; $bad | ForEach-Object { Write-Host "  $_" } }
Write-Host "`nスマホの  Android\media\io.github.takerai2708.taketaiko  に、Songs と Skins をそのままコピーしてください。"
Write-Host 'TakeTaiko を開くと、zip の中身を取り出します（取り出せたら、スマホの zip は消えます）。'
if ($env:TAKE_NO_OPEN -ne '1') { Invoke-Item -LiteralPath $Out }
exit 0
