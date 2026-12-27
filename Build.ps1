#requires -Version 7.6
param([switch]$Setup,[switch]$Test)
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
    foreach($script in Get-ChildItem .\qa\Test-*.ps1 -Exclude Test-Frost260.ps1,Test-SettingsIcon.ps1){
        pwsh -NoProfile -STA -File $script.FullName
        if($LASTEXITCODE){throw $script.Name}
    }
}
if($Setup){
    & "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" "$PSScriptRoot\TideDock.iss"
    if($LASTEXITCODE){throw 'ISCC failed'}
}
