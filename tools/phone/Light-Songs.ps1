# 曲の音（ogg）を、スマホ用に軽く作り直す（12/26 たけらい「曲データってどうしたら小さくできる？マジで容量喰いすぎてやばい」）
#   Make-PhoneZip.ps1 が読み込んで使う。元の曲は読むだけで、変えない。長さがちがう・小さくならない曲は、元の音のまま使う
$lightKinds = @{
    normal = [pscustomobject]@{ Name = 'ふつう'; Q = 4; Skip = 160 }   # 128kbps くらい。Skip：元がこの kbps より軽い曲は作り直さない（音が悪くなるだけなので）
    light  = [pscustomobject]@{ Name = '軽め'; Q = 3; Skip = 140 }     # 112kbps くらい
    min    = [pscustomobject]@{ Name = '最軽量'; Q = 2; Skip = 120 }   # 96kbps くらい
}

if (-not ('TakeOgg' -as [type])) {
    Add-Type -TypeDefinition @'
using System; using System.IO;
public static class TakeOgg {
    // ogg（Vorbis）の { サンプリング周波数, 長さ（サンプル） }。読めないときは null
    public static long[] Info(string path) {
        using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) {
            byte[] a = Read(f, 0, 65536);
            int v = -1;
            for (int i = 0; i + 16 <= a.Length; i++) if (a[i] == 1 && a[i+1] == 'v' && a[i+2] == 'o' && a[i+3] == 'r' && a[i+4] == 'b' && a[i+5] == 'i' && a[i+6] == 's') { v = i; break; }
            if (v < 0) return null;
            int page = Last(a, v);
            if (page < 0) return null;
            uint serial = BitConverter.ToUInt32(a, page + 14);
            long rate = BitConverter.ToUInt32(a, v + 12);
            byte[] b = Read(f, Math.Max(0, f.Length - 200000), 200000);
            for (int p = Last(b, b.Length - 18); p >= 0; p = Last(b, p - 1))
                if (BitConverter.ToUInt32(b, p + 14) == serial && BitConverter.ToInt64(b, p + 6) > 0) return rate > 0 ? new long[] { rate, BitConverter.ToInt64(b, p + 6) } : null;
            return null;
        }
    }
    static int Last(byte[] b, int from) {
        for (int i = from; i >= 0; i--) if (b[i] == 'O' && b[i+1] == 'g' && b[i+2] == 'g' && b[i+3] == 'S') return i;
        return -1;
    }
    static byte[] Read(FileStream f, long at, int count) {
        f.Position = at; byte[] b = new byte[(int)Math.Min(count, f.Length - at)]; int n = 0, r;
        while (n < b.Length && (r = f.Read(b, n, b.Length - n)) > 0) n += r;
        return b;
    }
}
'@
}
function Get-OggInfo([string]$path) {
    try { $i = [TakeOgg]::Info($path) } catch { return $null }
    if ($null -eq $i) { return $null }
    $size = ([IO.FileInfo]$path).Length
    [pscustomobject]@{ Rate = $i[0]; Samples = $i[1]; Kbps = $size * 8 / ($i[1] / $i[0]) / 1000 }
}

# ----- ffmpeg（音を作り直す無料の道具） -----
function Find-Ffmpeg {
    $found = Get-Command ffmpeg -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($found) { return $found.Source }
    foreach ($base in $env:LOCALAPPDATA, $env:ProgramFiles) {
        if (-not $base) { continue }
        foreach ($sub in 'Microsoft\WinGet\Links\ffmpeg.exe', 'WinGet\Links\ffmpeg.exe') { $path = Join-Path $base $sub; if (Test-Path -LiteralPath $path) { return $path } }
    }
    if ($env:LOCALAPPDATA) {
        $path = Get-ChildItem (Join-Path $env:LOCALAPPDATA 'Microsoft\WinGet\Packages\Gyan.FFmpeg*') -Recurse -Filter ffmpeg.exe -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($path) { return $path.FullName }
    }
    return ''
}
function Get-Ffmpeg([string]$path) {
    if ($path -eq '') { $path = Find-Ffmpeg }
    if ($path -eq '') {
        Write-Host '音を軽くする道具（無料の ffmpeg）が、PC に見つかりませんでした。'
        if ((Read-Host 'winget で入れますか？（y で入れる）') -ne 'y') { return '' }
        winget install --id Gyan.FFmpeg.Essentials --exact --source winget | Out-Host
        $path = Find-Ffmpeg
        if ($path -eq '') { Write-Host '入れたけど見つかりません。この窓を閉じて、もう一度ダブルクリックしてください' -ForegroundColor Red; return '' }
    }
    if (-not ((& $path -hide_banner -encoders 2>$null) -match 'libvorbis')) { Write-Host "この ffmpeg では ogg を作れません：$path" -ForegroundColor Red; return '' }
    return $path
}

