# USB でつないだスマホに、TakeTaiko（Android 版）と、曲・スキンの zip を入れる（12/25 たけらい「usbデバックはオンになってるよ」）
#   スマホの USB デバッグがオンのときだけ使える。スマホのファイルは消さない（同じ名前の zip は上書き）
param(
    [string]$From = (Join-Path $env:USERPROFILE 'Downloads\TakeTaiko-スマホ用'),
    [string]$Apk = '',
    [string]$Adb = '',
    [string]$Pick = ''
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$app = 'io.github.takerai2708.taketaiko'
$needVersion = [version]'0.2.1'   # 置き場所と速さを直した版（0.1.1 は、S25 Ultra で素材を取り出せなかった）
$dir = "/sdcard/Android/media/$app"
function Stop-Here([string]$text) { Write-Host $text -ForegroundColor Red; exit 1 }

# ----- adb（スマホとやりとりする Google の道具） -----
function Find-Adb {
    $found = Get-Command adb -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($found) { return $found.Source }
    foreach ($base in $env:LOCALAPPDATA, ${env:ProgramFiles(x86)}, $env:ProgramFiles) {
        if (-not $base) { continue }
        foreach ($sub in 'Android\Sdk\platform-tools\adb.exe', 'Android\android-sdk\platform-tools\adb.exe', 'Microsoft\WinGet\Links\adb.exe') {
            $path = Join-Path $base $sub
            if (Test-Path -LiteralPath $path) { return $path }
        }
    }
    if ($env:LOCALAPPDATA) {
        $path = Get-ChildItem (Join-Path $env:LOCALAPPDATA 'Microsoft\WinGet\Packages\Google.PlatformTools*') -Recurse -Filter adb.exe -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($path) { return $path.FullName }
    }
    return ''
}
if ($Adb -eq '') { $Adb = Find-Adb }
if ($Adb -eq '') {
    Write-Host 'スマホとやりとりする道具（Google の Platform-Tools）が、PC に見つかりませんでした。'
    if ((Read-Host 'winget で Google 公式のものを入れますか？（y で入れる）') -ne 'y') { Stop-Here '入れないで終わります' }
    winget install --id Google.PlatformTools --exact --source winget
    $Adb = Find-Adb
    if ($Adb -eq '') { Stop-Here '入れたけど見つかりません。この窓を閉じて、もう一度ダブルクリックしてください' }
}

# ----- スマホ -----
& $Adb start-server
$phones = @(& $Adb devices | Select-Object -Skip 1 | Where-Object { $_ -match '\S' } | ForEach-Object { $p = $_ -split '\s+'; [pscustomobject]@{ Id = $p[0]; State = $p[1] } })
if ($phones.Count -eq 0) { Stop-Here 'スマホが見つかりません。USB ケーブルと、スマホの「USB デバッグ」を確かめてください' }
if (@($phones | Where-Object State -eq 'unauthorized').Count -gt 0) { Stop-Here 'スマホの画面に「USB デバッグを許可しますか？」が出ています。許可してから、もう一度ダブルクリックしてください' }
$phones = @($phones | Where-Object State -eq 'device')
if ($phones.Count -ne 1) { Stop-Here "使えるスマホが $($phones.Count) 台です。1台だけつないでください" }
$id = $phones[0].Id
Write-Host "スマホ：$("$(& $Adb -s $id shell getprop ro.product.model)".Trim())" -ForegroundColor Green

# ----- アプリ -----
function Get-AppVersion {
    $line = & $Adb -s $id shell dumpsys package $app | Where-Object { $_ -match 'versionName=' } | Select-Object -First 1
    if ("$line" -match 'versionName=([\d.]+)') { return [version]$Matches[1] }
    return $null
}
$version = Get-AppVersion
if ($null -eq $version -or $version -lt $needVersion) {
    if ($Apk -eq '') {
        $downloads = Join-Path $env:USERPROFILE 'Downloads'
        $file = Get-ChildItem -Path (Join-Path $downloads '*') -File -Include 'TakeTaiko-Android*.zip', 'TakeTaiko*.apk' | Where-Object Name -notmatch 'Probe' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if (-not $file) { $file = Get-ChildItem -Path (Join-Path $downloads 'TakeTaiko-Android*\TakeTaiko.apk') -File -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1 }
        if (-not $file) { Stop-Here "スマホの TakeTaiko が $(if ($version) { "古い版（$version）" } else { '入っていません' })。GitHub から TakeTaiko-Android をダウンロードして（zip のままでいい）、もう一度ダブルクリックしてください" }
        $Apk = $file.FullName
    }
    if ($Apk -like '*.zip') {
        $temp = Join-Path ([IO.Path]::GetTempPath()) "taketaiko-apk-$PID"
        Expand-Archive -LiteralPath $Apk -DestinationPath $temp -Force
        $Apk = (Get-ChildItem -LiteralPath $temp -Recurse -Filter '*.apk' | Select-Object -First 1).FullName
    }
    Write-Host "アプリを入れています：$Apk"
    & $Adb -s $id install -r $Apk
    if ($LASTEXITCODE -ne 0) { Stop-Here 'アプリを入れられませんでした。上の英語の行をスクショで送ってください（スマホの「自動ブロッカー」がオンだと、止められます）' }
    $version = Get-AppVersion
    if ($null -eq $version -or $version -lt $needVersion) { Stop-Here "入れた版（$version）が古いです。$needVersion 以上が必要です" }
}
Write-Host "TakeTaiko $version" -ForegroundColor Green

# ----- 何を入れるか -----
$items = @()
foreach ($kind in 'Songs', 'Skins') {
    $folder = Join-Path $From $kind
    if (Test-Path -LiteralPath $folder) { $items += @(Get-ChildItem -LiteralPath $folder -Filter '*.zip' -File | Sort-Object Name | ForEach-Object { [pscustomobject]@{ Kind = $kind; File = $_ } }) }
}
if ($items.Count -eq 0) { Stop-Here "$From に zip がありません。先に「スマホ用zipを作る.cmd」を動かしてください" }
Write-Host ''
for ($i = 0; $i -lt $items.Count; $i++) {
    $light = if (Test-Path -LiteralPath ($items[$i].File.FullName -replace '\.zip$', '.light.txt')) { '　（軽くした曲）' } else { '' }
    Write-Host ('{0,3}  {1}　{2}　{3:N2} GB{4}' -f ($i + 1), $items[$i].Kind, $items[$i].File.BaseName, ($items[$i].File.Length / 1GB), $light)
}
$freeKb = 0
$df = @(& $Adb -s $id shell df -k /sdcard) | Select-Object -Last 1
if ("$df" -match '^\S+\s+\d+\s+\d+\s+(\d+)') { $freeKb = [long]$Matches[1] }
Write-Host ('     スマホの空き {0:N1} GB' -f ($freeKb / 1MB))
Write-Host ''
if ($Pick -eq '') { $Pick = Read-Host '入れたい番号を、スペースで区切って打って Enter（全部なら all、スキンの背景を直すだけなら そのまま Enter）' }
$chosen = if ($Pick.Trim() -eq 'all') { $items } elseif ($Pick.Trim() -eq 'fix') { @($items | Where-Object { $_.File.BaseName.EndsWith('_追加') }) } else {
    @([regex]::Matches($Pick, '\d+') | ForEach-Object { [int]$_.Value } | Sort-Object -Unique | Where-Object { $_ -ge 1 -and $_ -le $items.Count } | ForEach-Object { $items[$_ - 1] })
}
$chosen = @($chosen)
# スキンの「足りない分」は、選び忘れても自動で足す（12/26 別の cmd を押さないと直らなくて、背景が出ないままだった）
$chosen += @($items | Where-Object { $_.File.BaseName.EndsWith('_追加') -and $chosen -notcontains $_ })
$names = @($chosen | ForEach-Object { $_.File.BaseName })
# 「足りない分」は、そのスキンがスマホに入っているときだけ送る（無いと、中身のほとんど無いスキンができる）
$chosen = @($chosen | Where-Object {
    if (-not $_.File.BaseName.EndsWith('_追加')) { return $true }
    $skin = $_.File.BaseName.Substring(0, $_.File.BaseName.Length - '_追加'.Length)
    if ($names -contains $skin) { return $true }   # 本体も、これから送る
    $found = "$(& $Adb -s $id shell "if [ -d '$dir/Skins/$skin' ] || [ -d '/sdcard/Android/data/$app/files/Skins/$skin' ]; then echo yes; fi")".Trim()
    if ($found -ne 'yes') { Write-Host "$skin はスマホに入っていないので、足りない分は送りません" }
    $found -eq 'yes'
})
if ($chosen.Count -eq 0) { Write-Host '送るものがないので、何もしないで終わります'; exit 0 }
Write-Host "送るもの：$(($chosen | ForEach-Object { $_.File.BaseName }) -join '、')"
# 取り出している間は、zip と中身の両方が入る
$sizes = @($chosen | ForEach-Object { $_.File.Length })
$need = ($sizes | Measure-Object -Sum).Sum + ($sizes | Measure-Object -Maximum).Maximum + 1GB
if ($freeKb -gt 0 -and $freeKb * 1KB -lt $need) { Stop-Here ('スマホの空きが足りません（{0:N1} GB いります）。番号を減らしてください' -f ($need / 1GB)) }

# ----- コピー -----
& $Adb -s $id shell am force-stop $app   # コピーの途中でアプリが zip を読まないように
& $Adb -s $id shell mkdir -p "$dir/Songs" "$dir/Skins"
foreach ($it in $chosen) {
    $to = "$dir/$($it.Kind)/$($it.File.Name)"
    Write-Host "コピー：$($it.File.Name)"
    # 前のコピーが残っていて、大きさも同じなら、もう一度送らない
    $there = "$(& $Adb -s $id shell "stat -c %s '$($to.Replace("'", "'\''"))' 2>/dev/null")".Trim()
    if ($there -eq "$($it.File.Length)") { Write-Host '  もうスマホにある（とばします）' -ForegroundColor Green; continue }
    # 途中で抜けても、作りかけを zip として読まないように、終わってから名前を変える
    & $Adb -s $id push $it.File.FullName "$to.part"
    if ($LASTEXITCODE -ne 0) { Stop-Here 'コピーできませんでした。ケーブルを確かめて、もう一度ダブルクリックしてください' }
    $quoted = "'" + $to.Replace("'", "'\''") + "'"
    $partName = "'" + "$to.part".Replace("'", "'\''") + "'"
    $size = "$(& $Adb -s $id shell "stat -c %s $partName")".Trim()
    if ($size -ne "$($it.File.Length)") { Stop-Here "大きさが合いません（PC $($it.File.Length) / スマホ $size）。もう一度ダブルクリックしてください" }
    & $Adb -s $id shell "mv -f $partName $quoted"
    if ($LASTEXITCODE -ne 0) { Stop-Here '名前を変えられませんでした' }
    Write-Host "  OK" -ForegroundColor Green
}

& $Adb -s $id shell monkey -p $app -c android.intent.category.LAUNCHER 1 | Out-Null
Write-Host "`n全部入りました。スマホで TakeTaiko を開きました。中身の取り出しが終わるまで、そのまま待ってください。" -ForegroundColor Green
exit 0
