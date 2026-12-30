#requires -Version 7.6
# Run via pwsh -NoProfile -STA -File qa\Test-AgentUsage.ps1.
# All inputs and caches belong to this test. Never launch or scan the live island.
param([string]$Dll=(Join-Path $PSScriptRoot '..\app\Island\AI-Island.dll'))
$ErrorActionPreference='Stop'
if([threading.thread]::CurrentThread.ApartmentState -ne 'STA'){throw 'Run with pwsh -STA'}
Add-Type -AssemblyName PresentationFramework
$lib=[Reflection.Assembly]::LoadFrom((Get-Item -LiteralPath $Dll).FullName)
$stats=$lib.GetType('AI_Island.Services.LocalTokenStats',$true)
$static=[Reflection.BindingFlags]'Static,NonPublic'
$inst=[Reflection.BindingFlags]'Instance,Public,NonPublic'
$scan=$stats.GetMethod('ScanAt',$static)
$names=$stats.GetField('Agents',$static).GetValue($null)
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class FixtureDb {
    [DllImport("winsqlite3.dll")] static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)]string path,out IntPtr db,int flags,IntPtr vfs);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_exec(IntPtr db,[MarshalAs(UnmanagedType.LPUTF8Str)]string sql,IntPtr callback,IntPtr param,IntPtr error);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_close(IntPtr db);
    public static void Make(string path, string sql) {
        IntPtr db=IntPtr.Zero;
        try {
            if(sqlite3_open_v2(path,out db,6,IntPtr.Zero)!=0 || sqlite3_exec(db,sql,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero)!=0)
                throw new Exception("Fixture database failed.");
        }finally { if(db!=IntPtr.Zero)sqlite3_close(db); }
    }
}
'@
function Check($condition,[string]$msg){if(!$condition){throw "FAIL: $msg"}}
function Fixture([string]$name,[string]$value,[switch]$Db){
    $path=Join-Path $dir $name
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
    if($Db){[FixtureDb]::Make($path,$value)}else{[IO.File]::WriteAllText($path,$value)}
}
function ReadStats {
    $result=$scan.Invoke($null,@("$dir","$cache",$null))
    Check ($result.Errors -eq 0) "Unexpected errors: $($result.Errors)"
    return $result
}
function Verify($data,$name,$uncached,$read,$output,$sessions=1){
    $group=@($data.Rows | Where-Object Agent -eq $name)
    Check (($group.Session|Sort-Object -Unique).Count -eq $sessions) "$name sessions"
    foreach($field in 'Input','Cache','Output','Total'){
        $want=@{Input=$uncached; Cache=$read; Output=$output; Total=($uncached+$read+$output)}[$field]
        $got=($group|Measure-Object $field -Sum).Sum
        Check ($got -eq $want) "$name $field = $got, expected $want"
    }
}
function Click($button){$button.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))}
$dir=[IO.Directory]::CreateTempSubdirectory('Island-Usage-').FullName
$cache=Join-Path $dir 'report'
try {
    $id='16cb040b-1169-44eb-8819-ff69868b5e8b'
    $relative=".workbuddy\projects\private-project\$id.jsonl"
    $main=Join-Path $dir $relative
    $line='{"type":"function_call","timestamp":1700000000000,"providerData":{"messageId":"receipt-private","model":"current-model","requestModelName":"Auto","usage":{"inputTokens":100,"inputTokensDetails":[{"cached_tokens":80}],"outputTokens":10},"rawUsage":{"prompt_tokens":100,"completion_tokens":10,"prompt_cache_hit_tokens":80}},"content":"private-body"}'
    $sub='{"timestamp":1700000000,"providerData":{"messageId":"sub-1","model":"test-alt","rawUsage":{"prompt_tokens":31,"prompt_tokens_details":{"cached_tokens":23},"completion_tokens":7}}}'
    $delta='{"type":"model-usage","timestamp":1700000000001,"providerData":{"messageId":"new-1","model":"current-model","usage":{"inputTokens":40,"outputTokens":3,"inputTokensDetails":[{"cached_tokens":25}]}}}'
    $nl=[Environment]::NewLine
    Fixture $relative ($line+$nl+$line+$nl+$delta.Substring(0,132))
    Fixture ".workbuddy\projects\copy\$id.jsonl" ($line+$nl)
    Fixture ".workbuddy\projects\private-project\$id\subagents\agent-007.jsonl" (('x'*1200000)+$nl+$sub)
    # Equal session IDs across two installations must not mask either client.
    Fixture ".workbuddy-ai\projects\foreign\$id.jsonl" ($delta.Replace('new-1','intl-1')+$nl)
    Fixture ".workbuddy-ai\projects\foreign\$id\subagents\agent-007.jsonl" $sub.Replace('sub-1','intl-2')
    Fixture 'report\hourly-v1.json' '{"WorkBuddy/previous":{"Items":[{"Agent":"WorkBuddy","Hour":470000,"Input":10000}]}}'
    Fixture '.copilot\session-state\example\events.jsonl' @'
{"timestamp":"2026-01-01T00:00:00Z","type":"assistant.usage","data":{"model":"test-a","inputTokens":48,"cacheReadTokens":38,"outputTokens":25,"serviceRequestId":"r"}}
{"timestamp":"2026-01-01T00:00:01Z","type":"session.shutdown","data":{"sessionStartTime":1,"modelMetrics":{"test-a":{"usage":{"inputTokens":48,"cacheReadTokens":38,"outputTokens":25}},"test-b":{"usage":{"inputTokens":5,"cacheReadTokens":2,"outputTokens":2}}}}}
'@
    $pi='{"timestamp":"2026-01-01T00:00:00Z","type":"message","id":"abc","message":{"role":"assistant","model":"p","usage":{"input":20,"output":8,"cacheRead":10,"cacheWrite":2,"totalTokens":40}}}'
    Fixture '.openclaw\agents\main\sessions\abc.jsonl' $pi
    Fixture '.pi\agent\sessions\example\def.jsonl' $pi
    Fixture '.zcode\cli\db\db.sqlite' -Db @'
CREATE TABLE model_usage(session_id,model_id,completed_at,started_at,input_tokens,output_tokens,cache_read_input_tokens,cache_creation_input_tokens,reasoning_tokens,provider_total_tokens,computed_total_tokens);
INSERT INTO model_usage VALUES('session-private','mdl',0,1700000000000,94,16,90,0,5,110,110);
CREATE TABLE turn_usage(total_tokens);
INSERT INTO turn_usage VALUES(110);
'@
    $sql=@'
CREATE TABLE message(session_id,data,time_created);
INSERT INTO message VALUES('s','{"role":"assistant","modelID":"modelA","tokens":{"input":5,"output":7,"cache":{"read":50,"write":3},"reasoning":4,"total":69}}',1700000000000);
INSERT INTO message VALUES('s','{"role":"user","tokens":{"input":88888}}',1700000000000);
'@
    Fixture '.local\share\opencode\opencode.db' $sql -Db
    Fixture '.local\share\mimocode\mimocode.db' $sql -Db
    Fixture '.codex\sessions\2026\rollout-synthetic.jsonl' ('{"timestamp":"2026-01-01T00:00:00Z","type":"event_msg","payload":{"type":"token_count","info":{"total_token_usage":{"input_tokens":90,"cached_input_tokens":70,"output_tokens":10}}}}'+$nl)
    Fixture '.claude\projects\example\cc.jsonl' '{"timestamp":"2026-01-01T00:00:00Z","message":{"role":"assistant","model":"C","usage":{"input_tokens":10,"cache_creation_input_tokens":5,"cache_read_input_tokens":65,"output_tokens":7}}}'
    Fixture '.gemini\tmp\example\chats\session-1.json' '{"messages":[{"timestamp":"2026-01-01T00:00:00Z","model":"gem","tokens":{"input":100,"cached":80,"output":10,"thoughts":5}}]}'
    Fixture '.gemini\antigravity\conversations\ag.jsonl' '{"timestamp":"2026-01-01T00:00:00Z","type":"PLANNER_RESPONSE","model":"A","step_index":0,"input_tokens":4,"output_tokens":10,"cache_read_tokens":30}'
    $ds='{"type":"assistant/message","time":1711111110000,"data":{"message":{"id":"dsh-private","source":{"model":"ds-test"}},"usage":{"inputTokens":30,"cacheReadTokens":70,"outputTokens":15,"reasoningTokens":5,"totalTokens":115}}}'
    Fixture ".dsh\sessions\project\session-$id\session.v3.jsonl" ($ds+$nl)
    Fixture ".dsh\sessions\project\5c7e400e-6312-4521-a7f3-7ac1c272f61d\session.v3.jsonl" ($ds+$nl+$ds.Replace('dsh-private','copy-private')+$nl)
    $meter='{"id":"private-same","timestamp":"2026-01-01T00:00:00Z","model":"test-cn","usage":{"prompt_tokens":125,"prompt_tokens_details":{"cached_tokens":80},"completion_tokens":24}}'
    Fixture 'report\TRAE CN\one.jsonl' ($meter+$nl+$meter+$nl)
    Fixture 'report\扣子\one.jsonl' ('{"timestamp":"2026-01-01T00:00:00Z","id":"private-same","usage":{"input_tokens":8,"output_tokens":36}}'+$nl)
    $trajectory='AppData\Local\DoubaoWork\User Data\Default\.doubaowork\agent_mode\workspace\.sessions\private\agents\main\system\trajectory.jsonl'
    Fixture $trajectory ($meter.Replace('"model"','"role":"assistant","model"')+$nl+'{"role":"user","content":"private","id":"ignored","timestamp":1767225600,"usage":{"output_tokens":900}}'+$nl)
    Fixture 'report\豆包工作\empty.jsonl' ('{"id":"private","timestamp":1767225600,"quota":9999,"tokens_per_second":200}'+$nl)
    $report=ReadStats
    Verify $report 'TRAE CN' 45 80 24
    Verify $report '扣子' 8 0 36
    Verify $report '豆包工作' 45 80 24
    Verify $report 'DSH' 60 140 30 2
    Verify $report 'WorkBuddy 国内版' 28 103 17
    Verify $report 'WorkBuddy 国际版' 23 48 10
    Check ($report.Rows.Agent -notcontains 'WorkBuddy') 'No stale combined entries'
    Verify $report 'GitHub Copilot CLI' 13 40 27
    Verify $report 'ZCode' 4 90 16
    foreach($agent in 'OpenCode','MiMo Code'){Verify $report $agent 8 50 11}
    foreach($agent in 'OpenClaw','Pi'){Verify $report $agent 22 10 8}
    Verify $report 'Codex' 20 70 10
    Verify $report 'Claude Code' 15 65 7
    Verify $report 'Gemini CLI' 20 80 15
    Verify $report 'Antigravity' 4 30 10
    Check ($report.Rows.Model -contains 'current-model') 'Actual model, not routing alias'
    $raw=[IO.File]::ReadAllText("$cache\hourly-v1.json")
    Check ($raw -notmatch 'private|messageId|prompt_tokens|providerData|16cb040b') 'Cache must exclude bodies, paths and raw identifiers from new readers'
    [IO.File]::AppendAllText($main,$delta.Substring(132)+$nl+$line+$nl)
    $report=ReadStats
    Verify $report 'WorkBuddy 国内版' 43 128 20
    Verify (ReadStats) 'WorkBuddy 国内版' 43 128 20
    Verify (ReadStats) 'WorkBuddy 国际版' 23 48 10
    Fixture $relative (('x'*2600)+$nl+$delta+$nl)
    Verify (ReadStats) 'WorkBuddy 国内版' 23 48 10
    Fixture $relative ($line+$nl)
    Verify (ReadStats) 'WorkBuddy 国内版' 28 103 17
    'PASS: 16 ledgers; byte clients, DSH inherited messages, both editions, cache accounting, copies, subagents, deduplication, partial writes, replacement and truncation'
    $app=[AI_Island.App]::new()
    $app.InitializeComponent()
    $t=$lib.GetType('AI_Island.Views.TokenWindow',$true)
    $window=$t.GetConstructors($inst)[0].Invoke(@())
    $t.GetField('report',$inst).SetValue($window,$report)
    $render=$t.GetMethod('Render',$inst -bor [Reflection.BindingFlags]::DeclaredOnly)
    $filter=$t.GetField('filter',$inst)
    $hero=$window.FindName('Hero'); $agents=$window.FindName('Agents')
    function Layout([int]$width,[int]$height){
        $window.Content.Measure([Windows.Size]::new($width,$height))
        $window.Content.Arrange([Windows.Rect]::new(0,0,$width,$height))
        $window.Content.UpdateLayout()
    }
    [void]$render.Invoke($window,@())
    Layout 940 876
    Check ($agents.Children.Count -eq $names.Count) 'Every client with records listed on overview'
    $pick=$agents.Children|Where-Object {[Windows.Automation.AutomationProperties]::GetName($_) -eq '只看 WorkBuddy 国内版'}
    Click $pick
    Check ($hero.ToolTip -eq '191' -and $window.FindName('Table').Children.Count -eq 3) 'WorkBuddy selection, two model rows'
    $share=191/($report.Rows|Measure-Object Total -Sum).Sum
    Check ($agents.Children[0].Content.Children[1].Text.Contains($share.ToString('P1'))) 'Share uses all agents in period'
    Click $agents.Children[0]
    Check ($filter.GetValue($window) -eq -1) 'Return to overview'
    $filter.SetValue($window,-2)
    [void]$render.Invoke($window,@())
    Layout 760 480
    Check ($agents.Children.Count -eq 2 -and $hero.ToolTip -eq '272' -and $window.FindName('Meta').Text.StartsWith('2 个会话')) 'Both editions only, count each once'
    Check ($window.FindName('Table').Children.Count -eq 5) 'Same model in different editions stays separate'
    Click $agents.Children[1]
    Check ($hero.ToolTip -eq '81' -and $window.FindName('Provider').Content.StartsWith('WorkBuddy 国际版')) 'International edition only'
    for($i=0;$i -lt $names.Count;$i++){
        $filter.SetValue($window,[int]$i)
        [void]$render.Invoke($window,@())
        Layout 760 480
        Check ($window.FindName('Provider').Content.StartsWith($names[$i]) -and $agents.Children.Count -eq 1) "Filter $($names[$i])"
        Check ($window.FindName('Plot').Children.Count -gt 1) 'Timeline'
    }
    $t.GetField('range',$inst).SetValue($window,0)
    [void]$render.Invoke($window,@())
    Check ($hero.Text -eq '—') 'No invented totals outside time window'
    # Real WPF ownership, without showing windows, moving the cursor or starting Loaded collectors.
    $outside=$lib.GetType('AI_Island.Views.PopupPageWindow').GetMethod('TargetOutsideBranch',$static)
    $panel=[Windows.Interop.WindowInteropHelper]::new($window).EnsureHandle()
    $picker=[Windows.Window]::new()
    $other=[Windows.Window]::new()
    try{
        $picker.Owner=$window
        $picker.ShowInTaskbar=$false
        $menu=[Windows.Interop.WindowInteropHelper]::new($picker).EnsureHandle()
        $otherHandle=[Windows.Interop.WindowInteropHelper]::new($other).EnsureHandle()
        Check (!$outside.Invoke($null,@($panel,$panel))) 'Usage row stays inside'
        Check (!$outside.Invoke($null,@($panel,$menu))) 'Agent picker belongs to usage panel'
        Check ($outside.Invoke($null,@($menu,$panel))) 'Returning to usage closes just the picker'
        Check ($outside.Invoke($null,@($panel,$otherHandle))) 'Click outside still dismisses usage'
        Check (!$outside.Invoke($null,@($panel,[IntPtr]::Zero))) 'Unknown target is not a click-away'
        'PASS: Token panel, owned agent picker and outside click routing'
    } finally {
        $picker.Close()
        $other.Close()
    }
    $window.Close()
    'PASS: WPF token page, all 16 clients + dual-edition filter, click and reset, model table, timeline, empty period'
} finally {
    $target=Get-Item -LiteralPath $dir -Force
    if($target.FullName -eq $dir -and $target.Parent.FullName -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and $target.Name.StartsWith('Island-Usage-') -and !$target.LinkType) {
        Remove-Item -LiteralPath $target.FullName -Recurse -Force
    }
}