# jobs（From・To・Q・Samples・Rate）を、PC の頭の数だけ同時に作る。できて、長さが同じものだけ To に残る。作れなかった From を返す
function Invoke-Light([string]$ffmpeg, [object[]]$jobs, [string]$title) {
    $max = [Math]::Max(1, [Environment]::ProcessorCount - 2)
    $next = 0; $done = 0; $failed = @(); $watch = [Diagnostics.Stopwatch]::StartNew()
    $running = New-Object Collections.Generic.List[object]
    try {
        while ($done -lt $jobs.Count) {
            while ($running.Count -lt $max -and $next -lt $jobs.Count) {
                $j = $jobs[$next++]
                $info = New-Object Diagnostics.ProcessStartInfo
                $info.FileName = $ffmpeg; $info.UseShellExecute = $false; $info.CreateNoWindow = $true
                $info.Arguments = '-nostdin -hide_banner -v fatal -y -i "{0}" -map 0:a:0 -map_metadata -1 -c:a libvorbis -q:a {1} -threads 1 -f ogg "{2}"' -f $j.From, $j.Q, "$($j.To).part"
                $p = [Diagnostics.Process]::Start($info)
                try { $p.PriorityClass = 'BelowNormal' } catch { }   # ほかの作業のじゃまをしない（もう終わっていたら何もしない）
                $running.Add([pscustomobject]@{ Job = $j; Process = $p })
            }
            foreach ($r in @($running | Where-Object { $_.Process.HasExited })) {
                [void]$running.Remove($r); $done++
                $part = "$($r.Job.To).part"
                $made = if ($r.Process.ExitCode -eq 0) { Get-OggInfo $part } else { $null }
                $r.Process.Dispose()
                # 長さが 1/100 秒でもちがったら使わない（譜面とずれるかもしれないので）
                if ($null -ne $made -and $made.Rate -eq $r.Job.Rate -and [Math]::Abs($made.Samples - $r.Job.Samples) -lt $made.Rate / 100) { Move-Item -LiteralPath $part -Destination $r.Job.To -Force }
                else { $failed += $r.Job.From; if (Test-Path -LiteralPath $part) { Remove-Item -LiteralPath $part -Force } }
                $left = $watch.Elapsed.TotalSeconds / $done * ($jobs.Count - $done)
                Write-Progress -Activity $title -Status "$done / $($jobs.Count) 曲" -PercentComplete ($done * 100 / $jobs.Count) -SecondsRemaining $left
            }
            Start-Sleep -Milliseconds 30
        }
    }
    finally {
        foreach ($r in $running) { try { $r.Process.Kill() } catch { } }   # Ctrl+C で抜けたとき
        Write-Progress -Activity $title -Completed
    }
    return , $failed
}

function Get-LightKey([string]$entry, $file, [int]$q) {
    $sha = [Security.Cryptography.SHA1]::Create()
    try { [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes("$entry|$($file.Length)|$($file.LastWriteTimeUtc.Ticks)|q$q"))).Replace('-', '') } finally { $sha.Dispose() }
}

