# Songs と Skins の中身を全部、それぞれ1つの zip にする（12/26 たけらい「songsとskinsをそれぞれ中身全てをいれてzip化して欲しい」）
#   元のファイルは読むだけで、変えない。できた zip は「ダウンロード\TakeTaiko-まとめ」の Songs.zip と Skins.zip
#   何も外さない（スマホ用の Make-PhoneZip.ps1 は、編集用の絵・動画などを外す）
param(
    [string]$Songs = (Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'TaikoSongsANDdannidoujyou'),
    [string]$Skins = (Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'TakeTaiko\Skins'),
    [string]$Out = (Join-Path $env:USERPROFILE 'Downloads\TakeTaiko-まとめ')
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$text = '.tja', '.json', '.def', '.txt', '.csv', '.ini', '.lua', '.aup2', '.md', '.xml', '.bmp', '.wav'   # 縮むものだけ縮める。音と絵はもう縮んでいる
$work = @()
foreach ($pair in @(@('Songs', $Songs), @('Skins', $Skins))) {
    if (-not (Test-Path -LiteralPath $pair[1])) { Write-Host "$($pair[1]) がありません（とばします）" -ForegroundColor Yellow; continue }
    Write-Host "調べています：$($pair[1])"
    $root = (Get-Item -LiteralPath $pair[1] -Force).FullName.TrimEnd('\', '/')
    $all = @(Get-ChildItem -LiteralPath $root -Recurse -Force)
    $files = @($all | Where-Object { -not $_.PSIsContainer })
    if ($files.Count -eq 0) { Write-Host '  中身がありません（とばします）' -ForegroundColor Yellow; continue }
    $size = ($files | Measure-Object Length -Sum).Sum
    Write-Host ('  {0:N0} 個　{1:N2} GB' -f $files.Count, ($size / 1GB))
    $work += [pscustomobject]@{ Name = $pair[0]; Root = $root; Files = $files; Folders = @($all | Where-Object PSIsContainer); Size = $size }
}
if ($work.Count -eq 0) { Write-Host 'まとめるものがありませんでした' -ForegroundColor Red; exit 1 }

New-Item -ItemType Directory -Force -Path $Out | Out-Null
$need = ($work | Measure-Object Size -Sum).Sum + 1GB
$free = ([IO.DriveInfo][IO.Path]::GetPathRoot((Get-Item -LiteralPath $Out).FullName)).AvailableFreeSpace
if ($free -lt $need) { Write-Host ('空きが足りません。あと {0:N1} GB 空けてください（いるのは {1:N1} GB、今の空きは {2:N1} GB）' -f (($need - $free) / 1GB), ($need / 1GB), ($free / 1GB)) -ForegroundColor Red; exit 1 }

$bad = @()
foreach ($it in $work) {
    $path = Join-Path $Out "$($it.Name).zip"; $temp = "$path.tmp"
    $watch = [Diagnostics.Stopwatch]::StartNew(); $done = 0L; $count = 0; $shown = -1; $buffer = New-Object byte[] 1048576
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force }
    $zip = [IO.Compression.ZipFile]::Open($temp, 'Create')
    try {
        foreach ($folder in $it.Folders) { [void]$zip.CreateEntry($folder.FullName.Substring($it.Root.Length + 1).Replace('\', '/') + '/') }   # 空のフォルダも残す
        foreach ($file in $it.Files) {
            $name = $file.FullName.Substring($it.Root.Length + 1).Replace('\', '/')
            try { $from = New-Object IO.FileStream($file.FullName, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite) }
            catch { $bad += "$($it.Name)/$name"; continue }   # 読めないファイルは、あとでまとめて知らせる
            try {
                $level = if ($text -contains $file.Extension.ToLowerInvariant()) { 'Fastest' } else { 'NoCompression' }
                $entry = $zip.CreateEntry($name, [IO.Compression.CompressionLevel]$level)
                if ($file.LastWriteTime.Year -ge 1980) { $entry.LastWriteTime = $file.LastWriteTime }
                $to = $entry.Open()
                try {
                    while (($n = $from.Read($buffer, 0, $buffer.Length)) -gt 0) {
                        $to.Write($buffer, 0, $n); $done += $n
                        $percent = [int][Math]::Min(100, $done * 100 / [Math]::Max(1, $it.Size))
                        if ($percent -ne $shown) {
                            $shown = $percent
                            Write-Progress -Activity "$($it.Name) をまとめています" -Status ('{0}%　{1:N1} / {2:N1} GB' -f $percent, ($done / 1GB), ($it.Size / 1GB)) -PercentComplete $percent -SecondsRemaining ($watch.Elapsed.TotalSeconds / [Math]::Max(1, $done) * ($it.Size - $done))
                        }
                    }
                } finally { $to.Dispose() }
                $count++
            } finally { $from.Dispose() }
        }
    } finally { $zip.Dispose(); Write-Progress -Activity "$($it.Name) をまとめています" -Completed }

    # 開き直して、数と大きさが合うか見る
    $check = [IO.Compression.ZipFile]::OpenRead($temp)
    try { $in = @($check.Entries | Where-Object { -not $_.FullName.EndsWith('/') }); $sum = ($in | Measure-Object Length -Sum).Sum } finally { $check.Dispose() }
    if ($in.Count -ne $count -or $sum -ne $done) { Remove-Item -LiteralPath $temp -Force; Write-Host "$($it.Name).zip を確かめたら、中身が合いませんでした。もう一度動かしてください" -ForegroundColor Red; exit 1 }
    Move-Item -LiteralPath $temp -Destination $path -Force
    Write-Host ('できた：{0}.zip　{1:N0} 個　{2:N2} GB' -f $it.Name, $count, ((Get-Item -LiteralPath $path).Length / 1GB)) -ForegroundColor Green
}
if ($bad.Count -gt 0) { Write-Host "`n読めなくて入っていないファイル $($bad.Count) 個：" -ForegroundColor Yellow; $bad | Select-Object -First 20 | ForEach-Object { Write-Host "  $_" } }
Write-Host "`n場所：$Out"
if ($env:TAKE_NO_OPEN -ne '1') { Invoke-Item -LiteralPath $Out }
