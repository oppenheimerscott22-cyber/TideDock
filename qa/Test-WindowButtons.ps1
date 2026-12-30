#requires -Version 7.6
# Run in a fresh pwsh -NoProfile -STA process. No SendInput. Block commands by
# default; real Click handlers run only for explicitly named local UI transitions.
param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'),[switch]$Dock)
$ErrorActionPreference='Stop'
if([threading.thread]::CurrentThread.ApartmentState -ne 'STA'){throw 'Use pwsh -STA'}
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$AppPath=(gi $AppPath).FullName
$lib=[Reflection.Assembly]::LoadFrom("$AppPath\Island\AI-Island.dll")
$ins=[Reflection.BindingFlags]'Instance,NonPublic,Public'
$stat=[Reflection.BindingFlags]'Static,NonPublic,Public'
$outside=$lib.GetType('AI_Island.Views.PopupPageWindow',$true).GetMethod('TargetOutsideBranch',$stat)
function Check($condition,$message){if(!$condition){throw $message}}
function Window([string]$name,[object[]]$argv=@()){
    $lib.GetType("AI_Island.Views.$name",$true).GetConstructors($ins)[0].Invoke($argv)
}
function Field($w,[string]$name){$w.GetType().GetField($name,$ins).GetValue($w)}
function Call($w,[string]$name,[object[]]$argv=@()){
    $w.GetType().GetMethod($name,($ins -bor [Reflection.BindingFlags]::DeclaredOnly)).Invoke($w,$argv)
}
function Handle($w){[Windows.Interop.WindowInteropHelper]::new($w).EnsureHandle()}
function CreateSurface($w){
    # Pendant hooks require an attached PresentationSource, not just EnsureHandle.
    $w.ShowActivated=$false;$w.ShowInTaskbar=$false;$w.Opacity=0
    $w.WindowStartupLocation='Manual';$w.Left=-18000;$w.Top=-17000
    $w.Show();$w.Hide()
}
function Layout($w,[int]$width,[int]$height){
    $w.ShowActivated=$false
    $w.WindowStartupLocation='Manual'
    $w.Left=-18000;$w.Top=-17000
    $w.Width=$width;$w.Height=$height
    [void](Handle $w)
    $w.Content.Measure([Windows.Size]::new($width,$height))
    $w.Content.Arrange([Windows.Rect]::new(0,0,$width,$height))
    $w.Content.UpdateLayout()
}
function Controls($node){
    if(!$node -or !$visited.Add($node)){return}
    if($node -is [Windows.Controls.Button] -or $node -is [Windows.Controls.Primitives.ToggleButton] -or
        $node -is [Windows.Documents.Hyperlink] -or $node -is [Windows.Controls.ComboBox] -or
        $node -is [Windows.Controls.TextBox]){$node;return}
    if($node -is [Windows.Media.Visual]){
        for($i=0;$i -lt [Windows.Media.VisualTreeHelper]::GetChildrenCount($node);$i++){
            Controls ([Windows.Media.VisualTreeHelper]::GetChild($node,$i))
        }
    }
    # Include inactive tabs and collapsed menus as routing tests, not visible hit tests.
    foreach($child in [Windows.LogicalTreeHelper]::GetChildren($node)){
        if($child -is [Windows.DependencyObject]){Controls $child}
    }
}
function AllControls($w){
    $visited=[Collections.Generic.HashSet[Windows.DependencyObject]]::new()
    Controls $w.Content
}
function Press($target,[int]$count){
    $e=[Windows.Input.MouseButtonEventArgs]::new([Windows.Input.Mouse]::PrimaryDevice,[Environment]::TickCount,[Windows.Input.MouseButton]::Left)
    $e.RoutedEvent=[Windows.Input.Mouse]::PreviewMouseDownEvent
    $e.GetType().GetProperty('ClickCount').SetValue($e,$count)
    $target.RaiseEvent($e)
}
$script:blocked=0;$script:real=0;$script:tests=0;$script:passes=0
$script:allowed=$null
# Set Handled at the source, before any application click handler runs.
$guard=[Windows.RoutedEventHandler]{
    param($sender,$e)
    if($sender -eq $script:allowed){$script:real++}
    else{$e.Handled=$true;$script:blocked++}
}
foreach($class in [Windows.Controls.Primitives.ButtonBase],[Windows.Documents.Hyperlink]){
    [Windows.EventManager]::RegisterClassHandler($class,$class::ClickEvent,$guard,$true)
}
function Click($button,[switch]$Execute){
    Check ($null -ne $button) 'Missing button'
    if($Execute){$script:allowed=$button}
    $before=$script:blocked+$script:real
    try{
        $ev=if($button -is [Windows.Documents.Hyperlink]){[Windows.Documents.Hyperlink]::ClickEvent}else{[Windows.Controls.Primitives.ButtonBase]::ClickEvent}
        $button.RaiseEvent([Windows.RoutedEventArgs]::new($ev))
        Check (($script:blocked+$script:real) -gt $before) 'Click did not reach the button guard'
    }finally{$script:allowed=$null}
}
function Branch($w,$label){
    $panel=Handle $w
    $picker=[Windows.Window]::new();$nested=[Windows.Window]::new();$other=[Windows.Window]::new()
    try{
        $picker.Owner=$w;$picker.ShowInTaskbar=$false
        $menu=Handle $picker
        $nested.Owner=$picker;$nested.ShowInTaskbar=$false
        $leaf=Handle $nested
        foreach($h in $panel,$menu,$leaf,[IntPtr]::Zero){
            Check (!$outside.Invoke($null,@($panel,$h))) "$label closed on internal target"
        }
        Check ($outside.Invoke($null,@($menu,$panel))) "$label picker did not let go"
        Check ($outside.Invoke($null,@($panel,(Handle $other)))) "$label swallowed outside click"
    }finally{$nested.Close();$picker.Close();$other.Close()}
    $script:passes++
}
function Exercise($w,$label,[int]$width,[int]$height,$subtree=$null){
    Layout $w $width $height
    $visited=[Collections.Generic.HashSet[Windows.DependencyObject]]::new()
    if($subtree){$controls=@(Controls $subtree)}else{$controls=@(AllControls $w)}
    Check ($controls.Count -gt 0) "$label missing controls"
    $script:received=0
    $stop=[Windows.Input.MouseButtonEventHandler]{param($s,$e)$script:received++;$e.Handled=$true}
    $w.AddHandler([Windows.Input.Mouse]::PreviewMouseDownEvent,$stop,$true)
    $buttons=0
    $handle=Handle $w
    try{
        foreach($c in $controls){
            $parent=[Windows.Window]::GetWindow($c)
            Check ($parent -eq $w) "$label detached control $($c.Name)"
            Check (!$outside.Invoke($null,@($handle,(Handle $parent)))) "$label treated as outside"
            $received=$script:received
            foreach($count in 1,2,3){Press $c $count}
            Check ($script:received -eq ($received+3)) "$label lost pointer route $($c.Name)"
            if($c -is [Windows.Controls.Primitives.ButtonBase] -or $c -is [Windows.Documents.Hyperlink]){
                Click $c
                $buttons++
            }
            foreach($f in '_closing','_retracting','closing','dead'){
                $flag=$w.GetType().GetField($f,$ins)
                if($flag -and $flag.FieldType -eq [bool]){Check (!$flag.GetValue($w)) "$label began closing on $($c.Name)"}
            }
            Check ([Windows.Interop.WindowInteropHelper]::new($w).Handle -eq $handle) "$label lost window"
        }
    }finally{$w.RemoveHandler([Windows.Input.Mouse]::PreviewMouseDownEvent,$stop)}
    $script:tests+=$controls.Count
    "PASS $label : $buttons buttons/links, $($controls.Count-$buttons) fields/pickers"
}
function ByLabel($w,[string]$title){
    AllControls $w | Where-Object {$_ -is [Windows.Controls.Button] -and $_.Content -eq $title} | Select-Object -First 1
}
function QuickNav([string]$title){
    $nav=@(AllControls $win | Where-Object {$_ -is [Windows.Controls.Button] -and [Windows.Automation.AutomationProperties]::GetName($_) -eq $title})
    Check ($nav.Count -eq 1) "Missing unique quick navigation: $title"
    Click $nav[0] -Execute
}
function CheckTitle($w){
    $title=$w.FindName('DragArea')
    Press $title 2
    Check (!(Field $w _closing)) 'Double click closed panel'
    Press $title 3
    Check (Field $w _closing) 'Title triple click did not close panel'
}

