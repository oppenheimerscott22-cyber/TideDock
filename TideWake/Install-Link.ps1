$ErrorActionPreference='Stop'
if(![Environment]::Is64BitOperatingSystem -or $env:PROCESSOR_ARCHITECTURE -ne 'AMD64'){throw 'Windows x64 required'}
$root=Join-Path $env:LOCALAPPDATA TideWake
$app=Join-Path $root app
foreach($p in $root,$app){
    if(Test-Path -LiteralPath $p){
        if((Get-Item -LiteralPath $p).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected link'}
    }else{New-Item -ItemType Directory -Path $p|Out-Null}
}
if(Get-Process TideWake -ErrorAction SilentlyContinue){throw 'Exit TideWake before updating'}
$bin=Join-Path $PSScriptRoot cloudflared.exe
if((Get-FileHash $bin).Hash -ne '6957105ACAF646BD45A85F651057BDE93738A7124DC41D6324F8ABFE530A7264'){throw 'Tunnel binary mismatch'}
Copy-Item "$PSScriptRoot\app\*" $app -Recurse -Force
Copy-Item "$PSScriptRoot\Start-TideWake.ps1" $root -Force
Copy-Item $bin $root -Force
Write-Host 'Installed for this Windows user. In TideDock choose Long-term pairing and Restore service, then scan the QR once.'
