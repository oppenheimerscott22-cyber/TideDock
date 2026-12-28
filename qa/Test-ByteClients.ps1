#requires -Version 7.6
# Isolated app directories, live watchers, real WPF agent templates. No product is launched.
param([string]$Dll=(Join-Path $PSScriptRoot '..\app\Island\AI-Island.dll'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
$lib=[Reflection.Assembly]::LoadFrom((Get-Item -LiteralPath $Dll).FullName)
$inst=[Reflection.BindingFlags]'Instance,NonPublic,Public'
$stat=[Reflection.BindingFlags]'Static,NonPublic,Public'
$t=$lib.GetType('AI_Island.Services.AgentActivityFeed',$true)
$sample=$lib.GetType('AI_Island.Services.AgentSample',$true)
$window=$lib.GetType('AI_Island.Views.IslandWindow',$true)
$dir=[IO.Directory]::CreateTempSubdirectory('Tide-Byte-').FullName
$cancel=[Threading.CancellationTokenSource]::new()
Add-Type @'
using System;
public sealed class CaptureByte<T> {
    public volatile T[] Last = Array.Empty<T>();
    public Action<T[]> Sink => v => Last = v;
}
'@
function Check($ok,$why){if(!$ok){throw "FAIL: $why"}}
function AwaitRows($apps){
    for($i=0;$i -lt 70;$i++){
        if((($probe.Last.App|Sort-Object) -join ';') -eq (($apps|Sort-Object) -join ';')){return}
        Start-Sleep -Milliseconds 72
    }
    throw "Timeout waiting for [$apps], got [$($probe.Last.App -join ',')]"
}
function WriteRow($path,$record){
    [io.file]::AppendAllText($path,($record|ConvertTo-Json -Compress -Depth 5)+[char]10)
}
try {
    $tag="$dir\AppData\Roaming\Trae CN\ModularData\ai-agent\snapshot\1\v2\.git\refs\tags"
    $cap="$dir\Coze\Local"
    $traj="$dir\AppData\Local\DoubaoWork\User Data\Default\.doubaowork\agent_mode\workspace\.sessions\one\agents\main\system\trajectory.jsonl"
    $folder="$dir\AppData\Local\AI-Island\TokenUsage"
    $clients='TRAE CN','扣子','豆包工作'
    foreach($path in $tag,$cap,(Split-Path $traj)){[void][IO.Directory]::CreateDirectory($path)}
    foreach($name in $clients){[void][IO.Directory]::CreateDirectory("$folder\$name")}
    $probe=[Activator]::CreateInstance([CaptureByte[int]].GetGenericTypeDefinition().MakeGenericType($sample))
    $feed=$t.GetConstructors($inst)[0].Invoke(@("$dir"))
    $job=$t.GetMethod('Watch',$inst).Invoke($feed,@($probe.Sink,$cancel.Token))
    $app=[AI_Island.App]::new()
    $app.InitializeComponent()
    $win=[AI_Island.Views.IslandWindow]::new()
    $id='0123456789abcdef01234567'
    [io.file]::WriteAllText("$tag\before-chat-turn-$id.lock",'')
    [io.file]::WriteAllText("$cap\stdout.log",'')
    WriteRow $traj @{role='assistant';content='done'}
    Start-Sleep -Milliseconds 430
    Check ($probe.Last.Count -eq 0) 'No activity from stale responses, lock files or unrelated output'
    [io.file]::WriteAllText("$tag\before-chat-turn-$id",'')
    [void][IO.Directory]::CreateDirectory("$cap\.sandbox-exec-capture-01")
    WriteRow $traj @{role='assistant';tool_calls=@(@{id='x'})}
    AwaitRows $clients
    Check (!($probe.Last|Where-Object {$_.Speed -ne -1 -or $_.Model})) 'No invented model or rate'
    $window.GetField('_other',$inst).SetValue($win,$probe.Last)
    [void]$window.GetMethod('RefreshFlow',$inst).Invoke($win,@())
    $cells=@($win.FindName('AgentRail').Children|Where-Object IsHitTestVisible|ForEach-Object Content)
    Check ($cells.Count -gt 0 -and !($cells|Where-Object {$_.Rate -ne '— tok/s' -or $_.App -notin $clients})) 'Missing agent data must render honestly'
    $route=$window.GetMethod('AgentRoute',$stat)
    foreach($row in @(@('TRAE CN','Trae CN','ByteDance.TraeCN'),@('扣子','Coze','cn.coze.desktop'),@('豆包工作','DoubaoWork','DoubaoWork.ChatApp'))){
        $value=$route.Invoke($null,@($row[0]))
        Check (($value.Item1 -join ',') -eq $row[1] -and $value.Item2 -eq $row[2]) "Separate routing $($row[0])"
    }
    'PASS: native task events split into 3 sources, ' + $cells.Count + ' visible WPF capsules, real AppIDs, missing fields'
    $ts=[DateTimeOffset]::UtcNow.ToString('o')
    foreach($name in $clients){
        WriteRow "$folder\$name\session.jsonl" @{id='id';timestamp=$ts;status='step';model="model-$name";duration_ms=2000;usage=@{output_tokens=42}}
    }
    Start-Sleep -Milliseconds 610
    Check ($probe.Last.Count -eq 3 -and !($probe.Last|Where-Object {$_.Speed -ne 21 -or $_.Model -ne "model-$($_.App)"})) 'Exact per-app metadata, no double capsules'
    foreach($name in $clients){WriteRow "$folder\$name\session.jsonl" @{timestamp=$ts;status='finish'}}
    [io.file]::WriteAllText("$tag\after-chat-turn-$id",'')
    AwaitRows @('扣子','豆包工作')
    WriteRow $traj @{role='assistant';tool_calls=@()}
    AwaitRows @('扣子')
    [io.file]::WriteAllText("$tag\toolcall-$id-xyz",'')
    WriteRow "$folder\扣子\session.jsonl" @{timestamp='2020-01-01T00:00:00Z';status='start'}
    for($i=0;$i -lt 100 -and $probe.Last.Count -gt 0;$i++){Start-Sleep -Milliseconds 95}
    Check ($probe.Last.Count -eq 0 -and !$job.IsFaulted) 'Independent finishes and Coze timeout'
    'PASS: optional timed usage, independent completion, no stale reactivation'
}finally{
    $cancel.Cancel()
    if($job){[void]$job.Wait(2500)}
    $cancel.Dispose()
    $target=Get-Item -LiteralPath $dir -Force
    if($target.FullName -eq $dir -and $target.Parent.FullName -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and $target.Name.StartsWith('Tide-Byte-') -and !$target.LinkType){
        Remove-Item -LiteralPath $target.FullName -Recurse -Force
    }
}
