#requires -Version 7
[CmdletBinding()]
param([switch]$AfterPackage,[switch]$CreateManifest)
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot -Parent
$out=Join-Path $repo 'artifacts\public'
$props=[xml](Get-Content (Join-Path $repo 'Directory.Build.props') -Raw)
$v=$props.SelectSingleNode('//Version').InnerText
if($v -notmatch '^\d+\.\d+\.\d+$'){throw 'Invalid release version'}
foreach($item in @(
    @('make_installer.iss',"#define MyAppVersion ""$v"""),
    @('kirakira.WPF\Services\AnnouncementContent.cs',"const string Version = ""$v"""),
    @('kirakira.Flv\kirakiraVersion.cs',"FullSemVer = ""$v"""),
    @('kirakira.WPF\Properties\AssemblyInfo.cs',"AssemblyVersion(""$v.0"")"),
    @('RELEASE_CN.md',"# $v ")
)){
    if(!(Get-Content -LiteralPath (Join-Path $repo $item[0]) -Raw).Contains($item[1])){throw "Version mismatch $($item[0])"}
}
$exe=Get-Item -LiteralPath "$out\kirakira.WPF.exe"
if($exe.VersionInfo.FileVersion -ne "$v.0"){throw 'Wrong application version'}
if((Get-FileHash "$out\lib\record-runtime.zip").Hash -ne 'B280F2D2727A3361E6D30B3A86DDEF17F2422196F0EC455FE1EFC03A6552E0D1'){throw 'Unexpected runtime'}
$allowedExe=@('kirakira.WPF.exe','Assets\NodeRuntime\node.exe','lib\chromaprint\fpcalc.exe','lib\Story\llama-completion.exe','lib\Story\llama-server.exe','lib\whisper\whisper-cli.exe')
foreach($file in Get-ChildItem -LiteralPath $out -Recurse -Force){
    $name=[IO.Path]::GetRelativePath($out,$file.FullName)
    if(($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
       $name -match '(?i)(^|[\\/])(\.exclude-from-release|cookies?|\.env|\.git|logs?|creators|session-history|CoverTemplates|drafts)([\\/\.]|$)|(?:\.WebView2|[\\/]speakers)([\\/]|$)' -or
       $file.Extension -in '.npz','.mp4','.flv','.mov','.wav','.lrc','.kkmix','.kkclip','.bak','.partial','.log','.key','.pfx' -or
       ($file.Extension -eq '.exe' -and $name -notin $allowedExe) -or
       ($file.Extension -eq '.json' -and $name -notmatch '^(kirakira\.(Flv|ToolBox)\.deps\.json|libvlc\\win-x(64|86)\\lua\\http\\requests\\(browse|playlist|status)\.json)$') -or
       ($file.Extension -eq '.db' -and $name -notlike 'lib\perform\reading_deps\pykakasi\data\*.db') -or
       ($file.Extension -eq '.ass' -and $name -ne 'Assets\SongStyles\Default.ass')){
        throw "Unexpected public payload $name"
    }
}
foreach($path in @('Assets\SongStyles\Default.ass','lib\perform\qr_regions.py','lib\perform\portrait.py','lib\perform\speakers.py')){
    if((Get-FileHash "$out\$path").Hash -ne (Get-FileHash "$repo\kirakira.WPF\$path").Hash){throw "Outdated payload $path"}
}
if($AfterPackage){
    $setup=Get-Item -LiteralPath "$repo\dist\kirakira-Setup-$v.exe"
    if($setup.Length -lt 1MB -or $setup.LastWriteTimeUtc -lt $exe.LastWriteTimeUtc){throw 'Missing or stale setup'}
    $hash='sha256:'+(Get-FileHash $setup.FullName).Hash.ToLowerInvariant()
    $manifest="$repo\dist\update.json"
    if($CreateManifest){
        $src=Get-Content "$repo\kirakira.WPF\Services\AnnouncementContent.cs" -Raw
        $title=[regex]::Match($src,'const string Headline = "([^"]+)"').Groups[1].Value
        if(!$title){throw 'Missing release headline'}
        @{version=$v;digest=$hash;notes=$title}|ConvertTo-Json|Set-Content -LiteralPath $manifest -Encoding utf8NoBOM
    }
    $info=Get-Content -LiteralPath $manifest -Raw|ConvertFrom-Json
    if($info.version -ne $v -or $info.digest -cne $hash -or !$info.notes){throw 'Manifest mismatch'}
    Write-Output "$($setup.Name) $($setup.Length) $hash"
}
Write-Output "Public release check passed $v"