# 1つのジャンルの曲を軽くする。返すもの：元のファイルの場所 → 軽い音 { Path, Key }（元のまま使う曲は入らない）
#   前に作った zip が残っていれば、同じ曲はそこから取り出して使う（作り直さない）。途中でやめても、できた分は work に残っていて、次は続きから
function Get-LightSongs($item, [string]$kind, [string]$ffmpeg, [string]$zipFolder, [string]$work) {
    $q = $lightKinds[$kind].Q; $map = @{}; $jobs = @(); $kept = 0; $reused = 0
    New-Item -ItemType Directory -Force -Path $work | Out-Null
    $have = @{}   # 前の zip にある軽い音：Key → { zip, 中の名前 }
    foreach ($list in @(Get-ChildItem -LiteralPath $zipFolder -File | Where-Object { $_.Name -like '*.light.txt' -and $_.Name.StartsWith($item.Name) })) {
        $zipPath = $list.FullName.Substring(0, $list.FullName.Length - '.light.txt'.Length) + '.zip'
        if (-not (Test-Path -LiteralPath $zipPath)) { continue }
        foreach ($line in [IO.File]::ReadAllLines($list.FullName)) { $c = $line.Split("`t"); if ($c.Count -eq 2) { $have[$c[0]] = @($zipPath, $c[1]) } }
    }
    $open = @{}; $n = 0
    try {
        foreach ($file in $item.Files) {
            $n++; if ($n % 50 -eq 0) { Write-Progress -Activity "$($item.Name)：音を調べています" -Status "$n / $($item.Files.Count)" -PercentComplete ($n * 100 / $item.Files.Count) }
            if ($file.Extension -ne '.ogg') { continue }
            $key = Get-LightKey ($item.Name + $file.FullName.Substring($item.Root.Length)) $file $q
            $to = Join-Path $work "$key.ogg"
            if (-not (Test-Path -LiteralPath $to) -and $have.ContainsKey($key)) {
                $zipPath, $name = $have[$key]
                try {
                    if (-not $open.ContainsKey($zipPath)) { $open[$zipPath] = [IO.Compression.ZipFile]::OpenRead($zipPath) }
                    $entry = $open[$zipPath].GetEntry($name)
                    if ($entry) { [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, "$to.part", $true); Move-Item -LiteralPath "$to.part" -Destination $to -Force }
                } catch { }   # 前の zip がこわれていたら、作り直すだけ
            }
            if (Test-Path -LiteralPath $to) { $reused++; $map[$file.FullName] = [pscustomobject]@{ Path = $to; Key = $key }; continue }
            $info = Get-OggInfo $file.FullName
            if ($null -eq $info -or $info.Kbps -lt $lightKinds[$kind].Skip) { $kept++; continue }
            $jobs += [pscustomobject]@{ From = $file.FullName; To = $to; Key = $key; Q = $q; Rate = $info.Rate; Samples = $info.Samples; Size = $file.Length; Time = $file.LastWriteTimeUtc }
        }
    }
    finally { foreach ($z in $open.Values) { $z.Dispose() }; Write-Progress -Activity "$($item.Name)：音を調べています" -Completed }
    $failed = @()
    if ($jobs.Count -gt 0) {
        Write-Host "$($item.Name)：$($jobs.Count) 曲を軽くしています…"
        $failed = Invoke-Light $ffmpeg $jobs "$($item.Name) を軽くしています"
        foreach ($j in $jobs) {
            if (-not (Test-Path -LiteralPath $j.To)) { continue }
            if (([IO.FileInfo]$j.To).Length -ge $j.Size * 0.9) { Remove-Item -LiteralPath $j.To -Force; $kept++; continue }
            [IO.File]::SetLastWriteTimeUtc($j.To, $j.Time)
            $map[$j.From] = [pscustomobject]@{ Path = $j.To; Key = $j.Key }
        }
    }
    Write-Host "  軽くした $($map.Count) 曲（うち前に作った分 $reused 曲）／もともと軽いのでそのまま $kept 曲"
    if ($failed.Count -gt 0) { Write-Host "  うまく作れなくて、元の音のまま入れる $($failed.Count) 曲：" -ForegroundColor Yellow; $failed | Select-Object -First 10 | ForEach-Object { Write-Host "    $_" } }
    return $map
}

# 音の重い順に3曲選んで、元の音と3つの音質を並べる（元の曲とは別のフォルダ）
function New-Samples([object[]]$items, [string]$ffmpeg, [string]$folder) {
    Write-Host '聴き比べ用の曲を選んでいます…'
    $songs = @($items | ForEach-Object { $_.Files } | Where-Object Extension -eq '.ogg' | Sort-Object Length -Descending | Select-Object -First 60 |
        ForEach-Object { $i = Get-OggInfo $_.FullName; if ($i) { [pscustomobject]@{ File = $_; Info = $i } } } | Sort-Object { $_.Info.Kbps } -Descending | Select-Object -First 3)
    if ($songs.Count -eq 0) { Write-Host '聴き比べできる曲がありませんでした'; return }
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    $jobs = @(); $n = 0
    foreach ($s in $songs) {
        $n++; $name = [IO.Path]::GetFileNameWithoutExtension($s.File.Name)
        Copy-Item -LiteralPath $s.File.FullName -Destination (Join-Path $folder "$n $name (0 元の音).ogg") -Force
        $m = 0
        foreach ($k in 'normal', 'light', 'min') { $m++; $jobs += [pscustomobject]@{ From = $s.File.FullName; To = (Join-Path $folder "$n $name ($m $($lightKinds[$k].Name)).ogg"); Q = $lightKinds[$k].Q; Rate = $s.Info.Rate; Samples = $s.Info.Samples } }
    }
    [void](Invoke-Light $ffmpeg $jobs '聴き比べ用の曲を作っています')
    Write-Host "できた：$folder" -ForegroundColor Green
    Get-ChildItem -LiteralPath $folder -Filter *.ogg | Sort-Object Name | ForEach-Object { Write-Host ('  {0}　{1:N1} MB' -f $_.BaseName, ($_.Length / 1MB)) }
    if ($env:TAKE_NO_SHOW -ne '1') { Invoke-Item -LiteralPath $folder }
}
