param([switch]$GlassOnly,[switch]$LayoutOnly)
$ErrorActionPreference='Stop'
$vswhere=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$install=& $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if(!$install){throw 'Install the Visual Studio C++ tools and the Windows SDK first.'}
$here=$PSScriptRoot
& (Join-Path $install 'Common7\Tools\Launch-VsDevShell.ps1') -Arch amd64 -HostArch amd64 -SkipAutomaticLocation
Push-Location $here
try {
    New-Item -Type Directory -Path '.\out' -Force | Out-Null
    $options=@('/nologo','/std:c++20','/O2','/MT','/EHsc','/utf-8','/DUNICODE','/D_UNICODE','/permissive-','/guard:cf')
    if(!$GlassOnly){
        & cl @options /LD DesktopIcons.cpp /Foout\DesktopIcons.obj /Feout\TideLayout.dll user32.lib shell32.lib ole32.lib uuid.lib /link /IMPLIB:out\TideLayout.lib /guard:cf
        if($LASTEXITCODE){throw "Desktop layout build failed: $LASTEXITCODE"}
    }
    if($LayoutOnly){return}
    & cl @options /LD TideGlass.cpp /Foout\TideGlass.obj /Feout\TideGlass.dll windowsapp.lib d2d1.lib dwmapi.lib CoreMessaging.lib /link /IMPLIB:out\TideGlass.lib /guard:cf
    if($LASTEXITCODE){throw "Glass build failed: $LASTEXITCODE"}
    if(!$GlassOnly){
        & cl @options TideGuard.cpp /Foout\TideGuard.obj /Feout\TideGuard.exe user32.lib /link /SUBSYSTEM:WINDOWS /guard:cf
        if($LASTEXITCODE){throw "Guard build failed: $LASTEXITCODE"}
    }
} finally {Pop-Location}
