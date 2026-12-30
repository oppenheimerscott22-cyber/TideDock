#requires -Version 7.6
# Real WPF animation clocks, no real player, notifications, music or mouse events.
param([string]$Dll=(Join-Path $PSScriptRoot '..\app\Island\AI-Island.dll'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework,UIAutomationTypes,UIAutomationClient
[Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
$lib=[reflection.assembly]::LoadFrom((gi -LiteralPath $Dll).FullName)
$i=[reflection.bindingflags]'NonPublic,Public,Instance'
$s=[reflection.bindingflags]'NonPublic,Public,Static'
$motion=$lib.GetType('AI_Island.Views.LyricMotion',$true)
$controller=$lib.GetType('AI_Island.Views.LyricConductor',$true)
$pendant=$lib.GetType('AI_Island.Views.LyricPendant',$true)
$media=$lib.GetType('AI_Island.Services.IslandMedia',$true)
$card=$lib.GetType('AI_Island.Services.MediaCard',$true)
function Test($ok,$message){if(!$ok){throw $message}}
function Advance($t){$motion.GetMethod('Advance',$i).Invoke($m,@([double]$t))}
function Age{$motion.GetProperty('Age',$i).GetValue($m)}
foreach($hz in 30,60,144,240){
    foreach($entry in .22,.62,1.03,1.42,3.8){
        $m=[Activator]::CreateInstance($motion)
        $motion.GetMethod('Start',$i).Invoke($m,@($true))
        for($n=0;$n -lt [int]($hz*$entry);$n++){Advance (1/$hz)}
        $original=Age
        $motion.GetMethod('Recall',$i).Invoke($m,@())
        $before=Age
        Test ($before -eq [Math]::Min(1.6,$original)) 'Restarted on exit'
        $ticks=0
        while((Age) -gt 0){
            Advance (1/$hz);$ticks++
            Test ((Age) -lt $before) 'Reverse track failed'
            $before=Age
        }
        Test ($ticks/$hz -le (.80+1.01/$hz)) 'Return duration'
        Test (!$motion.GetProperty('Moving',$i).GetValue($m)) 'Rendering after finish'
        $motion.GetMethod('Resume',$i).Invoke($m,@());Advance (1/$hz)
        Test ((Age) -gt 0) 'Resume failed'
    }
}
'PASS: 20 reverse paths, partial drop, 30/60/144/240 Hz and restart'
if(![Windows.SystemParameters]::ClientAreaAnimation){'Animations off; skipped animation-clock checks';return}
function Tick([int]$ms){
    $frame=[Windows.Threading.DispatcherFrame]::new()
    $timer=[Windows.Threading.DispatcherTimer]::new()
    $timer.Interval=[timespan]::FromMilliseconds($ms)
    $timer.add_Tick({$timer.Stop();$frame.Continue=$false})
    $timer.Start();[Windows.Threading.Dispatcher]::PushFrame($frame)
}
$lib.GetType('AI_Island.SuiteLink',$true).GetField('Agents',$s).SetValue($null,$false)
$w=[AI_Island.Views.IslandWindow]::Ensure()
$t=$w.GetType()
# Do not start normal desktop integrations or expose either test HWND.
$w.remove_Loaded([Windows.RoutedEventHandler]$t.GetMethod('IslandWindow_Loaded',$i).CreateDelegate([Windows.RoutedEventHandler],$w))
$w.Opacity=0;$w.ShowActivated=$false;$w.ShowInTaskbar=$false;$w.Topmost=$false
$w.Left=-12000;$w.Top=-12000
$w.Show();Tick 90
$view=$pendant.GetConstructors($i)[0].Invoke(@($w))
$view.Opacity=0;$view.IsHitTestVisible=$false;$view.Topmost=$false
$controller.GetMethod('Attach',$s).Invoke($null,@())
$controller.GetField('view',$s).SetValue($null,$view)
$media.GetField('enabled',$s).SetValue($null,$true)
$song=$card.GetConstructors()[0].Invoke(@('offline','demo','test',$true,$true,$true,$true,$null))
function Song($item){
    $media.GetField('last',$s).SetValue($null,$item)
    $t.GetMethod('SetMusic',$i).Invoke($w,@($item))
}
function IsMusic{$t.GetProperty('MusicVisible',$i).GetValue($w)}
function IsReturning{$controller.GetProperty('Returning',$s).GetValue($null)}
function Open{$controller.GetMethod('OpenControls',$s).Invoke($null,@($true))}
function Field($name){$t.GetField($name,$i).GetValue($w)}
function ShowDrawer{
    Song $song;Tick 580
    # After a merge an agent may own slot zero. Target the active music cell.
    $found=@($w.FindName('AgentRail').Children | Where-Object {
        $_.IsHitTestVisible -and $_.Content.App -eq '媒体' -and $_.Content.Song.Source -eq 'offline'
    })
    Test ($found.Count -eq 1) 'Missing or duplicate player after a merge'
    $cell=$found[0]
    Test (!$cell.ToolTip) 'Hover tooltip still present'
    $enter=[Windows.Input.MouseEventArgs]::new([Windows.Input.Mouse]::PrimaryDevice,0)
    $enter.RoutedEvent=[Windows.UIElement]::MouseEnterEvent
    $cell.RaiseEvent($enter)
    Tick 270
    Test ($view.IsVisible -and $view.FindName('Plate').ActualHeight -eq 136) 'Not expanded'
}
try{
    ShowDrawer
    $controller.GetMethod('OverLyrics',$s).Invoke($null,@($false));Tick 205
    $controller.GetMethod('OverLyrics',$s).Invoke($null,@($true));Tick 530
    Test ($view.IsVisible -and $view.FindName('Plate').ActualHeight -eq 136) 'Lost hover across chain'
    Song $null;Tick 275
    Test ((IsReturning) -and (IsMusic) -and $view.IsVisible) 'Capsule closed before lyric'
    $m=$pendant.GetField('motion',$i).GetValue($view)
    $a=Age
    Song $song;Tick 210
    Test (!(IsReturning) -and (IsMusic) -and (Age) -gt $a) 'Old return won race'
    Open;Tick 205
    Song $null;Tick 1510
    Test (!(IsReturning) -and !(IsMusic) -and !$view.IsVisible -and (Field '_phase') -eq 0) 'Orphan music'
    'PASS: grace across chain, mid-return resume, lyrics return before capsule, single capsule merge'
    $t.GetField('_working',$i).SetValue($w,[Guid[]]@([Guid]::NewGuid()))
    ShowDrawer
    Song $null;Tick 265
    Test ((IsMusic) -and (Field '_count') -eq 2) 'Lost music or agent during return'
    Tick 1360
    $cells=@($w.FindName('AgentRail').Children|Where-Object IsHitTestVisible|ForEach-Object Content)
    Test (!(IsMusic) -and $cells.Count -eq 1 -and $cells[0].App -eq 'Codex' -and (Field '_span') -eq 0) 'Agent shift after merge'
    'PASS: agent preserved, only music merged, no stale slot'
    ShowDrawer
    $paused=$card.GetConstructors()[0].Invoke(@('offline','demo','test',$false,$true,$true,$true,$null))
    $controller.GetField('enabled',$s).SetValue($null,$true)
    $controller.GetField('song',$s).SetValue($null,$song)
    Song $paused
    $controller.GetMethod('OverLyrics',$s).Invoke($null,@($false));Tick 840
    Test (!$controller.GetProperty('ControlsOpen',$s).GetValue($null) -and $view.FindName('Plate').Height -eq 78 -and (IsMusic)) 'Paused player controls did not fold'
    # Each open player keeps its own capsule when paused. Only a close recalls it.
    Tick 1570
    Test (!(IsReturning) -and (IsMusic) -and (Field '_count') -eq 2 -and !(Field '_song').Playing) 'Pause removed the player or agent'
    Open;Tick 270
    Test ($view.IsVisible -and $view.FindName('Plate').ActualHeight -eq 136) 'Cannot reopen paused player controls'
    Song $null;Tick 225
    Test ((IsReturning) -and (IsMusic)) 'Close after pause skipped reverse'
    Tick 1450
    Test (!$view.IsVisible -and !(IsMusic) -and (Field '_count') -eq 1) 'Closed player remained or took agent with it'
    'PASS: capsule hover, inline collapse, paused player retained, close and reverse before agent-safe merge'
}finally{
    $media.GetField('enabled',$s).SetValue($null,$false)
    $t.GetField('_allowClose',$i).SetValue($w,$true)
    $view.Close();$w.Close()
}
