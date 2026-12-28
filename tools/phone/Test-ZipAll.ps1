# Zip-All.ps1 を、まねのフォルダで確かめる（Test-PhoneZip.ps1 から動く）
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$base = Join-Path ([Environment]::GetFolderPath('UserProfile')) "zipall-$(Get-Random)"; $env:TAKE_NO_OPEN = '1'
$files = @{ 'Songs/01 J-Pop/曲 ～恋～ [新]/a.tja' = 'TITLE:a'; "Songs/01 J-Pop/it's 100%/a.ogg" = ('x' * 3000000); 'Songs/2026段位道場 初段～名人/dan.def' = '#TITLE:a'; 'Skins/A-Style/SkinConfig.json' = '{}'; 'Skins/A-Style/絵.psd' = 'psd'; 'Skins/A-Style/.spritefont-cache/a.bin' = 'c'; 'Skins/TaikoSim-Simple/SkinConfig.json' = '{}'; 'Skins/A-Style/動画.mp4' = '' }
foreach ($k in $files.Keys) { $p = Join-Path $base $k; [void][IO.Directory]::CreateDirectory((Split-Path $p)); [IO.File]::WriteAllText($p, $files[$k]) }
[void][IO.Directory]::CreateDirectory((Join-Path $base 'Songs/09 創作譜面'))
foreach ($i in 1..2) {   # 2回目は上書き
    & (Join-Path $PSScriptRoot 'Zip-All.ps1') -Songs (Join-Path $base 'Songs') -Skins (Join-Path $base 'Skins') -Out (Join-Path $base 'Out')
    if (@(Get-ChildItem -LiteralPath (Join-Path $base 'Out')).Count -ne 2) { throw 'zip が2つではない' }
}
foreach ($n in 'Songs', 'Skins') { [IO.Compression.ZipFile]::ExtractToDirectory((Join-Path $base "Out/$n.zip"), (Join-Path $base "x/$n")) }
foreach ($k in $files.Keys) { if ([IO.File]::ReadAllText((Join-Path $base "x/$k")) -cne $files[$k]) { throw "中身がちがう：$k" } }
if (-not (Test-Path -LiteralPath (Join-Path $base 'x/Songs/09 創作譜面'))) { throw '空のフォルダが無い' }
if (@(Get-ChildItem -LiteralPath (Join-Path $base 'x') -Recurse -File -Force).Count -ne $files.Count) { throw '数がちがう' }
Remove-Item -LiteralPath $base -Recurse -Force
Write-Host 'OK：全部まとめて zip'
