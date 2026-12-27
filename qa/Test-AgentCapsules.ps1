#requires -Version 7.6
# Isolated regression tests. No real session directories, commands or application windows.
param([string]$Dll=(Join-Path $PSScriptRoot '..\app\Island\AI-Island.dll'))
$ErrorActionPreference='Stop'
if([threading.thread]::CurrentThread.ApartmentState -ne 'STA'){throw 'Run with pwsh -STA'}
Add-Type -AssemblyName PresentationFramework
$a=[Reflection.Assembly]::LoadFrom((Get-Item -LiteralPath $Dll).FullName)
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
$t=$a.GetType('AI_Island.Services.IslandTaskFeed',$true)
$ag=$a.GetType('AI_Island.Services.AgentActivityFeed',$true)
$wtype=$a.GetType('AI_Island.Views.IslandWindow',$true)
$dir=[IO.Directory]::CreateTempSubdirectory('IslandQA-').FullName
$script:checks=0
function Check($pass,[string]$case){
    if(!$pass){throw "Failed: $case"}
    $script:checks++
}
function Emit($file,$data,$second=0){
    $data.timestamp=$start.AddSeconds($second).ToString('o')
    [IO.File]::AppendAllText($file,(($data|ConvertTo-Json -Depth 12 -Compress)+[environment]::NewLine))
}
function EventLine($file,$data,$second=0){ Emit $file @{type='event_msg';payload=$data} $second }
function AddLog($file,$thread,$child=$false){
    $meta=@{id=$thread;originator='Codex Desktop';thread_source='user'}
    if($child){$meta.parent_thread_id=[guid]::NewGuid().ToString()}
    Emit $file @{type='session_meta';payload=$meta}
    EventLine $file @{type='task_started';turn_id=$thread}
}
function UsageLine($file,$n,$second){
    EventLine $file @{type='token_count';info=@{total_token_usage=@{output_tokens=$n}}} $second
}
function Poll { $t.GetMethod('Poll',$flags).Invoke($cf,@($true)) }
function ReadLog($file,$app='WorkBuddy 国内版'){$ag.GetMethod('Tail',$flags).Invoke($af,@($file,$app))}
function Snapshot($seconds=0){,$ag.GetMethod('Snapshot',$flags).Invoke($af,@([datetime]::UtcNow.AddSeconds($seconds)))}
function Hook($kind,$count,$second){
    $body=($kind,$sid,'Gemini example',$count) -join [char]9
    $ag.GetMethod('Signal',$flags).Invoke($af,@($body,$start.AddSeconds($second)))
}
function Render {
    $wtype.GetField('_other',$flags).SetValue($win,(Snapshot))
    $wtype.GetMethod('RefreshFlow',$flags).Invoke($win,@())
}
function ShowActivity($state){$wtype.GetMethod('ApplyActivity',$flags).Invoke($win,@($state))}
function Cells { $win.FindName('AgentRail').Children|Where-Object Visibility -eq Visible|ForEach-Object Content }
function Draw([double]$phase){$wtype.GetMethod('DrawSplit',$flags).Invoke($win,@($phase))}
function Value($field,$value){$wtype.GetField($field,$flags).SetValue($win,$value)}
$start=[datetime]::UtcNow.AddSeconds(-16)
try {
    $cf=$t.GetConstructors($flags)[0].Invoke(@($dir))
    $af=$ag.GetConstructors()[0].Invoke(@($dir))
    $win=[AI_Island.Views.IslandWindow]::new()
    $id1=[guid]::NewGuid().ToString()
    $id2=[guid]::NewGuid().ToString()
    $one="$dir\rollout-1.jsonl"; $two="$dir\rollout-2.jsonl"
    AddLog "$dir\rollout-child.jsonl" ([guid]::NewGuid().ToString()) $true
    AddLog $one $id1
    Emit $one @{type='turn_context';payload=@{model='A'}}
    UsageLine $one 100 1; UsageLine $one 200 11
    $first=Poll
    Check ($first.Running.Count -eq 1 -and $first.Samples[0].Speed -eq 10) 'single thread, no subagents'
    ShowActivity $first
    $single=@(Cells)
    Check ($single.Count -eq 1 -and $single[0].App -eq 'Codex' -and $single[0].Thread -eq $id1) 'first work splits independently'
    Check ($single[0].Summary -eq 'A' -and $single[0].Rate -eq '10 tok/s' -and $win.FindName('Card').Width -eq 600) 'single Codex expanded model and rate'
    Value '_rates' ([Array]::CreateInstance($ag.Assembly.GetType('AI_Island.Services.AgentSample'),0))
    Render
    Check ((Cells).Rate -eq '— tok/s' -and (Cells).Thread -eq $id1) 'do not wait for token samples'
    ShowActivity $first
    AddLog $two $id2
    Emit $two @{type='turn_context';payload=@{model='A'}}
    UsageLine $two 100 1
    ShowActivity (Poll)
    Check ((Cells).Rate -eq '≈10 tok/s') 'partial rates'
    UsageLine $two 300 11; UsageLine $two 300 12
    ShowActivity (Poll)
    Check ((Cells).Rate -eq '30 tok/s') 'parallel sum and duplicate sample'
    $savedRates=$wtype.GetField('_rates',$flags).GetValue($win)
    $sampleType=$ag.Assembly.GetType('AI_Island.Services.AgentSample')
    $rates=[Array]::CreateInstance($sampleType,2)
    $rates[0]=$sampleType.GetConstructors()[0].Invoke(@('Codex','A',[datetime]::UtcNow.AddSeconds(-31),[double]10))
    $rates[1]=$sampleType.GetConstructors()[0].Invoke(@('Codex','B',[datetime]::UtcNow,[double]30))
    Value '_rates' $rates
    Value '_round' 0;Render
    Check ((Cells).Rate -eq '— tok/s' -and (Cells).Summary -eq 'A') 'stale rate hidden'
    Value '_round' 1;Render
    Check ((Cells).Rate -eq '30 tok/s' -and (Cells).Summary -eq 'B') 'next model has its own rate'
    Value '_rates' $savedRates
    Render
    $wb="$dir\wb.jsonl";$cl="$dir\cl.jsonl";$sid=[guid]::NewGuid().ToString()
    Emit $wb @{type='message';role='user'}
    $result=@{type='function_call';providerData=@{messageId='a';requestModelName='WB';usage=@{outputTokens=380}}}
    Emit $wb $result 10;Emit $wb $result 11
    ReadLog $wb
    Check ((Snapshot)[0].Speed -eq 38) 'WorkBuddy step deduplication'
    Hook PreInvocation 0 0
    Render
    if(@(Cells).Count -ge 3){ Check ((Cells|Where-Object App -eq 'Antigravity').Rate -eq '— tok/s') 'no invented rate' }
    Hook PostInvocation 123 10
    Check (((Snapshot)|Where-Object App -eq 'Antigravity').Speed -eq 12.3) 'sampled invocation'
    Emit $cl @{type='user'}
    Emit $cl @{type='assistant';message=@{model='Claude';id='abc';stop_reason='tool_use';usage=@{output_tokens=321}}} 10
    ReadLog $cl 'Claude Code'
    Render
    $apps=@(Cells)
    Check ((Snapshot).Count -eq 3 -and $apps.Count -eq @($apps.App|Sort-Object -Unique).Count) 'one per app'
    Check ($win.FindName('Card').Width -le $win.Width) 'host size'
    Hook PreInvocation 0 12; Hook PostInvocation 0 13
    Check (((Snapshot)|Where-Object App -eq 'Antigravity').Speed -lt 0) 'no carryover after no-usage invocation'
    Hook Stop 0 14;Hook PostInvocation 200 15
    Check ((Snapshot).Count -eq 2) 'Stop wins over late event'
    Emit $cl @{type='user';message=@{content=@(@{type='text';text='[Request interrupted by user]'})}} 11
    Emit $cl @{type='user';message=@{content=@(@{type='tool_result'})}} 12
    ReadLog $cl 'Claude Code'
    Check ((Snapshot).Count -eq 1) 'Claude interrupt and late tool result'
    Emit $cl @{type='user'} 13
    Emit $cl @{type='assistant';message=@{model='test';stop_reason='end_turn'}} 14
    ReadLog $cl 'Claude Code'
    Check ((Snapshot).Count -eq 1) 'Claude end turn'
    $copy=[IO.Directory]::CreateDirectory("$dir\mirror").FullName
    Emit "$copy\wb.jsonl" @{type='acp-terminal-state'} 12
    ReadLog "$copy\wb.jsonl"
    Check ((Snapshot).Count -eq 0) 'newer terminal beats older running mirror'
    Emit $wb @{type='acp-terminal-state'} 12;Emit $wb @{type='function_call_result'} 13
    ReadLog $wb
    Check ((Snapshot).Count -eq 0) 'late WorkBuddy callback'
    [IO.File]::AppendAllText($wb,"{bad json}"+[environment]::NewLine+'{"type":"message","role":"user",')
    ReadLog $wb
    Check ((Snapshot).Count -eq 0) 'unfinished line'
    [IO.File]::AppendAllText($wb,('"timestamp":'+[datetimeoffset]::UtcNow.ToUnixTimeMilliseconds()+'}'+[environment]::NewLine))
    ReadLog $wb
    Check ((Snapshot).Count -eq 1 -and (Snapshot)[0].Speed -lt 0) 'resume partial line and reset speed'
    Check ((Snapshot 1210).Count -eq 0) 'stale session expiry'
    Render
    EventLine $one @{type='turn_aborted';turn_id=$id1} 12
    EventLine $one @{type='task_started';turn_id='again'} 13
    $again=Poll
    Check ($again.Running.Count -eq 2 -and $again.Finished.Count -eq 0 -and @($again.Samples|Where-Object Speed -lt 0).Count -eq 1) 'fast restart drops old metrics'
    EventLine $one @{type='task_failed';turn_id='again'} 14
    EventLine $two @{type='task_complete';turn_id=$id2;last_agent_message='Done'} 14
    $finished=Poll
    Check ($finished.Running.Length -eq 0 -and $finished.Finished.Length -eq 1) 'only successful result'
    ShowActivity $finished
    Check ((Cells).Summary -eq 'Done') 'completed capsule'
    $win.GetType().GetMethod('NextResult',$flags).Invoke($win,@())
    Check (@(Cells).Count -eq 0 -and $win.FindName('Card').Width -eq 360) 'idle recollapse'
    # Force the cold-start tail to miss task_started without touching any session.
    $large="$dir\rollout-big.jsonl";$tid=[guid]::NewGuid().ToString()
    AddLog $large $tid
    $stream=[io.file]::OpenWrite($large)
    try{$stream.SetLength(9MB)}finally{$stream.Dispose()}
    [io.file]::AppendAllText($large,[environment]::NewLine)
    EventLine $large @{type='item_completed';turn_id=$tid;thread_id=$tid} 3
    UsageLine $large 200 5;UsageLine $large 260 10
    $big=Poll
    Check ($big.Running.Count -eq 1 -and $big.Samples[0].Speed -eq 12) 'long-running cold-start recovery'
    EventLine $large @{type='task_complete';turn_id=$tid;last_agent_message='Done'} 11
    Check ((Poll).Running.Count -eq 0) 'recovered task completes'
    $cf=$t.GetConstructors($flags)[0].Invoke(@($dir))
    $cold=Poll
    Check ($cold.Running.Count -eq 0 -and $cold.Finished.Count -eq 0) 'no replay of historic completions'
    $page=$wtype.GetMethod('Page',[Reflection.BindingFlags]'Static,NonPublic')
    foreach($count in 1..4){foreach($capacity in 1..4){foreach($pin in $true,$false){
        $seen=@{}
        foreach($round in 0..23){
            $p=$page.Invoke($null,@($count,$capacity,$pin,$round))
            $indexes=0..([Math]::Min($count,$capacity)-1)|ForEach-Object {if($_ -ge $p.Item2){$_+$p.Item1}else{$_}}
            $indexes=@($indexes)
            if($pin -and $indexes[0] -ne 0){throw 'Result hidden'}
            if($indexes[-1] -ge $count -or @($indexes|sort-object -Unique).Count -ne $indexes.Count){throw 'Invalid page'}
            foreach($index in $indexes){$seen["$index/$($p.Item3%2)"]=$true}
        }
        $expected=if($pin -and $capacity -eq 1){2}else{2*$count}
        Check ($seen.Count -eq $expected) "page coverage $count apps, $capacity slots, pinned=$pin"
    }}}
    foreach($width in 222,260,314){
        Value '_pitch' ([double]$width)
        foreach($step in (0..24)+(24..0)){
            $f=$step/24
            Value '_span' ([double](($width*4-314)*$f))
            Draw $f
            $clip=$win.FindName('Card').Child.Clip
            Check (!$clip.Bounds.IsEmpty -and $clip.Bounds.Left -ge -.1 -and $clip.Bounds.Right -le $win.FindName('Card').Width+.1) "clip $width at $step"
            if($step -eq 24){foreach($i in 0..3){
                if(!$clip.FillContains([windows.point]::new(318+$i*$width,22)) -or $clip.FillContains([windows.point]::new(292+$i*$width,22))){throw "invalid seam $i"}
            }}
        }
    }
    "PASS: $script:checks checks (including 32 page combinations and 150 geometry frames)"
}finally{
    # Only files under this run's newly-created directory are generated by the test.
    foreach($leaf in 'rollout-1.jsonl','rollout-2.jsonl','rollout-child.jsonl','rollout-big.jsonl','wb.jsonl','cl.jsonl','mirror\wb.jsonl'){
        [IO.File]::Delete([IO.Path]::Combine($dir,$leaf))
    }
    if([io.directory]::Exists("$dir\mirror")){[io.directory]::Delete("$dir\mirror")}
    [io.directory]::Delete($dir)
}
