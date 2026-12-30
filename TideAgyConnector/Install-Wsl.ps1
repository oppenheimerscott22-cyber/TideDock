#requires -Version 7.0
# -CheckOnly never compiles or installs. Installation does not enable the
# connector unless explicitly requested. Only the distro's default user is used.
[CmdletBinding(DefaultParameterSetName='Install', PositionalBinding=$false)]
param(
    [string]$Distro,
    [Parameter(ParameterSetName='Check')][switch]$CheckOnly,
    [Parameter(ParameterSetName='Install')][switch]$Enable
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# Validate the entire local path, including ancestors of absent destinations.
# File.GetAttributes distinguishes missing paths from access failures.
function Test-PlainPath([string]$Path, [switch]$File) {
    if ($Path -notmatch '^[A-Za-z]:\\' -or $Path.Substring(3) -match '[\x00-\x1f<>:"|?*]' -or
        [IO.Path]::GetFullPath($Path) -cne $Path) { throw 'path' }
    $current = $Path.Substring(0,3)
    $parts = $Path.Substring(3).Split('\')
    $exists = $true
    for ($i=0; $i -lt $parts.Length; $i++) {
        $part = $parts[$i]
        if (!$part -or $part -match '[ .]$') { throw 'component' }
        $current = [IO.Path]::Combine($current,$part)
        if (!$exists) { continue }
        try { $attributes = [IO.File]::GetAttributes($current) }
        catch [IO.FileNotFoundException], [IO.DirectoryNotFoundException] { $exists=$false; continue }
        $directory = [bool]($attributes -band [IO.FileAttributes]::Directory)
        $expectedDirectory = !$File -or $i -lt ($parts.Length-1)
        if (($attributes -band [IO.FileAttributes]::ReparsePoint) -or
            $directory -ne $expectedDirectory) { throw 'unexpected link or type' }
    }
    return $exists
}

# Do not relay compiler diagnostics, WSL proxy warnings, usernames or paths.
# Redirect both streams concurrently; pass each argument without a shell.
function Invoke-Tool([string]$Program,[string[]]$Arguments,[switch]$Capture) {
    $info=[Diagnostics.ProcessStartInfo]::new()
    $info.FileName=$Program
    $info.WorkingDirectory=[IO.Path]::GetDirectoryName($Program)
    $info.UseShellExecute=$false
    $info.CreateNoWindow=$true
    $info.RedirectStandardInput=$true
    $info.RedirectStandardOutput=$true
    $info.RedirectStandardError=$true
    foreach ($argument in $Arguments) { $info.ArgumentList.Add($argument) }
    $stream=[IO.MemoryStream]::new()
    $child=[Diagnostics.Process]::new()
    try {
        $child.StartInfo=$info
        if (!$child.Start()) { throw 'process' }
        $child.StandardInput.Close()
        $stdout=$child.StandardOutput.BaseStream.CopyToAsync($stream)
        $stderr=$child.StandardError.BaseStream.CopyToAsync([IO.Stream]::Null)
        if (!$child.WaitForExit(60000)) {
            try { $child.Kill() } catch {}
            throw 'timeout'
        }
        if (!$stdout.Wait(5000) -or !$stderr.Wait(5000) -or $child.ExitCode -ne 0) { throw 'failed' }
        if ($Capture) {
            $bytes=$stream.ToArray()
            # Older wsl.exe --list uses UTF-16LE; Linux wslpath emits UTF-8.
            $codec=if ($bytes -contains 0 -or ($bytes.Length -ge 2 -and $bytes[0] -eq 255 -and $bytes[1] -eq 254)) {
                [Text.UnicodeEncoding]::new($false,$false,$true)
            } else { [Text.UTF8Encoding]::new($false,$true) }
            return $codec.GetString($bytes).TrimStart([char]0xfeff).TrimEnd([char[]]"`r`n")
        }
    } finally { $stream.Dispose();$child.Dispose() }
}
function Get-Running {
    $list=Invoke-Tool $wsl @('--list','--running','--quiet') -Capture
    foreach ($name in ($list -split '[\r\n]+')) {
        if (!$name) { continue }
        if ($name -cnotmatch $validName) { throw 'unrecognized distro list' }
        $name
    }
}
function Invoke-Distro([string[]]$Arguments,[switch]$Capture) {
    # Re-check immediately before every exec, including after compilation.
    if (@(Get-Running) -cnotcontains $chosen) { throw 'not running' }
    Invoke-Tool $wsl (@('-d',$chosen,'--exec')+$Arguments) -Capture:$Capture
}
function Get-WslPath([string]$Directory) {
    $value=Invoke-Distro @('/usr/bin/wslpath','-u',$Directory) -Capture
    if (!$value -or !$value.StartsWith('/') -or $value -match '[\x00-\x1f\\]|(^|/)\.\.?(/|$)') { throw 'mount' }
    return $value.TrimEnd('/')
}
function Get-Digest([string]$File) {
    if (!(Test-PlainPath $File -File)) { throw 'missing' }
    return (Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash
}
function Test-Installed {
    $binary=Test-PlainPath $target -File
    $record=Test-PlainPath $receipt -File
    if (!$binary -and !$record) { return $false }
    if (!$binary -or !$record -or [IO.FileInfo]::new($receipt).Length -ne 129 -or
        [IO.File]::ReadAllText($receipt) -cne ($sourceHash+' '+(Get-Digest $target))) { throw 'existing files differ' }
    return $true
}

$phase='需要 64 位 Windows PowerShell 7 和 .NET Framework 4 编译器。'
try {
    if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'platform' }
    $windows=[Environment]::GetFolderPath([Environment+SpecialFolder]::Windows)
    $csc=[IO.Path]::Combine($windows,'Microsoft.NET\Framework64\v4.0.30319\csc.exe')
    $wsl=[IO.Path]::Combine($windows,'System32\wsl.exe')
    if (!(Test-PlainPath $csc -File) -or !(Test-PlainPath $wsl -File)) { throw 'dependency' }
    $phase='请核对安装目录、用户目录和源码文件，路径须为本机普通路径且不含链接。'
    $base=$env:LOCALAPPDATA
    if ($base -ine [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData) -or
        !(Test-PlainPath $base) -or !(Test-PlainPath $PSScriptRoot)) { throw 'profile' }
    $python=[IO.Path]::Combine($PSScriptRoot,'install_wsl.py')
    $bridge=[IO.Path]::Combine($PSScriptRoot,'bridge.py')
    $source=[IO.Path]::Combine($PSScriptRoot,'WslRelay.cs')
    if (!(Test-PlainPath $python -File) -or !(Test-PlainPath $bridge -File)) { throw 'installer' }
    $sourceHash=Get-Digest $source
    $folder=[IO.Path]::Combine($base,'TideWake\Connectors\Antigravity')
    $target=[IO.Path]::Combine($folder,'TideWslRelay.exe')
    $receipt=[IO.Path]::Combine($folder,'TideWslRelay.sha256')
    $phase='已有中继与本次源码或校验记录不符，已保留原文件。'
    $installed=Test-Installed

    $phase='请先运行目标 WSL 发行版；同时运行多个时，请用 -Distro 指定一个。'
    $validName='\A[\p{L}\p{Nd}](?:[\p{L}\p{Nd} ._-]{0,126}[\p{L}\p{Nd}_-])?\z'
    $running=@(Get-Running)
    if ($PSBoundParameters.ContainsKey('Distro')) {
        if ($Distro -cnotmatch $validName) { throw 'invalid distro' }
        $running=@($running | Where-Object { $_ -ieq $Distro })
    }
    if ($running.Count -ne 1) { throw 'ambiguous or offline' }
    $chosen=$running[0]
    $phase='请检查目标发行版是否仍在运行，并确认有 Python 3 和当前用户的反重力 agentapi。'
    $probe=@'
import os, pwd, sys
home = pwd.getpwuid(os.geteuid()).pw_dir
agent = os.path.join(home, '.gemini', 'antigravity', 'bin', 'agentapi')
sys.exit(0 if os.geteuid() and os.path.isabs(home) and os.path.expanduser('~') == home and os.path.isfile(agent) and os.access(agent, os.X_OK) else 1)
'@
    Invoke-Distro @('/usr/bin/python3','-I','-B','-c',$probe)
    $phase='请检查 WSL 是否能访问安装目录及当前 Windows 用户目录。'
    $installerPath=(Get-WslPath $PSScriptRoot)+'/install_wsl.py'
    # Translate the existing ancestor, not a directory CheckOnly would have to create.
    $relayPath=(Get-WslPath $base)+'/TideWake/Connectors/Antigravity/TideWslRelay.exe'
    $command=@('/usr/bin/python3','-I','-B',$installerPath,'--relay',$relayPath)
    $phase='WSL 依赖检查未通过；未编译、安装或启用。'
    Invoke-Distro ($command+'--check')
    if (!$CheckOnly) {
        if (!$installed) {
            $phase='中继编译或校验失败，未覆盖已有文件。'
            [void][IO.Directory]::CreateDirectory($folder)
            if (!(Test-PlainPath $folder)) { throw 'directory' }
            $tempFile=[IO.Path]::Combine($folder,('build-'+[Guid]::NewGuid().ToString('N')+'.exe'))
            if (Test-PlainPath $tempFile -File) { throw 'collision' }
            try {
                Invoke-Tool $csc @('/nologo','/noconfig','/codepage:65001','/target:winexe','/optimize+','/r:System.dll','/r:System.Core.dll',('/out:'+$tempFile),$source)
                $binaryHash=Get-Digest $tempFile
                if ((Get-Digest $source) -cne $sourceHash -or (Test-Installed)) { throw 'changed' }
                # Legacy csc embeds a random MVID. Pin both source and compiled bytes
                # for a later -Enable, rather than replacing the existing executable.
                [IO.File]::Move($tempFile,$target,$false)
                $record=[Text.Encoding]::ASCII.GetBytes($sourceHash+' '+$binaryHash)
                $file=[IO.File]::Open($receipt,'CreateNew','Write','None')
                try { $file.Write($record,0,$record.Length) } finally { $file.Dispose() }
            } finally {
                if ((Test-PlainPath $tempFile -File) -and [IO.Path]::GetDirectoryName($tempFile) -ceq $folder) {
                    Remove-Item -LiteralPath $tempFile -Force
                }
            }
        }
        if (!(Test-Installed) -or !(Test-PlainPath $python -File) -or !(Test-PlainPath $bridge -File)) { throw 'changed' }
        $phase='WSL 中继安装未确认成功，请检查发行版状态和反重力依赖。'
        if ($Enable) { $command+='--enable' }
        Invoke-Distro $command
    }
    [pscustomobject]@{ok=$true;checkOnly=[bool]$CheckOnly;enableRequested=[bool]$Enable} | ConvertTo-Json -Compress
} catch {
    [Console]::Error.WriteLine($phase)
    exit 1
}
