#requires -version 7.6
param(
    [switch]$Preview,
    [string]$IdentityName,
    [string]$Publisher,
    [string]$PublisherDisplayName,
    [string]$DisplayName='潮汐桌面'
)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
Set-Location $root
if(!$Preview -and (!$IdentityName -or $Publisher -notlike 'CN=*' -or !$PublisherDisplayName -or $IdentityName -match 'PreviewOnly')){throw 'Supply the exact Partner Center identity, Publisher and PublisherDisplayName or use -Preview.'}
$sdk=(Get-ChildItem 'C:\Program Files (x86)\Windows Kits\10\bin\*\x64\makeappx.exe'|Sort-Object FullName|Select-Object -Last 1).FullName
if(!$sdk){throw 'Install Windows SDK with MakeAppx'}
$dir=Join-Path $root ('release\store-'+[guid]::NewGuid().ToString('N'))
$stage="$dir\layout"
$app="$stage\app"
New-Item -Type Directory -Path "$stage\Assets","$stage\Notices",$app | Out-Null
& .\src\Native\Build.ps1
foreach($part in @('src\TideDock.csproj','src\Settings\TideDock.Settings.csproj','Island\AI-Island.csproj')){
    $dest=if($part -like '*Settings*'){"$app\Settings"}elseif($part -like 'Island*'){"$app\Island"}else{$app}
    $opts=if($part -like 'Island*'){'-p:Platform=x64'}else{'-p:TideStore=true'}
    dotnet publish $part -c Release -r win-x64 --self-contained true -p:DebugType=None $opts -o $dest
    if($LASTEXITCODE){throw $part}
}
if(Get-ChildItem $app -File -Recurse -Include *.xlsx,*.log,*.pdb,config.json,settings.json,*.jsonl,*.flac,*.mp4){throw 'Unexpected user or debug data'}
foreach($f in 'TideGlass.dll','TideGuard.exe','Island\AI-Island.exe','Island\coreclr.dll','Settings\coreclr.dll','Settings\TideDock.Settings.exe','TideDock.exe','TideDock.Panels.dll','coreclr.dll'){
    if(!(Test-Path "$app\$f")){throw "Missing $f"}
}
Copy-Item LICENSE,README.md,ExcelDataReader-LICENSE.txt "$stage\Notices"
foreach($line in Get-Content TideDock.iss){
    if($line -match '^Source: "\{#Cache\}([^"]+)"; DestDir: "\{app\}\\Notices"; DestName: "([^"]+)"'){
        Copy-Item "$HOME\.nuget\packages\$($Matches[1])" "$stage\Notices\$($Matches[2])"
    }
}
# Generate the required deployment sizes from the project's existing application logo.
Add-Type -AssemblyName PresentationCore,WindowsBase
foreach($size in 44,50,150){
    $name=if($size -eq 50){'StoreLogo'}else{"Square$($size)x$($size)Logo"}
    $bitmap=[Windows.Media.Imaging.BitmapImage]::new()
    $bitmap.BeginInit();$bitmap.DecodePixelWidth=$size;$bitmap.UriSource=[uri]"$app\TideDock.png";$bitmap.EndInit()
    $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $out=[IO.File]::Create("$stage\Assets\$name.png")
    try{$encoder.Save($out)}finally{$out.Dispose()}
}
[xml]$xml=Get-Content -Raw Store\AppxManifest.xml
if(!$Preview){
    $xml.Package.Identity.SetAttribute('Name',$IdentityName)
    $xml.Package.Identity.SetAttribute('Publisher',$Publisher)
    $xml.Package.Properties.PublisherDisplayName=$PublisherDisplayName
    $xml.Package.Properties.DisplayName=$DisplayName
    $xml.Package.Applications.Application.VisualElements.SetAttribute('DisplayName',$DisplayName)
    $xml.Package.Applications.Application.Extensions.Extension.StartupTask.SetAttribute('DisplayName',$DisplayName)
}
$xml.Save("$stage\AppxManifest.xml")
$tag=if($Preview){'PREVIEW-DO-NOT-SUBMIT'}else{'Store'}
$msix="$dir\TideDesktop-$tag-x64.msix"
& $sdk pack /d $stage /p $msix /o *> "$dir\pack.log"
if($LASTEXITCODE){Get-Content "$dir\pack.log" -Tail 15;throw 'MakeAppx failed'}
& $sdk unpack /p $msix /d "$dir\verify" /o *> "$dir\unpack.log"
if($LASTEXITCODE){throw 'Unpack failed'}
foreach($file in (Get-ChildItem "$stage\app" -Recurse -File)){
    $rel=[IO.Path]::GetRelativePath($stage,$file.FullName)
    if((Get-FileHash $file.FullName).Hash -ne (Get-FileHash "$dir\verify\$rel").Hash){throw "Hash mismatch: $rel"}
}
"Validated package payload: $msix"
Get-FileHash $msix | Format-List
