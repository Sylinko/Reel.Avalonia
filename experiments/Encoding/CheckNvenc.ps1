# Measure completed takes, outside the encoding timer. PowerShell 7 with ffmpeg and ffprobe on PATH.
param(
    [Parameter(Mandatory)][string]$Directory,
    [Parameter(Mandatory)][string]$Source
)
$ErrorActionPreference = 'Stop'
$Directory = (Resolve-Path -LiteralPath $Directory).Path
$Source = (Resolve-Path -LiteralPath $Source).Path
$rows = @(Get-Content -LiteralPath (Join-Path $Directory 'results.json') -Raw | ConvertFrom-Json)
if (!$rows.Count) { throw 'No measured takes.' }

function Get-ColorSpace($row, $video) {
    $fields = 'stream=width,height,codec_name,pix_fmt,color_space,color_range,avg_frame_rate,time_base,nb_frames:packet=pts'
    $probe = & ffprobe -v error -of json -show_entries $fields $video
    if ($LASTEXITCODE) { throw "ffprobe failed on $video" }
    $media = ($probe -join [Environment]::NewLine) | ConvertFrom-Json
    $s = $media.streams[0]
    $is601 = $row.Backend -like '*-rgba' -and $s.color_space -eq 'bt470bg'
    if ($media.streams.Count -ne 1 -or $s.codec_name -ne 'h264' -or $s.pix_fmt -ne 'yuv420p' -or
        (!$is601 -and $s.color_space -ne 'bt709') -or $s.color_range -ne 'tv' -or
        $s.width -ne $row.Width -or $s.height -ne $row.Height -or
        $s.avg_frame_rate -ne "$($row.Fps)/1" -or $s.nb_frames -ne "$($row.Frames)" -or
        $media.packets.Count -ne $row.Frames) {
        throw "Unexpected stream or packet count in $video : $($s | ConvertTo-Json -Compress)"
    }

    # B-frames can arrive out of order. Test every display timestamp on the exact rational grid.
    $num, $den = $s.time_base.Split('/')
    $times = @($media.packets.pts | Sort-Object)
    for ($i = 0; $i -lt $row.Frames; $i++) {
        if ($null -eq $times[$i] -or $times[$i] * [long]$num * $row.Fps -ne $i * [long]$den) {
            throw "Bad PTS at frame $i in $video"
        }
    }
    return $s.color_space
}

function Get-Score([string]$line, [string]$key) {
    if ($line -notmatch " ${key}:(-?[0-9.]+|inf)\b") { throw "Missing $key in FFmpeg metric: $line" }
    if ($Matches[1] -eq 'inf') { return 'inf' }
    return [double]::Parse($Matches[1], [cultureinfo]::InvariantCulture)
}

function Measure-Take($row, $video, $matrix) {
    $w, $h, $fps, $count = [int]$row.Width, [int]$row.Height, [int]$row.Fps, [int]$row.Frames
    # NVENC can tag RGBA input as BT.470BG even when BT.709 was requested.
    # Convert the decoded samples, not just the label. Keep primaries and transfer
    # unchanged; fast mode only remaps the limited-range YCbCr matrix.
    $normalize = if ($matrix -eq 'bt470bg') {
        'colorspace=iall=bt709:ispace=bt470bg:irange=tv:all=bt709:range=tv:fast=1,'
    }
    # First reproduce Program.ReadFrames through format=rgba. Then form a common
    # limited BT.709 reference from those pixels, never from a second H.264 encode.
    $graph = "[0:v]trim=end_frame=$count,scale=${w}:${h}:force_original_aspect_ratio=decrease," +
        "pad=${w}:${h}:(ow-iw)/2:(oh-ih)/2,format=rgba,scale=out_color_matrix=bt709:out_range=tv," +
        "format=yuv420p,settb=1/$fps,setpts=N,split=2[ref1][ref2];" +
        "[1:v]${normalize}settb=1/$fps,setpts=N[encoded];" +
        '[encoded][ref1]psnr=shortest=1:repeatlast=0[p];[p][ref2]ssim=shortest=1:repeatlast=0[metrics]'
    $log = & ffmpeg -nostdin -hide_banner -nostats -v info -xerror -i $Source -i $video `
        -filter_complex $graph -map '[metrics]' -progress pipe:1 -fps_mode passthrough -f null - 2>&1
    if ($LASTEXITCODE) { throw "Quality check failed for $video : $($log | Select-Object -Last 4)" }
    $frames = ($log | Select-String '^frame=\d+$' | Select-Object -Last 1).Line
    if ($frames -ne "frame=$count") { throw "Expected $count matching frames for $video, got $frames" }
    $psnr = ($log | Select-String 'PSNR y:').Line
    $ssim = ($log | Select-String 'SSIM Y:').Line
    [pscustomobject]@{
        Backend = $row.Backend
        Round = $row.Round
        Frames = $count
        ColorSpace = $matrix
        ColorRange = 'tv'
        VideoBytes = (Get-Item -LiteralPath $video).Length
        PsnrY = Get-Score $psnr y
        PsnrU = Get-Score $psnr u
        PsnrV = Get-Score $psnr v
        PsnrAll = Get-Score $psnr average
        SsimY = Get-Score $ssim Y
        SsimU = Get-Score $ssim U
        SsimV = Get-Score $ssim V
        SsimAll = Get-Score $ssim All
    }
}

$spaces = @{}
foreach ($row in $rows) {
    $video = Join-Path $Directory "$($row.Backend)-$($row.Round).mp4"
    $matrix = Get-ColorSpace $row $video
    if ($spaces.ContainsKey($row.Backend) -and $spaces[$row.Backend] -ne $matrix) {
        throw "Color matrix changed between rounds: $video"
    }
    $spaces[$row.Backend] = $matrix
}
"Checked stream and PTS in $($rows.Count) measured videos."
$quality = foreach ($group in $rows | Group-Object Backend) {
    $row = $group.Group | Sort-Object Round | Select-Object -First 1
    Measure-Take $row (Join-Path $Directory "$($row.Backend)-$($row.Round).mp4") $spaces[$row.Backend]
}
ConvertTo-Json -InputObject @($quality) | Set-Content -LiteralPath (Join-Path $Directory 'quality.json') -Encoding utf8
$quality | Format-Table Backend, Frames, ColorSpace, ColorRange, VideoBytes, PsnrY, PsnrU, PsnrV, PsnrAll, `
    @{ Label = 'SsimY'; Expression = { '{0:F6}' -f $_.SsimY } }, `
    @{ Label = 'SsimAll'; Expression = { '{0:F6}' -f $_.SsimAll } } -AutoSize
