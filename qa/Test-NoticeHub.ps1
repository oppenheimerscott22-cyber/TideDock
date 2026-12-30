#requires -Version 7.6
# In-memory bridge and actual WPF controls. No App.Run, Windows notifications,
# real chat logs, shell settings, network requests or user input.
param([string]$Dll=(Join-Path $PSScriptRoot '..\app\Island\AI-Island.dll'),[string]$AppPath)
$ErrorActionPreference='Stop'
$Dll=(Get-Item -LiteralPath $Dll).FullName
if(!$AppPath){
    $AppPath=Split-Path (Split-Path $Dll)
    if(Test-Path "$AppPath\Dock\TideDock.dll"){$AppPath=Join-Path $AppPath 'Dock'}
}
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase,System.Windows.Forms
$panels=[Reflection.Assembly]::LoadFrom((Join-Path $AppPath 'TideDock.Panels.dll'))
$dock=[Reflection.Assembly]::LoadFrom((Join-Path $AppPath 'TideDock.dll'))
$island=[Reflection.Assembly]::LoadFrom($Dll)
$i=[Reflection.BindingFlags]'Instance,NonPublic,Public'
$s=[Reflection.BindingFlags]'Static,NonPublic,Public'
$ap=$dock.GetType('TideDock.App',$true)
$app=[Activator]::CreateInstance($ap,$true)
$app.ShutdownMode='OnExplicitShutdown'
$api=$island.GetType('AI_Island.App',$true).GetMethod('ConnectNotices',$s)
$publish=$ap.GetMethod('UpdateNotices',$i).CreateDelegate($api.GetParameters()[0].ParameterType,$app)
$script:opens=0
$open=[Action]{$script:opens++}
$activate=[Func[string,bool]]{param($source) $false}
$action=$api.Invoke($null,@($publish,$open,$activate))
$bridge=$dock.GetType('TideDock.Services.IslandHost',$true)
$embedded=$bridge.GetConstructors()[0].Invoke(@($app.Dispatcher,$null,$null))
$bridge.GetProperty('NoticeAction',$i).SetValue($embedded,$action)
$ap.GetField('island',$i).SetValue($app,$embedded)
$pop=$island.GetType('AI_Island.Views.MsgPopupWindow',$true)
$create=$island.GetType('AI_Island.Services.Bubble',$true).GetConstructors()[0]
function Check($ok,[string]$why){if(!$ok){throw $why}}
function field($obj,$name){$obj.GetType().GetField($name,$i).GetValue($obj)}
function record($kind,$title,$body,$urgent=$false){
    $card=$create.Invoke(@($kind,$title,$body,'!',$open,'',6000,[double]-1,$null,$urgent))
    $pop.GetMethod('Remember',$s).Invoke($null,@($card))
}
$panel=[Activator]::CreateInstance($panels.GetType('TideDock.Panels.DesktopPanel',$true),@(2,[Action]{},[Action[int]]{}))
$sample=$null
try{
    $pop.GetMethod('SetPrivacy',$s).Invoke($null,@($true))
    $null=record 'im' '微信 · 示例' '示例信息'
    $null=record 'im' '微信 · 范例' '示例信息二'
    $null=record 'reset' 'Codex · 测试账号 · 重置预告' '额度到账演示' $true
    $messages=$ap.GetField('messages',$i).GetValue($app)
    Check ($messages.Length -eq 3 -and $messages[0].Item7 -and $messages[1].Rest.Item1) 'projection or privacy'
    Check ($messages[0].Item2 -eq 'Codex · 重置预告') 'masked reset contained account or lost event type'
    $panel.SetNotices($messages,$action)
    $stage=field $panel stage
    $stage.Measure([Windows.Size]::new(814,692))
    $stage.Arrange([Windows.Rect]::new(0,0,814,692))
    $stage.UpdateLayout()
    $list=field $panel noticeRows
    Check ($list.Children.Count -eq 3 -and $list.ActualWidth -gt 170 -and (field $panel noticeTitle).Text -match '3') 'notification panel geometry'
    $appInfo=$dock.GetType('TideDock.Services.DockApp',$true).GetConstructors()[0].Invoke(@('example','weixin','微信',$null,[IntPtr[]]@(),[double]0.62))
    $badge=$ap.GetMethod('Badge',$s)
    Check ($badge.Invoke($null,@($appInfo)) -eq 2) 'unread badge'
    $bar=$dock.GetType('TideDock.Views.TideBar',$true)
    $drawing=[Windows.Media.DrawingVisual]::new()
    $dc=$drawing.RenderOpen()
    $bar.GetMethod('DrawNotice',$s).Invoke($null,@($dc,$appInfo,[double]8,[double]9,[double]34,[double]46,[double]1))
    $dc.Close()
    Check ($drawing.Drawing.Children.Count -ge 3) 'progress arc or count visual missing'
    $read=$list.Children[1].Children[1]
    $read.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    Check ($badge.Invoke($null,@($appInfo)) -eq 1) 'read button did not affect dock'
    $q=$pop.GetField('queue',$s).GetValue($null)
    $q.GetType().GetMethod('Add',$i).Invoke($q,@((record 'im' '微信 · 测试' '排队消息'),$false))
    $q.GetType().GetMethod('Add',$i).Invoke($q,@((record 'im' 'QQ · 测试' '其他来源'),$false))
    $ap.GetMethod('ReadNotices',$s).Invoke($null,@($appInfo))
    Check ($badge.Invoke($null,@($appInfo)) -eq 0 -and $q.GetType().GetProperty('Count',$i).GetValue($q) -eq 1) 'source recall crossed applications'
    $action.Invoke(0,'clear')
    Check ($q.GetType().GetProperty('Count',$i).GetValue($q) -eq 0) 'cleared notification could replay'
    Check ((field $app messages).Count -eq 1 -and $badge.Invoke($null,@($appInfo)) -eq 0) 'clear discarded priority or stale badge'
    $action.Invoke($messages[0].Item1,'open')
    Check ($script:opens -eq 1 -and !$ap.GetField('messages',$i).GetValue($app)[0].Item6) 'open/confirm did not pass to island'
    'PASS: embedded bridge, clock notification controls, unread badge, progress arc, confirm / clear / open'
    $feedType=$island.GetType('AI_Island.Services.AgentActivityFeed',$true)
    $tmp=Join-Path ([IO.Path]::GetTempPath()) ('Tide-notice-fixture-'+[Guid]::NewGuid().ToString('N'))
    $null=[IO.Directory]::CreateDirectory($tmp)
    $sample=Join-Path $tmp 'session.v3.jsonl'
    $feed=$feedType.GetConstructors()[0].Invoke(@([string]$tmp))
    $island.GetType('AI_Island.SuiteLink',$true).GetField('Tasks',$s).SetValue($null,$true)
    $script:result=[Collections.Generic.List[string]]::new()
    $feedType.GetField('Completed',$i).SetValue($feed,[Action[string,string,int]]{param($agent,$text,$key)$script:result.Add($agent+' '+$text)})
    $script:stamp=[DateTimeOffset]::UtcNow.AddSeconds(1)
    function line($type,$data){
        $script:stamp=$script:stamp.AddMilliseconds(300)
        [IO.File]::AppendAllText($sample,(@{type=$type;timestamp=$stamp.ToString('O');data=$data}|ConvertTo-Json -Depth 9 -Compress)+[Environment]::NewLine)
    }
    function tail{$feedType.GetMethod('Tail',$i).Invoke($feed,@([string]$sample,'DSH'))}
    line 'turn/start' @{}
    line 'user/message' @{content='never pass this'}
    line 'assistant/message' @{message=@{id='one';role='assistant';content=@(@{type='thinking';text='never include'},@{type='text';text='已完成演示任务'})};usage=@{outputTokens=48}}
    tail
    $snap=$feedType.GetMethod('Snapshot',$i).Invoke($feed,@($stamp.UtcDateTime))
    Check ($snap.Length -eq 1 -and $snap[0].GetType().GetProperty('Output',$i).GetValue($snap[0]) -eq 48 -and $script:result.Count -eq 0) 'wrong running sample'
    line 'turn/end' @{}
    line 'turn/start' @{}
    line 'turn/cancel' @{}
    tail;tail
    Check ($script:result.Count -eq 1 -and $script:result[0] -eq 'DSH 已完成演示任务') 'DSH completed/aborted/dedup or summary'
    line 'turn/start' @{}
    line 'assistant/message' @{message=@{id='two';role='assistant';content='token=synthetic-secret'};usage=@{outputTokens=3}}
    line 'turn/end' @{}
    tail
    Check ($script:result.Count -eq 2 -and $script:result[1] -notmatch 'synthetic|secret') 'sensitive text in DSH summary'
    'PASS: DSH live output count, end-only summary, no user/tool text, cancellation, sensitive result filter'
}finally{
    $panel.Close()
    if($sample -and (Test-Path -LiteralPath $sample)){
        [IO.File]::Delete($sample)
        [IO.Directory]::Delete($tmp,$false)
    }
}
