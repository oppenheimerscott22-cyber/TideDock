# Isolated dispatcher, synthetic users. Does not launch clients, sync providers or modify preferences.
param([string]$Dll=(Join-Path $PSScriptRoot '..\app\Island\AI-Island.dll'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$lib=[Reflection.Assembly]::LoadFrom((gi $Dll).FullName)
$app=[AI_Island.App]::new()
$app.ShutdownMode='OnExplicitShutdown'
$app.InitializeComponent()
$ins=[Reflection.BindingFlags]'Instance,NonPublic,Public'
$stat=[Reflection.BindingFlags]'Static,NonPublic,Public'
$t=$lib.GetType('AI_Island.Services.AccountResetService')
$plans=$lib.GetType('AI_Island.Services.PlanBook')
function check($ok,$why){if(!$ok){throw $why}}
function json($o){[Text.Json.JsonSerializer]::Deserialize([string]($o|ConvertTo-Json -Depth 12 -Compress),[Text.Json.JsonElement])}
function win($name){[Activator]::CreateInstance($lib.GetType("AI_Island.Views.$name"),$true)}
function call($target,$name,$params){$target.GetType().GetMethod($name,$ins).Invoke($target,$params)}
$now=[datetimeoffset]::UtcNow
$future=$now.AddHours(3).ToUnixTimeSeconds()
$prior=$now.AddHours(-1).ToUnixTimeSeconds()
$codex=$t.GetField('Codex',$stat).GetValue($null)
$claude=$t.GetField('Claude',$stat).GetValue($null)
$buddy=$t.GetField('Buddy',$stat).GetValue($null)
$buddyAI=$t.GetField('BuddyAI',$stat).GetValue($null)
$a=json @{account=@{type='chatgpt';email='a@test.invalid';planType='pro';accountId='alpha'}}
$b=json @{account=@{type='chatgpt';email='a@test.invalid';planType='pro';accountId='beta'}}
function limits($u){json @{rateLimits=@{primary=@{windowDurationMins=300;resetsAt=$future;usedPercent=$u};secondary=@{windowDurationMins=10080;resetsAt=$prior;usedPercent=5}}}}
function SamplePlan($before,$n,$after){$t.GetMethod("BuildRead",$stat).Invoke($null,@($before,(limits $n),$after,$now)).Snapshot}
$aa=SamplePlan $a 25 $a;$bb=SamplePlan $b 88 $b
check ($aa.AccountKey -ne $bb.AccountKey -and !(SamplePlan $a 1 $b)) 'mixed workspace sample'
check ($plans.GetMethod("Metric",$stat).Invoke($null,@($aa,$now)) -eq '剩余 75%') 'wrong remaining'
check ($plans.GetMethod("Metric",$stat).Invoke($null,@($bb,$now)) -eq '剩余 12%') 'wrong account'
check ($plans.GetMethod("Remaining",$stat).Invoke($null,@($aa.Windows[1],$now)) -match '已过') 'stale percentage'
$acct=$lib.GetType('AI_Island.Services.AccountResetSnapshot')
$list=[Array]::CreateInstance($acct,2);$list[0]=$aa;$list[1]=$bb
$t.GetProperty("Accounts",$ins).SetValue($codex,$list)
$t.GetProperty("CurrentKey",$ins).SetValue($codex,$bb.AccountKey)
"PASS: Codex workspace isolation, switched mid-read rejection, percentages, expiry"
$k='C'*64
$row=json @{key=$k;checked=$now.ToUnixTimeMilliseconds();buckets=@(@{minutes=300;used=51;reset=$future},@{minutes=10080;used=32;reset=$future})}
$cc=$t.GetMethod("ParseClaude",$stat).Invoke($null,@($k,$row))
check ($cc.Windows.Length -eq 2 -and !$t.GetMethod("ParseClaude",$stat).Invoke($null,@($aa.AccountKey,$row))) 'Claude statusLine isolation'
$wb=json @{uid="example";editionType='free';savedAt=$now.ToUnixTimeMilliseconds()}
$cn=call $buddy 'BuddyAccount' @($wb);$ai=call $buddyAI 'BuddyAccount' @($wb)
check ($cn.AccountKey -ne $ai.AccountKey -and !$cn.Credits) 'WorkBuddy edition isolation'
$read=$lib.GetType('AI_Island.Services.BuddySettings').GetMethod('ParsePage',$stat)
$menu=$lib.GetType('AI_Island.Services.BuddySettings').GetMethod('FromMenu',$stat)
$backoff=$lib.GetType('AI_Island.Services.BuddySettings').GetMethod('DelayAfter',$stat)
check ($menu.Invoke($null,@('积分余额 138.72 刷新 购买积分')).Label -eq '剩余 138.72 积分') 'CN menu'
check ($menu.Invoke($null,@('积分余额 0 刷新 加购积分')).Label -eq '剩余 0 积分') 'AI menu zero'
check (!$menu.Invoke($null,@('签到领积分 明日可领 75 积分'))) 'reward button read as balance'
check (!$menu.Invoke($null,@('积分余额 1.5.2 刷新 加购积分'))) 'malformed decimal'
check ($backoff.Invoke($null,@(0,$false)) -eq 0 -and $backoff.Invoke($null,@(8,$true)) -eq 0) 'unbounded polling'
check ($backoff.Invoke($null,@(4,$true)) -gt $backoff.Invoke($null,@(1,$true))) 'no slow-pane retries'
'PASS: WorkBuddy two menu formats, rewards excluded, bounded retry and idle stop'
$eligible=$lib.GetType('AI_Island.Services.BuddySettings').GetMethod('ReadableSurface',$stat)
foreach($open in $true,$false){foreach($front in $true,$false){foreach($closing in $true,$false){
    if($eligible.Invoke($null,@($open,$front,$closing)) -ne (!$closing -and ($open -or $front))){
        throw 'WorkBuddy foreground / settings / shutdown gate'
    }
}}}
function page([string[]]$text){$read.Invoke($null,(,$text))}
$cnPage=page @('体验版','1,234.57','可用积分','套餐基础积分','0','平台奖励积分','1,234.57','下次刷新时间 2029/01/01 00:00:00','最近到期时间 2029/01/26 01:09:08')
$aiPage=page @('Free','剩余可用积分','0','=','套餐积分','0','+','加购积分','0','+','平台奖励积分','0','基础积分','下次重置时间：2029-02-01 00:00:00','已用 100 / 100 积分','到期时间：2028-12-26 00:00:00')
check ($cnPage.Label -eq '剩余 1,234.57 积分' -and $cnPage.Base -eq '剩余 0 积分' -and $cnPage.Reset.Day -eq 1) 'CN decimals, reward vs. base'
check ($aiPage.Label -eq '剩余 0 积分' -and $aiPage.Reset.Month -eq 2) 'AI zero vs. unknown'
check (!(page @('套餐与积分','签到奖励 100','模型价格 1 积分','平台奖励积分','200'))) 'model or reward mistaken for quota'
check (!(page @('可用积分','100','余量','剩余可用积分','200'))) 'ambiguous total'
'PASS: Claude 5h/week, WorkBuddy CN/AI identity, decimal, zero, base reset vs. rewards'
# In-memory rows only. No writes to personal profiles or provider caches.
$profiles=$plans.GetField('profiles',$stat)
$profile=$lib.GetType('AI_Island.Services.PlanProfile')
$models=[Array]::CreateInstance($profile,3)
$models[0]=[Activator]::CreateInstance($profile,@('custom','manual:first','测试 A',$true,'21','积分',$now.AddHours(1),$now))
$models[1]=[Activator]::CreateInstance($profile,@('custom','manual:second','测试 B',$true,'75','%',$now.AddDays(3),$now))
$models[2]=[Activator]::CreateInstance($profile,@('codex',$aa.AccountKey,'测试 C',$true,'1','%',$now.AddDays(4),$now))
$profiles.SetValue($null,$models)
$custom=$t.GetField('Custom',$stat).GetValue($null)
$manual=$plans.GetMethod('List',$stat).Invoke($null,@($custom))
check ($manual.Count -eq 2 -and $manual[0].Windows[0].ResetsAt -ne $manual[1].Windows[0].ResetsAt) 'manual reset dates mixed'
check ($plans.GetMethod('Metric',$stat).Invoke($null,@($manual[0],$now)) -eq '剩余 21积分') 'manual points'
$auto=$plans.GetMethod('List',$stat).Invoke($null,@($codex))
check ($auto[0].MaskedName -eq '测试 C' -and $auto[0].Windows[0].UsedPercent -eq 25) 'provider value overwritten by manual input'
'PASS: manual account reset isolation, aliases and provider precedence'
$w=win 'ResetCalendarWindow'
$manager=win 'PlanWindow'
$homePage=win 'PopupPageWindow'
try{
  call $w 'SwitchSource' @($codex)
  $tiles=$w.FindName('AccountSlots').ItemsSource
  check ($tiles[0].Quota -match '12%' -and $tiles[1].Quota -match '75%') 'calendar current and cached cards'
  call $w 'SwitchSource' @($buddyAI)
  check ($w.FindName('AccountHeading').Text -match '0 个') 'cross-provider leak'
  call $manager 'Select' @($t.GetField('Custom',$stat).GetValue($null))
  call $manager 'NewManual' @()
  $manager.FindName('Alias').Text='示例账号'
  $manager.FindName('Amount').Text='101'
  call $manager 'Commit' @($null,$null)
  check ($manager.FindName('Error').Text -match '100') 'bad percent accepted'
  call $manager 'Finish' @()
  call $homePage 'PlansChanged' @()
  check ($homePage.FindName('PlanRows').Children.Count -ge 2) 'popup cards missing'
  'PASS: calendar A/B, provider navigation, add editor validation and home cards'
}finally{$manager.Close();$w.Close();$homePage.Close()}
