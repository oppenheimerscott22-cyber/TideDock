#requires -Version 7.2
# Build only from reviewed source. Never copy the user's TideWake app/state directory.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Destination,
    [string]$SourceRoot = (Join-Path $PSScriptRoot '..\..'),
    [string]$CloudflaredPath,
    [string]$LicenseDirectory,
    [string]$DesktopSource
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if(!$IsWindows -or ![Environment]::Is64BitProcess){throw 'Build with 64-bit PowerShell on Windows'}
$pin='6957105ACAF646BD45A85F651057BDE93738A7124DC41D6324F8ABFE530A7264'
function PlainPath([string]$Path,[switch]$Folder) {
    $item=Get-Item -LiteralPath $Path -Force
    if($item.PSIsContainer -ne $Folder.IsPresent -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){
        throw "Expected a plain local path: $Path"
    }
    return $item.FullName
}
function Digest([string]$Path){ (Get-FileHash -LiteralPath (PlainPath $Path) -Algorithm SHA256).Hash }
function Mk([string]$Path){
    if(Test-Path -LiteralPath $Path){throw "Use a fresh staging directory: $Path"}
    [void](New-Item -Path $Path -ItemType Directory -ErrorAction Stop)
}
$repo=PlainPath $SourceRoot -Folder
$wake=PlainPath "$repo\TideWake" -Folder
$view=PlainPath "$wake\WindowView" -Folder
if(!$CloudflaredPath){$CloudflaredPath="$repo\LinkRelease\stage\TideLink\cloudflared.exe"}
if(!$LicenseDirectory){$LicenseDirectory="$repo\LinkRelease\source\licenses"}
$licenses=PlainPath $LicenseDirectory -Folder
if((Digest $CloudflaredPath) -ne $pin){throw 'cloudflared must be the pinned win-x64 2026.12.2 executable'}
if(!(Select-String -LiteralPath "$wake\NamedLink.cs" -SimpleMatch -Quiet -Pattern $pin)){throw 'NamedLink pin mismatch'}
if($DesktopSource){
    foreach($n in 'FixedLink.cs','NamedLink.cs'){
        $server=[IO.File]::ReadAllText((PlainPath "$wake\$n")).Replace("`r",'').TrimEnd()
        $ui=[IO.File]::ReadAllText((PlainPath "$DesktopSource\src\Settings\$n")).Replace("`r",'').TrimEnd()
        if($server -cne $ui){throw "Desktop and TideWake source differ: $n"}
    }
}
$notices=@{
    'Apache-2.0.txt'='CFC7749B96F63BD31C3C42B5C471BF756814053E847C10F3EB003417BC523D30'
    'cloudflared-LICENSE.txt'='58D1E17FFE5109A7AE296CAAFCADFDBE6A7D176F0BC4AB01E12A689B0499D8BD'
    'TideLink-MIT.txt'='E9D0C8642E8401500CE58EFACB456CB09A373C57CED0063D52279680874BE6DD'
}
foreach($n in $notices.Keys){if((Digest "$licenses\$n") -ne $notices[$n]){throw "Unexpected license text: $n"}}
$base=[IO.Path]::GetFullPath($Destination,$PWD.Path)
if($base -notmatch '^[a-zA-Z]:\\' -or $base -match '[#{}";\r\n]'){throw 'Use a simple absolute local path'}
[void](PlainPath (Split-Path -Parent $base) -Folder)
Mk $base
$src="$base\work\TideWake"
$pub="$base\work\publish"
$payload="$base\payload"
$app="$payload\app"
foreach($path in "$base\work",$src,"$src\WindowView",$pub,$payload,$app,"$payload\licenses"){Mk $path}
foreach($f in Get-ChildItem -LiteralPath $wake -File -Filter '*.cs'){
    Copy-Item -LiteralPath (PlainPath $f.FullName) -Destination $src
}
Copy-Item -LiteralPath (PlainPath "$wake\TideWake.csproj") -Destination $src
foreach($n in 'Window.cs','NativePanel.cs','WindowTrust.cs','TideMaterial.cs','BuddyPanel.cs'){
    Copy-Item -LiteralPath (PlainPath "$view\$n") -Destination "$src\WindowView"
}
# No broad content glob in the work tree, and no development output, user secrets or .pdb paths.
$build=@('publish',"$src\TideWake.csproj",'-c','Release','-r','win-x64','--self-contained','true','-o',$pub,
         '-p:DebugType=None','-p:DebugSymbols=false','-p:NuGetAudit=false','-p:EnableDefaultContentItems=false',
         '-p:ImportDirectoryBuildProps=false','-p:ImportDirectoryBuildTargets=false',
         '-p:PublishProfile=','-p:UseAppHost=true','-p:UseSharedCompilation=false','--nologo','--verbosity:quiet')
