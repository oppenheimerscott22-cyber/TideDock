#requires -Version 7.6
param([string]$Dll=(Join-Path $PSScriptRoot '..\app\Island\AI-Island.dll'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
$lib=[Reflection.Assembly]::LoadFrom((Get-Item -LiteralPath $Dll).FullName)
$flags=[Reflection.BindingFlags]'Static,NonPublic'
$scan=$lib.GetType('AI_Island.Services.LocalTokenStats').GetMethod('ScanAt',$flags)
$set=$lib.GetType('AI_Island.Services.DshJournal').GetMethod('SetRoot',$flags)
$dir=[IO.Directory]::CreateTempSubdirectory('Dsh-Format-QA-').FullName
$cache=Join-Path $dir 'cache'
$root=Join-Path $dir '.dsh\sessions'
function WriteLog($path,$line){
    [void][IO.Directory]::CreateDirectory((Split-Path $path))
    [IO.File]::WriteAllText($path,$line+[char]10)
}
function ReadUsage([long]$expected){
    $r=$scan.Invoke($null,@("$dir","$cache",$null))
    $rows=@($r.Rows|Where-Object Agent -eq DSH)
    $sum=($rows|Measure-Object Total -Sum).Sum
    if($sum -ne $expected -or $r.Errors){throw "Expected $expected, got $sum; errors $($r.Errors) $($r.DshStatus)"}
    return $r
}
try{
    $entry='{"type":"assistant/message","time":1711111110000,"data":{"message":{"id":"private-zero","source":{"model":"dsh-qa"}},"usage":{"inputTokens":30,"cacheReadTokens":70,"outputTokens":15,"totalTokens":115}}}'
    $alias='{"event":"assistant.message","timestamp":"2026-01-21T07:31:02Z","payload":{"message_id":"private-one","model_id":"alias-model","token_usage":{"prompt_tokens":"100","completion_tokens":12,"prompt_tokens_details":{"cached_tokens":70}}}}'
    $legacy='{"type":"message","timestamp":1711111110,"message":{"role":"assistant","id":"private-two","model":"legacy-model","usage":{"input_tokens":20,"cache_creation_input_tokens":8,"cache_read_input_tokens":17,"output_tokens":9}}}'
    WriteLog "$root\p\a\session.jsonl" $entry
    WriteLog "$root\p\b\session.v1.jsonl" $alias
    WriteLog "$root\p\c\session.v2.jsonl" $legacy
    WriteLog "$root\p\d\session.v3.jsonl" ($entry+[char]10+$entry.Replace('private-zero','private-three'))
    WriteLog "$root\p\e\session.v12.ndjson" ($entry.Replace('private-zero','private-future'))
    WriteLog "$root\p\$(New-Guid).jsonl" $entry.Replace('private-zero','private-flat')
    WriteLog "$root\p\c\session.v1.jsonl" $entry.Replace('private-zero','superseded')
    $r=ReadUsage 626
    if($r.DshStatus -or $r.Rows.Count -ne 6){throw "Unexpected sessions: $($r.DshStatus)"}
    $m=$r.Rows|Where-Object Model -eq alias-model
    if($m.Input -ne 30 -or $m.Cache -ne 70 -or $m.Output -ne 12){throw 'Inclusive cache mismatch'}
    $m=$r.Rows|Where-Object Model -eq legacy-model
    if($m.Input -ne 28 -or $m.Cache -ne 17 -or $m.Output -ne 9){throw 'Additive cache mismatch'}
    $next=$alias.Replace('private-one','private-append')
    $file="$root\p\b\session.v1.jsonl"
    [IO.File]::AppendAllText($file,$next.Substring(0,42))
    [void](ReadUsage 626)
    [IO.File]::AppendAllText($file,$next.Substring(42)+[char]10)
    [void](ReadUsage 738)
    $stamp=(Get-Item "$cache\hourly-v1.json").LastWriteTimeUtc
    [void](ReadUsage 738)
    if((Get-Item "$cache\hourly-v1.json").LastWriteTimeUtc -ne $stamp){throw 'Unchanged cache rewritten'}
    WriteLog "$root\p\other\session.v99.jsonl" '{"type":"future","tokens":10000}'
    if(!(ReadUsage 738).DshStatus -or !(ReadUsage 738).DshStatus){throw 'Missing compatibility warning'}
    $custom=[IO.Directory]::CreateDirectory("$dir\my-sessions").FullName
    $gz=[IO.Compression.GZipStream]::new([IO.File]::Create("$custom\session.v2.jsonl.gz"),[IO.Compression.CompressionMode]::Compress)
    try{$gz.Write([Text.Encoding]::UTF8.GetBytes($entry))}finally{$gz.Dispose()}
    $set.Invoke($null,@("$cache","$custom"))
    if((ReadUsage 115).DshStatus){throw 'Unexpected GZip warning'}
    WriteLog "$custom\child\session.v4.jsonl" ($entry.Replace('private-zero','private-four')+[char]10+$legacy.Replace('assistant','user')+[char]10+$entry.Replace('assistant/message','assistant/chunk').Replace('private-zero','unbilled'))
    [void](ReadUsage 230)
    $set.Invoke($null,@("$cache",$null))
    [void](ReadUsage 738)
    if([IO.File]::ReadAllText("$cache\hourly-v1.json").Contains('private-')){throw 'Raw ID in cache'}
    'PASS: V0/1/2/3/12, legacy flat ID, timestamps, cache aliases, inherited IDs, generation selection, append, no-op, unknown format, custom root, GZip, reset'
}finally{
    $target=Get-Item -LiteralPath $dir -Force
    if($target.FullName -eq $dir -and $target.Parent.FullName -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and $target.Name.StartsWith('Dsh-Format-QA-') -and !$target.LinkType){
        Remove-Item -LiteralPath $target.FullName -Recurse -Force
    }
}
