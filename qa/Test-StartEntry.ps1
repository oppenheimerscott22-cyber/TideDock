param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'),[switch]$CheckPins)
# No keystrokes sent, no hook installed, no external windows clicked or power actions invoked.
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$panels=[Reflection.Assembly]::LoadFrom((Join-Path $AppPath 'TideDock.Panels.dll'))
$dock=[Reflection.Assembly]::LoadFrom((Join-Path $AppPath 'TideDock.dll'))
$t=$dock.GetType('TideDock.Native.StartTap+Gesture',$true)
$private=[Reflection.BindingFlags]'Instance,NonPublic'
$static=[Reflection.BindingFlags]'Static,NonPublic'
$step=$t.GetMethod('Step',$private)
$g=[Activator]::CreateInstance($t,$true)
function CheckKey([int]$vk,[bool]$up,[bool]$modifier,[bool]$expected){
    if($step.Invoke($g,@($vk,$up,$modifier)) -ne $expected){throw "Unexpected result: $vk, up=$up, modified=$modifier"}
}
foreach($win in 91,92){
    CheckKey $win $true $false $false # orphan release
    CheckKey $win $false $false $false
    CheckKey $win $false $false $false # repeat
    CheckKey $win $true $false $true
    CheckKey $win $false $true $false  # Ctrl held first
    CheckKey $win $true $false $false
    CheckKey $win $false $false $false
    CheckKey $win $true $true $false
    foreach($other in 16,17,18,27,32,37,68,69,76,82,83,86,88,90,49,9,190,(183-$win)){
        CheckKey $win $false $false $false
        CheckKey $other $false $false $false
        CheckKey $other $true $false $false
        CheckKey $win $true $false $false
        CheckKey $win $false $false $false
        CheckKey $other $false $false $false
        CheckKey $win $true $false $false
        CheckKey $other $true $false $false
    }
    CheckKey $win $false $false $false
    $t.GetMethod('Reset',$private).Invoke($g,@())
    CheckKey $win $true $false $false
}
'PASS: left/right tap, repeat, modifiers, 18 chords in either release order, suspend'
$p=$panels.GetType('TideDock.Panels.DesktopPanel',$true)
$installed=$p.GetMethod('Installed',$static).Invoke($null,@())
if(!$installed.Count){throw 'Empty Start catalog'}
$sample=[string[]]@($installed[-1].Link,'missing', $installed[0].Link,$installed[-1].Link)
$mapper=$p.GetMethod('MatchPins',$static)
$mapped=$mapper.Invoke($null,@($installed,$sample))
if($mapped.Count -ne 2 -or $mapped[0].Link -ne $sample[0] -or $mapped[1].Link -ne $sample[2]){throw 'Order/missing/duplicates'}
'PASS: installed apps only, pin order, missing and duplicate app IDs'
if(!$CheckPins){return}
$old=[Threading.SynchronizationContext]::Current
[Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
try{
    $panel=[Activator]::CreateInstance($p,@(1,[Action]{},[Action[int]]{}))
    $stage=$p.GetField('stage',$private).GetValue($panel)
    $query=$p.GetField('startSearch',$private).GetValue($panel)
    if(!$query){throw 'No Start search field'}
    $deadline=[DateTime]::UtcNow.AddSeconds(15)
    do{
        $frame=[Windows.Threading.DispatcherFrame]::new()
        $null=$panel.Dispatcher.BeginInvoke([Windows.Threading.DispatcherPriority]::ApplicationIdle,[action]{$frame.Continue=$false})
        [Windows.Threading.Dispatcher]::PushFrame($frame)
        $read=$p.GetField('pinRead',$private).GetValue($panel)
        $root=$stage.Children[0].Child
        $list=$root.Children[1].Content
        $labels=@($list.Children|%{if($_ -is [Windows.Controls.Grid]){$_.Children[0].Text}})
        if($labels -contains '已固定' -or ($read.IsCompleted -and $labels -contains '全部')){break}
        Start-Sleep -Milliseconds 50
    }while([DateTime]::UtcNow -lt $deadline)
    $pins=$read.GetAwaiter().GetResult()
    if($null -eq $pins){throw 'Export unavailable'}
    $resolved=$mapper.Invoke($null,@($installed,$pins))
    if($labels -notcontains '全部' -or ($resolved.Count -gt 0 -and $labels -notcontains '已固定')){throw 'Start sections missing'}
    $power=$root.Children[3].Children[2]
    if([Windows.Automation.AutomationProperties]::GetName($power) -notlike '*关机*'){throw 'Missing power button'}
    # Only toggle the flyout in the unshown panel, never invoke a command.
    $options=$p.GetMethod('PowerOptions',$static).Invoke($null,@())
    $optionType=$options[0].GetType()
    foreach($choice in 'Shutdown','Restart','Hibernate','Sleep','Lock','Settings'){
        $arg=[Enum]::Parse($optionType,$choice)
        $argv=$p.GetMethod('PowerArgs',$static).Invoke($null,@($arg))
        $want=switch($choice){'Shutdown'{'/s /t 0'}'Restart'{'/r /t 0'}'Hibernate'{'/h'}default{''}}
        if(($argv -join ' ') -ne $want){throw "Unexpected arguments: $choice"}
    }
    $opened=$p.GetProperty('PowerOpen',$private)
    $toggle=$p.GetMethod('TogglePower',$private)
    $key=$p.GetMethod('PowerKey',$private)
    $panel.MotionEnabled=$false
    foreach($liquid in $false,$true){
        $panel.LiquidGlass=$liquid
        $query.Text='test'
        $toggle.Invoke($panel,@())
        $stage.Measure([Windows.Size]::new(742,692));$stage.Arrange([Windows.Rect]::new(0,0,742,692))
        $stage.UpdateLayout()
        if(!$opened.GetValue($panel)){throw 'Missing power flyout'}
        $card=$p.GetField('powerCard',$private).GetValue($panel)
        $rows=$p.GetField('powerRows',$private).GetValue($panel)
        $at=$card.TranslatePoint([Windows.Point]::new(0,0),$stage)
        $buttonAt=$power.TranslatePoint([Windows.Point]::new(0,0),$stage)
        if($at.Y -lt 0 -or $at.Y+$card.ActualHeight -gt $buttonAt.Y -or
            [Math]::Abs($at.X+$card.ActualWidth-$buttonAt.X-$power.ActualWidth) -gt 2){throw "Power overlay $at $($card.RenderSize) not above button $buttonAt $($power.RenderSize)"}
        if($rows.Count -ne $options.Count){throw 'Power option count'}
        for($k=0;$k -lt $rows.Count;$k++){
            $label=$p.GetMethod('PowerLabel',$static).Invoke($null,@($options[$k])).Item2
            if([Windows.Automation.AutomationProperties]::GetName($rows[$k]) -ne $label){throw 'Wrong power label'}
        }
        if(!$key.Invoke($panel,@([Windows.Input.Key]::Enter,$true))){throw 'Held Enter passed through'}
        if(!$key.Invoke($panel,@([Windows.Input.Key]::Escape,$false)) -or $opened.GetValue($panel) -or $query.Text -ne 'test'){throw 'Escape should only dismiss the power flyout'}
        $toggle.Invoke($panel,@());$toggle.Invoke($panel,@())
        if($opened.GetValue($panel)){throw 'Repeat press did not dismiss'}
        $query.Clear()
    }
    "PASS: power menu above button, two themes, toggle/Esc, no forced close, options: $($options -join ', ')"
    foreach($mode in 0,1,2){
        $p.GetField('startView',$private).SetValue($panel,$mode)
        $p.GetField('resetStart',$private).GetValue($panel).Invoke()
        $stage.Measure([Windows.Size]::new(742,692));$stage.Arrange([Windows.Rect]::new(0,0,742,692))
        if(!$list.Children.Count -or $power.ActualWidth -lt 36 -or $power.ActualHeight -lt 30){throw "Missing footer in mode $mode"}
    }
    "PASS: WPF sections, power, 3 views; catalog $($installed.Count), mapped $($resolved.Count)/$($pins.Count)"
}finally{
    if($panel){$panel.Close()}
    [Threading.SynchronizationContext]::SetSynchronizationContext($old)
}