& dotnet @build
if($LASTEXITCODE){throw 'TideWake publish failed'}
$files=@('TideWake.exe','TideWindow.exe','TideBuddyPanel.exe','TideWake.runtimeconfig.json','TideWake.deps.json')
foreach($n in 'TideWake.dll','coreclr.dll','hostfxr.dll','hostpolicy.dll','Microsoft.AspNetCore.dll'){
    [void](PlainPath "$pub\$n")
}
$runtime=(Get-Content -LiteralPath "$pub\TideWake.runtimeconfig.json" -Raw|ConvertFrom-Json).runtimeOptions
if($runtime.tfm -ne 'net10.0'){throw 'Expected a .NET 10 self-contained publish'}
$cache=if($env:NUGET_PACKAGES){$env:NUGET_PACKAGES}else{Join-Path $HOME '.nuget\packages'}
foreach($id in 'Microsoft.NETCore.App','Microsoft.AspNetCore.App'){
    $fx=@($runtime.includedFrameworks|Where-Object name -eq $id)
    if($fx.Count -ne 1 -or $fx[0].version -notmatch '^10\.\d+\.\d+$'){throw "Missing self-contained framework: $id"}
    $pack=Join-Path $cache ($id.ToLowerInvariant()+'.runtime.win-x64\'+$fx[0].version)
    foreach($l in 'LICENSE.TXT','THIRD-PARTY-NOTICES.TXT'){
        Copy-Item -LiteralPath (PlainPath "$pack\$l") -Destination "$payload\licenses\$id-$l"
    }
}
foreach($n in $notices.Keys){ Copy-Item -LiteralPath "$licenses\$n" -Destination "$payload\licenses" }
foreach($f in Get-ChildItem -LiteralPath $pub -File -Filter '*.dll'){
    if($f.Name -notmatch '^[a-z0-9._-]+\.dll$'){throw 'Unexpected runtime name'}
    $files+=$f.Name
}
if(Test-Path -LiteralPath "$pub\createdump.exe"){$files+='createdump.exe'}
if(Test-Path -LiteralPath "$pub\TideWake.staticwebassets.endpoints.json"){
    $assets=Get-Content -LiteralPath "$pub\TideWake.staticwebassets.endpoints.json" -Raw | ConvertFrom-Json
    if($assets.Endpoints.Count -ne 0){throw 'Unexpected web assets in service publish'}
    $files+='TideWake.staticwebassets.endpoints.json'
}
foreach($n in $files){Copy-Item -LiteralPath (PlainPath "$pub\$n") -Destination $app}
Copy-Item -LiteralPath (PlainPath "$wake\Start-TideWake.ps1") -Destination $payload
Copy-Item -LiteralPath $CloudflaredPath -Destination "$payload\cloudflared.exe"
if((Digest "$payload\cloudflared.exe") -ne $pin){throw 'Staged connector mismatch'}
[IO.File]::WriteAllText("$app\TideLink.integrated",'TideDock-TideWake-v1',[Text.Encoding]::ASCII)
# Ship a first-use assistant, not a configured connector or a user profile.
$builder=PlainPath "$repo\TideAgyConnector\Build-Setup.ps1"
& $builder -Destination "$payload\AgySetup"
$entries=[Collections.Generic.List[string]]::new()
$manifest=[Collections.Generic.List[string]]::new()
foreach($part in 'app','licenses','AgySetup',''){
    $dir=Join-Path $payload $part
    $dest=switch($part){'app'{'{localappdata}\TideWake\app'} 'licenses'{'{app}\Notices\TideLink'} 'AgySetup'{'{app}\TideLink\AgySetup'} default{'{localappdata}\TideWake'}}
    foreach($file in Get-ChildItem -LiteralPath $dir -File |Sort-Object Name){
        $rel=[IO.Path]::GetRelativePath($payload,$file.FullName)
        if($rel -notmatch '^(?:(?:licenses|app|AgySetup)\\)?[0-9a-z._-]+$'){throw 'Unexpected payload entry'}
        $hash=Digest $file.FullName
        $manifest.Add("$hash  $rel")
        $entries.Add(('#if LowerCase(GetSHA256OfFile(AddBackslash(TideLinkStage) + "payload\{0}")) != "{1}"' -f $rel,$hash.ToLowerInvariant()))
        $entries.Add('  #error TideLink payload changed. Restage before compiling.')
        $entries.Add('#endif')
        $entries.Add('Source: "{#TideLinkStage}\payload\'+$rel+'"; DestDir: "'+$dest+'"; Flags: ignoreversion; Check: TideLinkCanInstall')
    }
}
# Generate a closed set of sources for ISCC. No file added later can enter via a wildcard.
[IO.File]::WriteAllLines("$base\SHA256SUMS.txt",$manifest,[Text.Encoding]::ASCII)
[IO.File]::WriteAllLines("$base\TideLink.Files.iss",$entries,[Text.Encoding]::ASCII)
[pscustomobject]@{Stage=$base;Files=$manifest.Count;SizeMiB=[math]::Round((Get-ChildItem -LiteralPath $payload -File -Recurse|Measure-Object Length -Sum).Sum/1MB,1)}
