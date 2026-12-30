# Pure routing + isolated HKCU fixture. Never write to the real Windows sender branch.
param([string]$Dll=(Join-Path $PSScriptRoot '..\app\Island\AI-Island.dll'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$lib=[Reflection.Assembly]::LoadFrom((Get-Item $Dll).FullName)
$flags=[Reflection.BindingFlags]'Static,NonPublic'
$lease=$lib.GetType('TideNotices.BannerLease',$true)
$category=$lease.GetMethod('Category',$flags)
$recover=$lease.GetMethod('RestoreOwned',$flags)
$refresh=$lease.GetMethod('Refresh',[Reflection.BindingFlags]'Instance,NonPublic')
$ready=$lib.GetType('AI_Island.Services.NoticeRelay',$true).GetMethod('Ready',$flags)
$sender=$lib.GetType('AI_Island.Services.DockBubbleSignals',$true).GetMethod('Sender',$flags)
$details=$lease.GetMethod('Summary',$flags)
$gpt='OpenAI.Codex_2p2nqsd0c76g0!App'
$cases=@{
  'AI 助手'=@($gpt,'OpenAI.ChatGPT-Desktop_2p2nqsd0c76g0!ChatGPT','WorkBuddy.WorkBuddy','WorkBuddy.WorkBuddyAI','electron.app.Antigravity','ByteDance.TraeCN','com.google.gemini.windows','com.moonshot.kimichat','Claude')
  '即时消息'=@('QQ','Tencent.Weixin','TelegramDesktop','com.squirrel.Discord.Discord','5319275A.WhatsAppDesktop_abc!App')
  '协作'=@('MSTeams_8wekyb3d8bbwe!MSTeams','com.squirrel.slack.slack','DingTalk','Feishu','WXWork')
  '邮件办公'=@('Microsoft.OutlookForWindows_8wekyb3d8bbwe!Microsoft.OutlookforWindows','Thunderbird','Microsoft.Office.OUTLOOK.EXE.15','WPS')
  '浏览器'=@('Chrome.LGRZ2SQP','MSEdge.Profile1','FirefoxToast-0033','Quark._crx_example')
  '影音社交'=@('cloudmusic.exe','SpotifyAB.SpotifyMusic_abc!App','com.bilibili.bilibiliPC','QQMusic')
  '文件工具'=@('DeskBox.DeskBox','MegaLimited.MEGAsync','Microsoft.SkyDrive.Desktop','QuarkClouddrive_123456')
  '游戏'=@('Valve.Steam.Client','Microsoft.GamingApp_8wekyb3d8bbwe!App')
  '开发工具'=@('Microsoft.VisualStudioCode','Docker.DockerForWindows.Settings')
}
$count=0
foreach($case in $cases.GetEnumerator()){
 foreach($id in $case.Value){
    if($category.Invoke($null,@($id)) -ne $case.Key){throw "wrong route: $id"}
    $count++
 }
}
foreach($id in 'Windows.Defender.SecurityCenter','Windows.SystemToast.LowDisk','NotifyIconGeneratedAumid_118','Microsoft.WindowsAlarms_abc!App','Microsoft.AAD.BrokerPlugin_abc!App','SystemSettings','SomeOtherChatGPT','Chrome.test\..\QQ',''){
 if($category.Invoke($null,@($id)) -ne ''){throw "unverified sender: $id"}
}
if($sender.Invoke($null,@('',$gpt)) -ne 'ChatGPT' -or $sender.Invoke($null,@('','unknown')) -ne 'Windows 通知'){throw 'missing sender fallback'}
foreach($opt in $false,$true){foreach($surface in $false,$true){foreach($age in -1,0,1,11999,12000,20000){
 $ok=$ready.Invoke($null,@($opt,$surface,[long](30000-$age),30000L))
 if($ok -ne ($opt -and $surface -and $age -ge 0 -and $age -lt 12000)){throw 'listener/surface gate'}
}}}
"PASS $count sender samples / $($cases.Count) groups, protected channels, 24 visibility and heartbeat gates"
$q=[Activator]::CreateInstance($lib.GetType('AI_Island.Services.BubbleQueue',$true))
$ctor=$lib.GetType('AI_Island.Services.Bubble',$true).GetConstructors()[0]
$accept=$q.GetType().GetMethod('Accept',[Reflection.BindingFlags]'NonPublic,Instance')
function AcceptCard($kind,$title,$body,[long]$at){
 $card=$ctor.Invoke(@($kind,$title,$body,'!',$null,'',5000,[double]-1,$null,$false))
 $accept.Invoke($q,@($card,$at))
}
if(!(AcceptCard 'agent' 'Codex · 任务完成' '已完成本轮示例任务' 100) -or
   (AcceptCard 'toast' 'ChatGPT' '任务完成 · 已完成本轮示例任务' 110) -or
   !(AcceptCard 'toast' 'ChatGPT' '请确认新的操作请求' 150) -or
   !(AcceptCard 'toast' 'ChatGPT' '任务完成 · 已完成本轮示例任务' 4200)){throw 'cross-source GPT deduplication'}
'PASS same Codex result deduplicated, distinct approval preserved, repeat after cooldown'
function FromSource($kind,$title,$text,[int]$id,[long]$at){
 $card=$ctor.Invoke(@($kind,$title,$text,'!',$null,'',5000,[double]-1,$null,$false))
 $card.GetType().GetProperty('EventId',[Reflection.BindingFlags]'NonPublic,Instance').SetValue($card,$id)
 $accept.Invoke($q,@($card,$at))
}
foreach($id in 1,2){
 if(!(FromSource 'agent' 'Codex · 任务完成' '两个不同任务的相同摘要' $id (5000+$id))){throw 'distinct threads merged'}
}
foreach($id in 8,9){
 if(FromSource 'toast' 'ChatGPT' '任务完成 · 两个不同任务的相同摘要' $id (5100+$id)){throw 'duplicate task pair'}
 if(!(FromSource 'toast' '应用' '操作成功' $id (5200+$id))){throw 'independent toast dropped'}
 if(FromSource 'toast' '应用' '操作成功' $id (5300+$id)){throw 'same OS event repeated'}
}
if(!(FromSource 'toast' 'Codex' '任务完成 · 完成另一项测试任务了' 121 6100) -or
   (FromSource 'agent' 'Codex · 任务完成' '完成另一项测试任务了' 138 6240)){throw 'reverse order duplicate'}
'PASS same-text distinct origins, one-to-one pairing and reversed delivery'
$qa='Software\TideDock-QA-'+[guid]::NewGuid().ToString('N')
$hive=[Microsoft.Win32.Registry]::CurrentUser
$root=$hive.CreateSubKey($qa)
$dir=$root.CreateSubKey('Software\Microsoft\Windows\CurrentVersion\Notifications\Settings')
$apps=@{}
try{
 $policy=[Activator]::CreateInstance($lease,@($root))
 foreach($id in $gpt,'QQ','Feishu','Chrome.Profile','WorkBuddy.WorkBuddy','WPS','Steam','Windows.Defender.SecurityCenter','NotRecognized','Microsoft.ScreenSketch_8wekyb3d8bbwe!App'){
   $k=$dir.CreateSubKey($id);$apps[$id]=$k
   if($id -ne 'Steam'){$k.SetValue('LastNotificationAddedTime',[long]1234567890123,[Microsoft.Win32.RegistryValueKind]::QWord)}
   $k.SetValue('SoundFile','unchanged')
 }
 $apps['QQ'].SetValue('ShowBanner',1)
 $apps['Feishu'].SetValue('ShowBanner',0)
 $apps['Chrome.Profile'].SetValue('ShowInActionCenter',0)
 $apps['WorkBuddy.WorkBuddy'].SetValue('Enabled',0)
 $apps['Microsoft.ScreenSketch_8wekyb3d8bbwe!App'].SetValue('AllowUrgentNotifications',1)
 if($refresh.Invoke($policy,@()) -ne 3){throw 'wrong active count'}
 foreach($pair in $apps.GetEnumerator()){
   $expected=if($pair.Key -in $gpt,'QQ','Feishu','WPS'){0}else{-1}
   if($pair.Value.GetValue('ShowBanner',-1) -ne $expected){throw "wrong banner: $($pair.Key)"}
 }
 if($recover.Invoke($null,@($root,[int]($PID+100)))){throw 'foreign process released leases'}
 $apps['WPS'].SetValue('ShowBanner',1)
 if($refresh.Invoke($policy,@()) -ne 2 -or $refresh.Invoke($policy,@()) -ne 2){throw 'manual override ignored'}
 if(!$recover.Invoke($null,@($root,[int]$PID))){throw 'recover failed'}
 if($null -ne $apps[$gpt].GetValue('ShowBanner') -or $apps['QQ'].GetValue('ShowBanner') -ne 1 -or
    $apps['Feishu'].GetValue('ShowBanner') -ne 0 -or $apps['WPS'].GetValue('ShowBanner') -ne 1){throw 'restore exact values failed'}
 if($refresh.Invoke($policy,@()) -ne 2){throw 'resume failed'}
 $apps[$gpt].SetValue('ShowInActionCenter',0)
 if($refresh.Invoke($policy,@()) -ne 1 -or $null -ne $apps[$gpt].GetValue('ShowBanner')){throw 'ineligible after user change'}
 if(!$recover.Invoke($null,@($root,0))){throw 'startup recovery'}
 foreach($k in $apps.Values){if($k.GetValue('SoundFile') -ne 'unchanged'){throw 'sound modified'}}
 if($apps['WorkBuddy.WorkBuddy'].GetValue('Enabled') -ne 0 -or $apps['Chrome.Profile'].GetValue('ShowInActionCenter') -ne 0){throw 'preference overwritten'}
 $tray='NotifyIconGeneratedAumid_16555444333222111000'
 $apps[$tray]=$dir.CreateSubKey($tray)
 $apps[$tray].SetValue('LastNotificationAddedTime',[long]1234567890123,[Microsoft.Win32.RegistryValueKind]::QWord)
 $icon=$root.CreateSubKey('Control Panel\NotifyIconSettings\16555444333222111000')
 try{
    $icon.SetValue('ExecutablePath','C:\Fixture\Weixin.exe')
    if($refresh.Invoke($policy,@()) -ne 2){throw 'tray sender not mapped'}
    $view=$details.Invoke($null,@($root))
    if($view -notmatch 'Weixin' -or $view -notmatch 'QQ' -or $view -match 'Fixture|165554|Feishu'){throw "unexpected summary: $view"}
    $icon.SetValue('ExecutablePath','C:\Fixture\unknown.exe')
    if($refresh.Invoke($policy,@()) -ne 1 -or $null -ne $apps[$tray].GetValue('ShowBanner')){throw 'stale tray mapping'}
    if(!$recover.Invoke($null,@($root,[int]$PID)) -or $details.Invoke($null,@($root)) -ne ''){throw 'stale list'}
 }finally{$icon.Dispose()}
 'PASS high-bit tray ID, sender change handback, live list without paths or stale entries'
 'PASS isolated lease: absent / on / off, manual overrides, permission gates, recovery, sound + history'
}finally{
 foreach($k in $apps.Values){$k.Dispose()}
 $dir.Dispose();$root.Dispose()
 if($qa -cmatch '^Software\\TideDock-QA-[a-f0-9]{32}$'){$hive.DeleteSubKeyTree($qa,$false)}
}
