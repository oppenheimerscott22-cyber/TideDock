# Run in a fresh pwsh -STA. Synthetic data only; never load the user's history.
param([string]$Dll=(Join-Path $PSScriptRoot '..\app\Island\AI-Island.dll'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$lib=[Reflection.Assembly]::LoadFrom((Get-Item -LiteralPath $Dll).FullName)
$static=[Reflection.BindingFlags]'Static,NonPublic,Public'
$svc=$lib.GetType('AI_Island.Services.ResetAlerts',$true)
$run=$svc.GetMethod('Collect',$static)
function make($name,$data){$t=$lib.GetType("AI_Island.Services.$name",$true);[System.Text.Json.JsonSerializer]::Deserialize([string]($data|ConvertTo-Json -Depth 10 -Compress),$t,[System.Text.Json.JsonSerializerOptions]::Default)}
$now=[DateTimeOffset]::UtcNow
$since=$now.AddHours(-2)
$at=$now.AddMinutes(-11)
$preview=@{Stage=1;Type="global";PostId="test-preview";PublishedAt=$at;ExpectedAt=$now.AddHours(5);ScheduleState="pending"}
$ended=@{Stage=1;Type="global";PostId="test-ended";PublishedAt=$at;ExpectedAt=$now.AddHours(-1);ScheduleState="fulfilled"}
$tracker=@{Stage=3;Type="global";PostId="manual:10000000";PublishedAt=$at}
$feed=make ResetCalendarSnapshot @{Notices=@($preview,$ended,$tracker)}
$acct=make AccountResetSnapshot @{AccountKey='test';CheckedAt=$now;AvailableResets=2;Windows=@();Events=@(
@{Key='grant-1';Title='收到储备重置';At=$at;ExpiresAt=$now.AddHours(3)},
@{Key='grant-2';Title='已过期';At=$at;ExpiresAt=$now.AddHours(-1)},
@{Key='window-1';Title='每周额度提前恢复';At=$at.AddMinutes(1)},
@{Key='window-2';Title='5 小时额度进入新周期';At=$at.AddMinutes(2)},
@{Key='drop-1';Title='每周已用比例下降';At=$at.AddMinutes(3)},
@{Key='window-old';Title='上次额度提前恢复';At=$now.AddDays(-4)}
)}
$rows=@($run.Invoke($null,@($false,$feed,$acct,$since,$now)))
$rows|ft Day,Title,Personal
if($rows.Count -ne 5 -or ($rows.Key|sort-object -Unique).Count -ne 5){throw 'bad count or duplicate'}
$again=@($run.Invoke($null,@($false,$feed,$acct,$since,$now)))
if(Compare-Object $rows.Key $again.Key){throw 'unstable dedup'}
$ag=@($run.Invoke($null,@($true,$feed,$null,$since,$now)))
if($ag.Count -ne 1 -or $ag[0].Personal -or $rows.Key -contains $ag[0].Key){throw 'wrong source'}
'PASS: preview, credit, early, normal, drop, expired/fulfilled/history ignored, provider isolation and stable ids'
if(!($rows.Body -match '最早 .* 到期')){throw 'missing expiry'}
$accountType=$lib.GetType('AI_Island.Services.AccountResetService',$true)
$source=$accountType.GetField('Codex',$static).GetValue($null)
$upcoming=$svc.GetMethod('Soon',$static)
$soon=make AccountResetSnapshot @{AccountKey='sample';CheckedAt=$now;Events=@();Windows=@(
    @{Minutes=300;UsedPercent=43.5;ResetsAt=$now.AddMinutes(23)},
    @{Minutes=10080;UsedPercent=100;ResetsAt=$now.AddMinutes(24)},
    @{Minutes=1440;UsedPercent=69;ResetsAt=$now.AddMinutes(45)})}
$warn=@($upcoming.Invoke($null,@($source,$soon,$now)))
if($warn.Count -ne 1 -or $warn[0].Body -notmatch '56.5%'){throw 'remaining, exhausted or too early'}
$soon.CheckedAt=$now.AddHours(-4)
if(@($upcoming.Invoke($null,@($source,$soon,$now))).Count){throw 'stale usage'}
'PASS: credit expiry, 30 minute heads-up, exhausted and stale samples excluded'
