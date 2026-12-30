# Make-LiteSkin.ps1 を、まねのスキンで動かして確かめる（GitHub Actions の Windows 用）
param([string]$Tool)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
Add-Type -AssemblyName System.Drawing
$root = Join-Path $env:USERPROFILE "skinlite-$(Get-Random)"; $s = "$root\Skins\T-Style"
function Draw([string]$rel, [int]$seed) {
    $path = "$s\$rel"; [void][IO.Directory]::CreateDirectory((Split-Path $path))
    $b = New-Object Drawing.Bitmap 300, 200; $r = New-Object Random $seed
    for ($y = 40; $y -lt 160; $y++) { for ($x = 60; $x -lt 240; $x++) { $b.SetPixel($x, $y, [Drawing.Color]::FromArgb(255, $x, ($y + $r.Next(4)), 120)) } }
    $b.Save($path, [Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
}
$c = 'Image\99.Common\Chara\143.星のカービィ'
0..44 | ForEach-Object { Draw "$c\normal\$_.png" $_ }
0..2 | ForEach-Object { Draw "Image\99.Common\Chara\106.黒達人\gogo\$_.png" $_ }
Draw 'Image\05.Result\Panel.png' 1
[IO.File]::WriteAllText("$s\$c\Config.json", '{}')
[IO.File]::WriteAllText("$s\SkinConfig.json", '{ "skinName": "T-Style", "skinVersion": "1" }')
(Get-Item -LiteralPath "$s\$c\normal\3.png").IsReadOnly = $true
function Sums([string]$p) { (Get-ChildItem -LiteralPath $p -Recurse -File | Sort-Object FullName | Get-FileHash | ForEach-Object Hash) -join '' }
$first = Sums $s
function Run { powershell -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot\Make-LiteSkin.ps1" -Skins "$root\Skins" -Work "$root\Work" -Tool $Tool | Out-Host; $LASTEXITCODE }
# 前に途中で止まった形：こわれた絵が1枚ある
$half = "$root\Work\T-StyleLite\$c\normal"; [void][IO.Directory]::CreateDirectory($half); [IO.File]::WriteAllBytes("$half\5.png", [byte[]](0x89, 0x50, 1, 2))
if ((Run) -ne 0) { throw '失敗した' }
$g = "$root\Skins\T-StyleLite"
if ((Sums $s) -ne $first) { throw '元のスキンが変わった' }
if (@(Get-ChildItem -LiteralPath $g -Recurse -File).Count -ne @(Get-ChildItem -LiteralPath $s -Recurse -File).Count) { throw '数がちがう' }
foreach ($p in Get-ChildItem -LiteralPath "$g\Image\99.Common\Chara" -Recurse -Filter *.png) {
    if ([IO.File]::ReadAllBytes($p.FullName)[25] -ne 3) { throw "軽くなっていない：$($p.FullName)" }
    $i = [Drawing.Image]::FromFile($p.FullName); if ($i.Width -ne 300 -or $i.Height -ne 200) { throw '大きさがちがう' }; $i.Dispose()
}
if ((Get-FileHash "$g\Image\05.Result\Panel.png").Hash -ne (Get-FileHash "$s\Image\05.Result\Panel.png").Hash) { throw 'キャラ以外の絵が変わった' }
if ((Get-Content -LiteralPath "$g\SkinConfig.json" -Raw | ConvertFrom-Json).skinName -ne 'T-StyleLite') { throw '名前が変わっていない' }
$made = Sums $g
if ((Run) -ne 1 -or (Sums $g) -ne $made) { throw 'もうあるときは、触らずに止まるはず' }
Write-Host 'OK：軽いスキン作り'
exit 0
