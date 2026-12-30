$ErrorActionPreference='Stop'
$dir=Join-Path $env:LOCALAPPDATA 'TideWake\app'
$exe=Join-Path $dir 'TideWake.exe'
function IsTideRunning {
    foreach($p in (Get-Process TideWake -ErrorAction SilentlyContinue)){
        try{if(!$p.HasExited -and $p.Path -eq $exe){return $true}}catch{}finally{$p.Dispose()}
    }
    return $false
}
function AppLocation([string]$name){
    # Store apps may not have registered yet at Windows sign-in. Their absence
    # must not disable the phone connection or unrelated agent integrations.
    try{
        $p=Get-AppxPackage -Name $name -ErrorAction Stop | Select-Object -First 1
        if($p -and $p.InstallLocation){return $p.InstallLocation}
    }catch{}
    return $null
}
if(IsTideRunning){return}
if(!(Test-Path -LiteralPath $exe -PathType Leaf)){throw 'TideWake is not installed'}
$env:TIDE_CLAUDE_ROOT=AppLocation 'Claude'
$env:TIDE_CODEX_ROOT=AppLocation 'OpenAI.Codex'
# A settings click and a login launch can overlap. Only one launcher may start
# the current user's installed server. No scheduled task or startup entry here.
$lockFile=Join-Path (Split-Path $dir) 'service.starting'
$guard=$null
for($i=0;$i -lt 20;$i++){
    try{$guard=[IO.File]::Open($lockFile,'OpenOrCreate','ReadWrite','None');break}
    catch [IO.IOException]{if(IsTideRunning){return};Start-Sleep -Milliseconds 100}
}
if(!$guard){throw 'TideWake is already starting'}
try{
    if(!(IsTideRunning)){
        $p=Start-Process -FilePath $exe -WorkingDirectory $dir -WindowStyle Hidden -PassThru
        $p.Dispose()
    }
}finally{
    $guard.Dispose()
}
