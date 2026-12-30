#requires -Version 7.6
param([switch]$Setup,[switch]$Test,[string]$LinkSource=$PSScriptRoot,[string]$LinkStage)
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
& .\src\Native\Build.ps1
foreach($project in 'src\TideDock.csproj','src\Settings\TideDock.Settings.csproj'){
    $dest=if($project -match 'Settings'){'app\Settings'}else{'app'}
    dotnet publish $project -c Release -r win-x64 --self-contained true -p:DebugType=None -o $dest
    if($LASTEXITCODE){throw "Failed to build $project"}
}
dotnet publish Island\AI-Island.csproj -c Release -p:Platform=x64 -r win-x64 --self-contained true -p:DebugType=None -o app\Island
if($LASTEXITCODE){throw 'Island publish failed'}
if($Test){
    foreach($script in Get-ChildItem .\qa\Test-*.ps1 -Exclude Test-Frost260.ps1,Test-SettingsIcon.ps1,Test-WorkBuddyLocal.ps1){
        pwsh -NoProfile -STA -File $script.FullName
        if($LASTEXITCODE){throw $script.Name}
    }
}
if($Setup){
    $version=(Get-Content -Raw -LiteralPath "$PSScriptRoot\VERSION").Trim()
    if($version -notmatch '^(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})$'){
        throw "Expected a three-part release version: $version"
    }
    foreach($binary in 'TideDock.exe','TideDock.Panels.dll','Island\AI-Island.exe','Settings\TideDock.Settings.exe'){
        if((Get-Item -LiteralPath "$PSScriptRoot\app\$binary").VersionInfo.FileVersion -ne "$version.0"){
            throw "Version mismatch: $binary"
        }
    }
    # A release for another machine must include a clean relay and its pinned
    # connector. Never use a running user's profile or a legacy prebuilt app.
    $linkRoot=(Resolve-Path -LiteralPath $LinkSource).Path
    $packageDir=Join-Path $linkRoot 'TideWorker\Packaging'
    if(!$LinkStage){$LinkStage=Join-Path ([IO.Path]::GetTempPath()) ('TideLink-'+[guid]::NewGuid().ToString('N'))}
    & "$packageDir\Stage-TideLink.ps1" -Destination $LinkStage -SourceRoot $linkRoot -DesktopSource $PSScriptRoot
    $stagePath=(Resolve-Path -LiteralPath $LinkStage).Path
    & "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" "/DTideLinkPackaging=$packageDir" "/DTideLinkStage=$stagePath" "$PSScriptRoot\TideDock.iss"
    if($LASTEXITCODE){throw 'ISCC failed'}
    $installer=Get-Item -LiteralPath "$PSScriptRoot\release\TideDesktop-Setup-$version-win-x64.exe"
    # Inno pads the display version with spaces in the setup resource.
    if($installer.VersionInfo.FileVersion.Trim() -ne "$version.0"){throw 'Installer version mismatch'}
    $digest=(Get-FileHash -LiteralPath $installer.FullName -Algorithm SHA256).Hash
    "$digest  $($installer.Name)" | Set-Content -LiteralPath "$($installer.FullName).sha256" -Encoding ascii
}
