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
    & $target $bin $work
    if ($LASTEXITCODE) {throw "Regression failed"}
} finally {
    $clean=(Resolve-Path -LiteralPath $work).Path
    if ($clean -eq $work -and (Split-Path $clean -Leaf) -match '^kira-check-[0-9a-f]{32}$') {Remove-Item -LiteralPath $clean -Force -Recurse}
}
