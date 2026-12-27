# Run after measurement, so decoding cannot affect the encoding timings.
param([Parameter(Mandatory)][string]$Directory)
$ErrorActionPreference = 'Stop'
$rows = Get-Content -LiteralPath (Join-Path $Directory 'results.json') -Raw | ConvertFrom-Json

function Median($values) {
    $sorted = @($values | Sort-Object)
    $mid = $sorted.Count -shr 1
    if ($sorted.Count % 2) { return $sorted[$mid] }
    return ($sorted[$mid - 1] + $sorted[$mid]) / 2
}

$rows | Group-Object Backend | ForEach-Object {
    $runs = $_.Group
    [pscustomobject]@{
        Backend = $_.Name
        Runs = $runs.Count
        FPS = [math]::Round((Median $runs.Throughput), 2)
        WallMs = [math]::Round((Median $runs.WallMs), 1)
        CpuMs = [math]::Round((Median $runs.CpuMs), 1)
        P95Ms = [math]::Round((Median $runs.WriteP95Ms), 2)
        FinishMs = [math]::Round((Median $runs.FinishMs), 2)
        OverBudget = Median $runs.OverBudget
        ManagedBytes = Median $runs.ManagedBytes
    }
} | Format-Table -AutoSize

foreach ($row in $rows) {
    $video = Join-Path $Directory "$($row.Backend)-$($row.Round).mp4"
    $probe = & ffprobe -v error -select_streams v:0 -of json -show_entries 'stream=width,height,codec_name,pix_fmt,color_space,color_range,avg_frame_rate,time_base,nb_frames:packet=pts' $video
    if ($LASTEXITCODE) { throw "ffprobe failed on $video" }
    $media = ($probe -join [Environment]::NewLine) | ConvertFrom-Json
    $s = $media.streams[0]
    if ($s.codec_name -ne 'h264' -or $s.pix_fmt -ne 'yuv420p' -or
        $s.color_space -ne 'bt709' -or $s.color_range -ne 'tv' -or
        $s.width -ne $row.Width -or $s.height -ne $row.Height -or
        $s.avg_frame_rate -ne "$($row.Fps)/1" -or $s.nb_frames -ne "$($row.Frames)" -or
        $media.packets.Count -ne $row.Frames) {
        throw "Unexpected stream or packet count: $video"
    }

    # B-frames are stored in decode order. Compare the sorted presentation times to the source grid.
    $num, $den = $s.time_base.Split('/')
    $times = $media.packets.pts | Sort-Object
    for ($i = 0; $i -lt $row.Frames; $i++) {
        if ($times[$i] * [long]$num * $row.Fps -ne $i * [long]$den) { throw "Bad PTS at $i in $video" }
    }
}
"Checked stream and PTS in $($rows.Count) measured videos."

# Compare all decoded YUV samples from the first full take per backend. PATH is
# a different build; report its error, but require equality for the shared runtime.
$reference = Join-Path $Directory 'autogen-1.mp4'
foreach ($backend in 'sdcb', 'cli-shared', 'cli-path') {
    $other = Join-Path $Directory "$backend-1.mp4"
    $log = & ffmpeg -nostdin -v info -xerror -i $reference -i $other -filter_complex psnr -f null - 2>&1
    if ($LASTEXITCODE) { throw "Decode error on $other" }
    $psnr = ($log | Select-String 'PSNR y:').Line
    if (!$psnr) { throw "Missing PSNR: $other" }
    "$backend vs autogen: $psnr"
    if ($backend -ne 'cli-path' -and $psnr -notmatch 'average:inf min:inf') {
        throw "Decoded pixels differ: $other"
    }
}
