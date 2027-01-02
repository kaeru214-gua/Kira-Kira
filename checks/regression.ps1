#requires -Version 7
param([Parameter(Mandatory)][string]$Output)
$ErrorActionPreference = 'Stop'
$dir = (Resolve-Path -LiteralPath $Output).Path
$bin = Join-Path $dir 'kirakira.WPF.exe'
if (!(Test-Path -LiteralPath $bin)) {throw "Missing $bin"}
$work = Join-Path ([IO.Path]::GetTempPath()) ("kira-check-"+[guid]::NewGuid().ToString("N"))
[void][IO.Directory]::CreateDirectory($work)
$compiler = Get-Item 'C:\Program Files\Microsoft Visual Studio\*\*\MSBuild\Current\Bin\Roslyn\csc.exe' | Select-Object -Last 1
if (!$compiler) {throw "Roslyn not found"}
$target = Join-Path $work 'Checks.exe'
try {
    & $compiler.FullName /nologo /target:exe "/out:$target" "$PSScriptRoot\Regression.cs"
    if ($LASTEXITCODE) {throw "Compile failed"}
    $ffmpeg=Join-Path $dir 'lib\shana\ShanaEncoder.sha'
    if (!(Test-Path -LiteralPath $ffmpeg)) {throw "Missing FFmpeg"}
    $tools=Join-Path $work 'lib\shana'
    [void][IO.Directory]::CreateDirectory($tools)
    Copy-Item -LiteralPath $ffmpeg,(Join-Path $dir 'lib\shana\libfdk-aac-2.dll') -Destination $tools
    foreach($name in @('a','b')){
        $extra=if($name -eq 'a'){'-f lavfi -i anoisesrc=d=2:r=48000:a=0.03'}else{''}
        $size=if($name -eq 'a'){'320x180'}else{'180x320'}
        $cmd="-nostdin -v error -f lavfi -i testsrc2=size=$($size):r=25:d=2 $extra -c:v libx264 -threads 2 -preset ultrafast -t 2 $name.mp4"
        $info=[Diagnostics.ProcessStartInfo]::new($ffmpeg,$cmd)
        $info.WorkingDirectory=$work
        $info.UseShellExecute=$false
        $info.CreateNoWindow=$true
        $p=[Diagnostics.Process]::Start($info)
        $p.WaitForExit()
        if ($p.ExitCode) {throw "Media fixture failed"}
    }
    $info.Arguments='-nostdin -v error -i a.mp4 -an -c:v libx264 -threads 1 -crf 25 -preset ultrafast copy.mp4'
    $p=[Diagnostics.Process]::Start($info)
    $p.WaitForExit()
    if($p.ExitCode){throw 'Cannot reencode sample'}
    $info.Arguments='-nostdin -v error -f lavfi -i color=c=black:s=320x180:r=10:d=10 -f lavfi -i anullsrc=cl=stereo:r=48000:d=10 -c:v libx264 -threads 1 -c:a aac -t 10 dark.mp4'
    $p=[Diagnostics.Process]::Start($info)
    $p.WaitForExit()
    if($p.ExitCode){throw 'Cannot create black/silent video'}
    $info.Arguments='-nostdin -v error -i dark.mp4 -i a.mp4 -map 0:v -map 1:a -c copy short-audio.mp4'
    $p=[Diagnostics.Process]::Start($info)
    $p.WaitForExit()
    if($p.ExitCode){throw 'Cannot create short audio fixture'}
    $runtime=Join-Path $env:LOCALAPPDATA 'kirakira\Models\python310-cpu-v1\python.exe'
    if((Test-Path $runtime) -and (Test-Path "$dir\lib\perform\qr_regions.py")){
        $null=New-Item -ItemType Directory -Path "$work\lib\perform"
        Copy-Item "$dir\lib\perform\qr_regions.py" -Destination "$work\lib\perform"
        & $runtime -I -B -c 'import sys,cv2,numpy as np; q=cv2.QRCodeEncoder_create().encode("local-fixture"); a=np.full((360,640),255,np.uint8); a[80:280,220:420]=cv2.resize(q,(200,200),interpolation=cv2.INTER_NEAREST); cv2.imencode(".png",a)[1].tofile(sys.argv[1])' "$work\code.png"
        if($LASTEXITCODE){throw 'QR fixture failed'}
        $info.Arguments='-nostdin -v error -loop 1 -i code.png -t 2 -threads 1 -c:v libx264 -pix_fmt yuv420p code.mp4'
        $p=[Diagnostics.Process]::Start($info)
        $p.WaitForExit()
        if($p.ExitCode){throw 'Cannot create QR video'}
    }
    $info.Arguments='-nostdin -v error -i a.mp4 -c copy -f flv test.flv'
    $p=[Diagnostics.Process]::Start($info)
    $p.WaitForExit()
    if($p.ExitCode){throw 'Cannot create FLV sample'}
    & $target $bin $work
    if ($LASTEXITCODE) {throw "Regression failed"}
} finally {
    $clean=(Resolve-Path -LiteralPath $work).Path
    if ($clean -eq $work -and (Split-Path $clean -Leaf) -match '^kira-check-[0-9a-f]{32}$') {Remove-Item -LiteralPath $clean -Force -Recurse}
}