function MockAccounts {
    # Only the in-memory model in this fresh test process. Never start the provider.
    $type=$lib.GetType('AI_Island.Services.AccountResetService')
    $codex=$type.GetField('Codex',$stat).GetValue($null)
    $now=[DateTimeOffset]::UtcNow
    $future=$now.AddHours(4).ToUnixTimeSeconds()
    $records=[Array]::CreateInstance($lib.GetType('AI_Island.Services.AccountResetSnapshot'),2)
    foreach($idx in 0,1){
        $user=[Text.Json.JsonSerializer]::Deserialize((@{account=@{type='chatgpt';email="fixture$idx@test.invalid";planType='pro';accountId="panel$idx"}}|ConvertTo-Json -Compress),[Text.Json.JsonElement])
        $limits=[Text.Json.JsonSerializer]::Deserialize((@{rateLimits=@{primary=@{windowDurationMins=300;resetsAt=$future;usedPercent=30+$idx}}}|ConvertTo-Json -Depth 6 -Compress),[Text.Json.JsonElement])
        $records[$idx]=$type.GetMethod('BuildRead',$stat).Invoke($null,@($user,$limits,$user,$now)).Snapshot
        Check ($null -ne $records[$idx]) 'Synthetic account fixture'
    }
    $type.GetProperty('Accounts',$ins).SetValue($codex,$records)
    $type.GetProperty('CurrentKey',$ins).SetValue($codex,$records[0].AccountKey)
}
if(!$Dock){
    $app=[AI_Island.App]::new()
    $app.ShutdownMode='OnExplicitShutdown'
    $app.InitializeComponent()
    MockAccounts
    foreach($name in 'CourseWindow','ScheduleWindow','PerfPanelWindow','PopupPageWindow','ResetCalendarWindow','PlanWindow','TokenWindow'){
        $w=Window $name
        try{
            Branch $w $name
            switch($name){
                'CourseWindow' {
                    Exercise $w $name 1000 640
                    $weeks=$w.FindName('WeekBox')
                    Check ($weeks.Items.Count -eq 21) 'Missing week choices'
                    foreach($i in 0..20){$weeks.SelectedIndex=$i;Check ($weeks.SelectedIndex -eq $i) 'Week selection'}
                    CheckTitle $w
                }
                'ScheduleWindow' {
                    Exercise $w $name 420 520
                    Check (!(Field $w _selectedId) -and !$w.FindName('InpTitle').Text) 'Schedule fixture not empty'
                    foreach($caption in '＋ 添加','✓ 完成/未完成','🗑 删除'){Click (ByLabel $w $caption) -Execute}
                    CheckTitle $w
                }
                'PerfPanelWindow' {
                    Layout $w 380 620
                    CheckTitle $w
                    'PASS PerfPanelWindow title double/triple'
                }
                'PopupPageWindow' {
                    Call $w PlansChanged
                    Exercise $w $name 470 850
                    Click $w.FindName('PlanTab') -Execute
                    Click $w.FindName('MoneyTab') -Execute
                    Click $w.FindName('BtnLocate') -Execute
                    Check ($w.FindName('LocateRow').Visibility -eq 'Visible') 'Location editor'
                    Click (ByLabel $w '取消') -Execute
                    Check ($w.FindName('LocateRow').Visibility -eq 'Collapsed') 'Location return'
                }
                'ResetCalendarWindow' {
                    Exercise $w $name 504 724
                    foreach($id in 'AntigravityPageButton','CodexPageButton'){
                        Click $w.FindName($id) -Execute
                        foreach($caption in '‹','›','今天','最近公告'){Click (ByLabel $w $caption) -Execute}
                        $days=$w.FindName('Days').Children
                        $n=@($days | Where-Object {$_ -is [Windows.Controls.Button]}).Count
                        Check ($n -ge 28) 'Missing day buttons'
                        for($i=0;$i -lt $n;$i++){
                            $current=@($days | Where-Object {$_ -is [Windows.Controls.Button]})
                            Click $current[$i] -Execute
                        }
                        Check (!(Field $w _retracting)) 'Calendar closed'
                        "PASS $id : $n day clicks and month navigation"
                    }
                }
                'PlanWindow' {
                    Call $w Render
                    Call $w NewManual
                    Exercise $w $name 474 620
                    Click $w.FindName('Display') -Execute
                    Click (ByLabel $w '取消') -Execute
                    Check ($w.FindName('Editor').Visibility -eq 'Collapsed') 'Account editor return'
                }
                'TokenWindow' {
                    Call $w Render
                    Exercise $w $name 940 876
                    Click $w.FindName('Mode') -Execute
                    Click $w.FindName('Mode') -Execute
                    Click $w.FindName('Agents').Children[0] -Execute
                    Click $w.FindName('Agents').Children[0] -Execute
                    Check ((Field $w filter) -eq -1) 'Agent return'
                }
            }
        }finally{$w.Close()}
    }
    $isle=[AI_Island.Views.IslandWindow]::new()
    [void](Handle $isle)
    try{
        Check (!$lib.GetType('AI_Island.Views.LinkWindow').GetMethod('GetCursorPos',$stat)) 'Do not instantiate legacy active LinkWindow'
        $link=Window LinkWindow @($isle,[Action[string]]{},[Action]{})
        try{
            Check (!(Field $link timer).IsEnabled) 'Unexpected live connection'
            Branch $link LinkWindow
            Exercise $link LinkWindow 464 660
            $expander=ByLabel $link '离线备用 · 仅限浏览器'
            Click $expander -Execute
            Click $expander -Execute
            Check (!(Field $link closing) -and !(Field $link timer).IsEnabled) 'Unexpected connection or close'
        }finally{$link.Close()}
        $shelf=Field $isle _shelf
        $shelf.GetType().GetField('Staged',$ins).GetValue($shelf).Add('X:\fixture.txt')
        $shelf.GetType().GetField('Recent',$ins).GetValue($shelf).Add([ValueTuple[string,long]]::new('X:\new.txt',[long]::MaxValue))
        $drawer=Window FileDrawer @($isle,$shelf,[Action]{},$null)
        try{
            Call $drawer Refresh
            Branch $drawer FileDrawer
            Exercise $drawer FileDrawer 360 450
            Check (!$outside.Invoke($null,@((Handle $isle),(Handle $drawer)))) 'Island file drawer detached'
        }finally{$drawer.Close()}
        $lyrics=Window LyricPendant @($isle)
        try{
            CreateSurface $lyrics
            Branch $lyrics LyricPendant
            Exercise $lyrics LyricPendant 450 150
        }finally{$lyrics.Close()}
        $media=$lib.GetType('AI_Island.Services.MediaCard').GetConstructors()[0].Invoke(@('test','song','artist',$true,$true,$true,$true,$null))
        $video=Window DouyinDrawer @($isle,[Windows.Controls.ContentControl]::new(),$media)
        try{
            Branch $video DouyinDrawer
            Exercise $video DouyinDrawer 440 174
        }finally{$video.Close()}
        $bubble=$lib.GetType('AI_Island.Services.Bubble').GetConstructors()[0].Invoke(@('media','test','text','*',$null,'media',5000,[double]-1,$media,$false))
        $msg=Window MsgPopupWindow @($bubble)
        try{
            CreateSurface $msg
            Branch $msg MsgPopupWindow
            Exercise $msg MsgPopupWindow 420 124
        }finally{$msg.Close()}
    }finally{$isle.Close()}
    # Keep all glass choice windows invisible and non-activating in this fixture process.
    $style=[Windows.Style]::new([Windows.Window])
    $style.Setters.Add([Windows.Setter]::new([Windows.Window]::ShowActivatedProperty,$false))
    $style.Setters.Add([Windows.Setter]::new([Windows.Window]::OpacityProperty,[double]0))
    $style.Setters.Add([Windows.Setter]::new([Windows.Window]::IsHitTestVisibleProperty,$false))
    $app.Resources[[Windows.Window]]=$style
    $sample=[Windows.Window]::new()
    $sample.BeginInit();$sample.EndInit()
    if($sample.ShowActivated -or $sample.Opacity -ne 0 -or $sample.IsHitTestVisible){throw 'Hidden window style was not applied'}
    $sample.Close()

    function Choices($hostWin,$open,[string]$case,[switch]$SelectAll){
        $n=0
        do{
            if($open -is [scriptblock]){$button=& $open}else{$button=$open}
            Click $button -Execute
            Check ($hostWin.OwnedWindows.Count -eq 1) "$case missing owned menu"
            $picker=$hostWin.OwnedWindows[0]
            try{
                Check (!$picker.ShowActivated -and $picker.Opacity -eq 0 -and !$picker.IsHitTestVisible) "$case menu not isolated"
                Check (!$outside.Invoke($null,@((Handle $hostWin),(Handle $picker)))) "$case treated picker as outside"
                Check ($outside.Invoke($null,@((Handle $picker),(Handle $hostWin)))) "$case wrong reverse ownership"
                $opts=@(AllControls $picker | Where-Object {$_ -is [Windows.Controls.Button]})
                Check ($opts.Count -gt 0) "$case no options"
                if(!$n){
                    Exercise $picker $case 320 480
                    $total=$opts.Count
                }
                if(!$SelectAll){break}
                Click $opts[$n] -Execute
                Check (!$picker.IsVisible -and $hostWin.IsVisible -and $hostWin.OwnedWindows.Count -eq 0) "$case option $n closed parent"
                if($case -eq 'Token.Agent'){
                    $expected=if($n -eq 0){-1}elseif($n -eq 1){-2}else{$n-2}
                    Check ((Field $hostWin filter) -eq $expected) "Wrong agent $n"
                }
                if($case -eq 'Token.Time'){Check ((Field $hostWin range) -eq $n) "Wrong time $n"}
                $n++
            }finally{if($picker.IsVisible){$picker.Close()}}
        }while($n -lt $total)
        Check ($hostWin.IsVisible) "$case parent dismissed"
        if($n){"PASS $case : $n selections, parent retained"}
    }
    foreach($kind in 'TokenWindow','ResetCalendarWindow','PlanWindow'){
        $page=Window $kind
        try{
            if($kind -eq 'TokenWindow'){
                # Do not start a local log scan.
                $page.GetType().GetField('busy',$ins).SetValue($page,$true)
                Call $page Render
            }
            $page.ShowActivated=$false;$page.Opacity=0;$page.IsHitTestVisible=$false
            $page.WindowStartupLocation='Manual';$page.Left=-18000;$page.Top=-17000
            $page.Show();$page.UpdateLayout()
            switch($kind){
                'TokenWindow'{
                    Choices $page $page.FindName('Provider') 'Token.Agent' -SelectAll
                    Choices $page $page.FindName('Period') 'Token.Time' -SelectAll
                    Choices $page $page.FindName('DshPath') 'Token.Directory'
                }
                'ResetCalendarWindow'{
                    foreach($side in 0,1){
                        # Render replaces both slot templates after a selection.
                        Choices $page {
                            $page.UpdateLayout()
                            $slot=AllControls $page | Where-Object {$_ -is [Windows.Controls.Button] -and $_.DataContext -and $_.DataContext.GetType().Name -eq 'AccountTile' -and $_.DataContext.Side -eq $side} | Select-Object -First 1
                            Check ($slot -and !$slot.DataContext.Empty -and $slot.IsEnabled) 'Missing comparison button'
                            $slot
                        } "Calendar.Account$side" -SelectAll
                    }
                    Choices $page $page.FindName('MorePage') 'Calendar.Agent' -SelectAll
                    Check (!(Field $page _retracting)) 'Calendar started retracting'
                }
                'PlanWindow'{
                    Call $page Render
                    Choices $page $page.FindName('Source') 'Plan.Agent'
                    Choices $page $page.FindName('Add') 'Plan.Add'
                    Call $page NewManual
                    $page.UpdateLayout()
                    Choices $page $page.FindName('Unit') 'Plan.Unit' -SelectAll
                }
            }
        }finally{$page.Close()}
    }
}else{
    $app=[Windows.Application]::new()
    $app.ShutdownMode='OnExplicitShutdown'
    $panels=[Reflection.Assembly]::LoadFrom("$AppPath\TideDock.Panels.dll")
    $dockLib=[Reflection.Assembly]::LoadFrom("$AppPath\TideDock.dll")
    $panel=$panels.GetType('TideDock.Panels.DesktopPanel',$true)
    $old=[Threading.SynchronizationContext]::Current
    [Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
    try{
        foreach($page in 0..2){
            $win=[Activator]::CreateInstance($panel,@($page,[Action]{},[Action[int]]{}))
            try{
                $label=@('Files','Start','Notifications')[$page]
                $width=[int]$win.Width;$height=[int]$win.Height
                if($page -eq 1){
                    # The initial Start frame is only a placeholder; wait for the catalog.
                    $deadline=[Environment]::TickCount64+20000
                    do{
                        $frame=[Windows.Threading.DispatcherFrame]::new()
                        [void]$win.Dispatcher.BeginInvoke([Windows.Threading.DispatcherPriority]::ApplicationIdle,[action]{$frame.Continue=$false})
                        [Windows.Threading.Dispatcher]::PushFrame($frame)
                        $list=(Field $win stage).Children[0].Child.Children[1].Content
                        $ready=@($list.Children|Where-Object {$_ -is [Windows.Controls.Grid] -and $_.Children[0].Text -eq '全部'}).Count
                        if($ready){break}
                        Start-Sleep -Milliseconds 50
                    }while([Environment]::TickCount64 -lt $deadline)
                    Check $ready 'No Start catalog'
                }
                Exercise $win $label $width $height
                if($page -eq 0){
                    $win.ConfigureWorkspace([IO.Path]::Combine([IO.Path]::GetTempPath(),[Guid]::NewGuid().ToString('N')))
                    $shell=(Field $win stage).Children[0].Child
                    $root=$shell.Children[0]
                    foreach($tool in 'Space','Catalog','Omni','SmartBin'){
                        switch($tool){
                            'Space' {Call $win ShowSpace @($shell,$root,'',[Action[string]]{})}
                            'Catalog' {Call $win ShowCatalog @($shell,$root)}
                            'Omni' {$win.OpenOmni()}
                            'SmartBin' {Call $win ShowSmartBin @($shell,$root)}
                        }
                        $layer=$shell.Children[$shell.Children.Count-1]
                        Check ($root.Visibility -eq 'Hidden' -and $root -ne $layer) "No $tool overlay"
                        Exercise $win $tool $width $height $layer
                        $back=$layer.Children[0].Children[0]
                        Check ([Windows.Automation.AutomationProperties]::GetName($back) -eq '返回文件') 'Wrong back command'
                        Click $back -Execute
                        Check ($root.Visibility -eq 'Visible') "Return from $tool"
                    }
                }elseif($page -eq 1){
                    foreach($mode in '网格视图','列表视图','类别视图'){
                        QuickNav $mode
                        Exercise $win $mode $width $height
                    }
                    QuickNav '电源：锁定、睡眠、关机或重启'
                    Exercise $win 'Power menu' $width $height (Field $win powerLayer)
                    QuickNav '电源：锁定、睡眠、关机或重启'
                    Check (!$win.GetType().GetProperty('PowerOpen',$ins).GetValue($win)) 'Power toggle'
                }
                Check (!(Call $win LeaveDue @($true,$false,[long]10))) 'Inside panel'
                Check (!(Call $win LeaveDue @($false,$true,[long]300))) 'Busy pointer'
            }finally{$win.Close()}
        }
        $quick=[Activator]::CreateInstance($dockLib.GetType('TideDock.Views.TideQuick',$true),$true)
        $win=Field $quick window
        try{
            Exercise $win 'Quick page 1' 362 390
            QuickNav '下一页'
            Exercise $win 'Quick page 2' 362 390
            QuickNav '上一页'
            foreach($detail in 'Wi-Fi · 详细信息','蓝牙 · 详细信息','辅助功能','选择声音输出设备'){
                QuickNav $detail
                Check ($null -ne (Field $quick detail)) "Missing page: $detail"
                Exercise $win $detail 362 390
                QuickNav '返回快速设置'
                Check ($null -eq (Field $quick detail)) "Back failed from $detail"
            }
            Check (!(Field $quick writingVolume) -and !(Field $quick writingLight)) 'Unexpected hardware write'
        }finally{$win.Close()}
    }finally{[Threading.SynchronizationContext]::SetSynchronizationContext($old)}
}
"PASS controls=$script:tests guardedClicks=$script:blocked localClicks=$script:real ownershipCases=$script:passes"
