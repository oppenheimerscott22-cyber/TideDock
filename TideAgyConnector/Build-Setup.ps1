#requires -Version 7.2
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference='Stop'
$dest=[IO.Path]::GetFullPath($Destination)
if((Test-Path -LiteralPath $dest) -or !(Test-Path -LiteralPath (Split-Path $dest) -PathType Container)){throw 'use a new folder with an existing parent'}
$csc=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
[void][IO.Directory]::CreateDirectory($dest)
foreach($s in 'Setup.cs','WslRelay.cs','Connector.cs','install_wsl.py','bridge.py','records.py','README.md'){
    $f=Get-Item -LiteralPath (Join-Path $PSScriptRoot $s)
    if($f.PSIsContainer -or ($f.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'unexpected source file'}
    if($f.Extension -ne '.cs'){
        Copy-Item -LiteralPath $f.FullName -Destination $dest
        continue
    }
    $output=@{'Setup.cs'='TideConnect.exe';'WslRelay.cs'='TideWslRelay.exe';'Connector.cs'='TideAgyConnector.exe'}[$s]
    & $csc /nologo /target:winexe /codepage:65001 /platform:x64 /optimize+ /debug- /r:System.dll /r:System.Core.dll /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll "/out:$dest\$output" $f.FullName
    if($LASTEXITCODE -ne 0){throw "build failure: $s"}
}
