# Make-PhoneZip.ps1 を、まねのフォルダで動かして確かめる（GitHub Actions の Windows 用。PC の本物の曲は触らない）
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = Join-Path $env:USERPROFILE "phonezip-$(Get-Random)"   # TEMP は RUNNER~1 のような短い名前で返ることがある
function Put([string]$path, [string]$text) { $full = Join-Path $root $path; [void][IO.Directory]::CreateDirectory((Split-Path $full)); [IO.File]::WriteAllText($full, $text) }
Put 'Songs\01 J-Pop\box.def' '#TITLE:J-Pop'
Put 'Songs\01 J-Pop\1・2・3 ～Koi～ [新]\a.tja' 'TITLE:a'
Put 'Songs\01 J-Pop\1・2・3 ～Koi～ [新]\a.ogg' 'ogg'
Put 'Songs\01 J-Pop\.59\b.tja' 'TITLE:b'
Put 'Songs\02 アニメ\c\c.tja' 'TITLE:c'
Put 'Skins\A-Style\SkinConfig.json' '{}'
Put 'Skins\A-Style\Image\x.png' 'png'
Put 'Skins\A-Style\Image\x.aup2' 'edit'
Put 'Skins\A-Style\Font\.spritefont-cache\big.bin' 'cache'
Put 'Skins\TaikoSim-Simple\SkinConfig.json' '{}'
$env:TAKE_NO_OPEN = '1'
& "$PSScriptRoot\Test-LightSongs.ps1"   # 曲を軽くするほう
& "$PSScriptRoot\Test-ZipAll.ps1"
& "$PSScriptRoot\Make-PhoneZip.ps1" -Songs "$root\Songs" -Skins "$root\Skins" -Out "$root\Out" -Pick '1 3' -Quality same
$got = @(Get-ChildItem "$root\Out" -Recurse -File | ForEach-Object { $_.FullName.Substring("$root\Out\".Length) } | Sort-Object)
Write-Host "できたもの：$($got -join ' / ')"
if (($got -join '|') -ne 'Skins\A-Style.zip|Songs\01 J-Pop.zip') { throw 'できた zip がちがう' }
function Names([string]$zip) { $z = [IO.Compression.ZipFile]::OpenRead($zip); try { ($z.Entries | ForEach-Object FullName | Sort-Object) -join '|' } finally { $z.Dispose() } }
$a = Names "$root\Out\Songs\01 J-Pop.zip"; $b = Names "$root\Out\Skins\A-Style.zip"
Write-Host $a; Write-Host $b
foreach ($want in '01 J-Pop/box.def', '01 J-Pop/1・2・3 ～Koi～ [新]/a.tja', '01 J-Pop/1・2・3 ～Koi～ [新]/a.ogg', '01 J-Pop/.59/b.tja') { if ($a.Split('|') -notcontains $want) { throw "$want が入っていない" } }
if ($b -ne 'A-Style/Image/x.aup2|A-Style/Image/x.png|A-Style/SkinConfig.json') { throw 'スキンの中身がちがう' }
& "$PSScriptRoot\Make-PhoneZip.ps1" -Songs "$root\Songs" -Skins "$root\Skins" -Out "$root\Out2" -Pick 'all' -Quality same
if (@(Get-ChildItem "$root\Out2" -Recurse -File).Count -ne 3) { throw 'all で3つできない' }
& "$PSScriptRoot\Make-PhoneZip.ps1" -Songs "$root\Songs" -Skins "$root\Skins" -Out "$root\Out3" -Pick 'fix'
if ((Names "$root\Out3\Skins\A-Style_追加.zip") -ne 'A-Style/Image/x.aup2' -or @(Get-ChildItem "$root\Out3" -Recurse -File).Count -ne 1) { throw 'fix の中身がちがう' }
# スマホに入れる道具：Windows の PowerShell で読めて、スマホが無いときに落ち着いて止まるか
$adb = Join-Path $env:ANDROID_HOME 'platform-tools\adb.exe'
# 先に裏の adb を起こしておく（道具の中で起こすと、出力を受け取っているこの試験が終わらなくなる。ふつうに使う分には関係ない）
$server = Start-Process $adb 'start-server' -WindowStyle Hidden -PassThru; [void]$server.WaitForExit(30000)
powershell -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot\Send-Phone.ps1" -From "$root\Out" -Adb $adb -Pick all | Tee-Object -Variable said
if ($LASTEXITCODE -ne 1 -or ($said -join '') -notmatch 'スマホが見つかりません') { throw 'スマホが無いときの止まり方がちがう' }
Start-Process $adb 'kill-server' -WindowStyle Hidden
Write-Host 'OK：PC の zip 作り'
