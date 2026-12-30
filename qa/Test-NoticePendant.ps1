#requires -Version 7.6
# Real WPF dispatcher and transforms, hidden test HWNDs. No player, OS
# notifications, desktop sampling, clipboard or actual user inputs.
param([string]$Dll=(Join-Path $PSScriptRoot '..\app\Island\AI-Island.dll'),[string]$RenderTo)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework,UIAutomationTypes,UIAutomationClient
[Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
$lib=[Reflection.Assembly]::LoadFrom((Get-Item -LiteralPath $Dll).FullName)
$i=[Reflection.BindingFlags]'NonPublic,Public,Instance'
$s=[Reflection.BindingFlags]'NonPublic,Public,Static'
$popup=$lib.GetType('AI_Island.Views.MsgPopupWindow',$true)
$pendant=$lib.GetType('AI_Island.Views.LyricPendant',$true)
$controller=$lib.GetType('AI_Island.Views.LyricConductor',$true)
$bubble=$lib.GetType('AI_Island.Services.Bubble',$true).GetConstructors()[0]
$app=[Windows.Application]::new()
$app.ShutdownMode='OnExplicitShutdown'
function Test($ok,$reason){if(!$ok){throw $reason}}
function Field($obj,$key){$obj.GetType().GetField($key,$i).GetValue($obj)}
function InvokeView($obj,$key,[object[]]$values=@()){$obj.GetType().GetMethod($key,$i).Invoke($obj,$values)}
function Prop($obj,$key){$obj.GetType().GetProperty($key,$i).GetValue($obj)}
function Current{$popup.GetField('current',$s).GetValue($null)}
function Lower{$popup.GetField('lower',$s).GetValue($null)}
function StopStack{$popup.GetMethod('StopAll',$s).Invoke($null,@())}
function SendCard($kind,$title,$text,$key,[double]$progress=-1){
    $item=$bubble.Invoke(@($kind,$title,$text,[string][char]0xE73E,$null,$key,6500,$progress,$null,($kind -eq 'reset')))
    $popup.GetMethod('Post',$s).Invoke($null,@($item,$false))
}
function Tick([int]$ms){
    $frame=[Windows.Threading.DispatcherFrame]::new()
    $timer=[Windows.Threading.DispatcherTimer]::new()
    $timer.Interval=[timespan]::FromMilliseconds($ms)
    $timer.add_Tick({$timer.Stop();$frame.Continue=$false})
    $timer.Start();[Windows.Threading.Dispatcher]::PushFrame($frame)
}
function WaitFor([scriptblock]$condition,$reason){
    $until=[Environment]::TickCount64+4000
    while(!(& $condition)){
        if([Environment]::TickCount64 -gt $until){throw $reason}
        Tick 25
    }
}
function Post([string]$key){
    $item=$bubble.Invoke(@('im','潮汐 · 消息','新消息已送达。',[string][char]0xE715,$null,$key,10000,[double]-1,$null,$false))
    $popup.GetMethod('Post',$s).Invoke($null,@($item,$false))
}
function Settle($obj,$paint){
    InvokeView $obj Rest
    InvokeView (Field $obj motion) Start @($false)
    InvokeView $obj $paint
    $obj.UpdateLayout()
}
function CheckV($win,$upper,[double]$width){
    $wire=$win.FindName('Wire')
    $base=Field $wire start
    $span=Prop $wire HalfSpan
    $tip=Field $wire tip
    $card=$win.FindName('Card')
    $down=(Field $win direction) -gt 0
    $lip=if($down){$upper.ActualHeight}else{0}
    $edge=if($down){0}else{$card.ActualHeight}
    $center=$card.PointToScreen([Windows.Point]::new($card.ActualWidth/2,$edge))
    $dpi=[Windows.Media.VisualTreeHelper]::GetDpi($win).DpiScaleX
    Test (($win.PointToScreen($tip)-$center).Length -le 1.5*$dpi) 'Gold clasp off message centre'
    # Test the actual vector drawing as well as the two transformed positions.
    $bitmap=[Windows.Media.Imaging.RenderTargetBitmap]::new([int]$win.Width,[int]$win.Height,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($wire)
    function Ink([double]$x,[double]$y){
        $rect=[Windows.Int32Rect]::new([int]$x-8,[int]$y-12,16,24)
        $pixels=[byte[]]::new(16*24*4)
        $bitmap.CopyPixels($rect,$pixels,64,0)
        for($idx=3;$idx -lt $pixels.Length;$idx+=4){if($pixels[$idx] -gt 100){return $true}}
        return $false
    }
    foreach($side in -1,1){
        $pt=$base+($span*[double]$side)
        $anchor=$upper.PointToScreen([Windows.Point]::new(($width/2+$side*($width/2-30)),$lip))
        $actual=$win.PointToScreen($pt)
        Test (($actual-$anchor).Length -lt 2.6*$dpi) "End $side detached: $actual / $anchor"
        Test (Ink (($pt.X+$tip.X)/2) (($pt.Y+$tip.Y)/2)) "Gold arm $side not drawn"
    }
    Test (!(Ink (($base.X+$tip.X)/2) (($base.Y+$tip.Y)/2))) 'Spurious vertical chain'
    Test (Ink $tip.X $tip.Y) 'Missing shared clasp'
}
function CheckLink($win){
    $plate=$view.FindName('Plate')
    $edge=$plate.PointToScreen([Windows.Point]::new($plate.ActualWidth/2,$plate.ActualHeight))
    $mount=$win.PointToScreen((Field $win mount))
    Test (Field $win fromLyric) 'Missing lyric clasp'
    Test ([math]::Abs($mount.X-$edge.X) -lt 2 -and [math]::Abs($mount.Y-$edge.Y) -lt 5) "Detached chain: $edge / $mount"
    $card=$win.FindName('Card')
    Test ($card.PointToScreen([Windows.Point]::new(0,0)).Y -gt $edge.Y) 'Message overlapped lyric'
    CheckV $win $plate $plate.ActualWidth
}
# Render the existing WPF content at its actual relative position, not the screen.
function SaveSample($name,$windows){
    if(!$RenderTo){return}
    $visual=[Windows.Media.DrawingVisual]::new()
    $dc=$visual.RenderOpen()
    $height=if($windows.Count -gt 3){655}else{435}
    $dc.DrawRectangle([Windows.Media.Brushes]::Black,$null,[Windows.Rect]::new(0,0,520,$height))
    $root=$isle.PointToScreen([Windows.Point]::new($isle.ActualWidth/2,0))
    $scale=[Windows.Media.VisualTreeHelper]::GetDpi($isle).DpiScaleX
    foreach($obj in $windows){
        $obj.UpdateLayout()
        $pos=$obj.PointToScreen([Windows.Point]::new(0,0))
        $rect=[Windows.Rect]::new((260+($pos.X-$root.X)/$scale),(20+($pos.Y-$root.Y)/$scale),$obj.ActualWidth,$obj.ActualHeight)
        $brush=[Windows.Media.VisualBrush]::new($obj.Content)
        $brush.ViewboxUnits='Absolute'
        $brush.Viewbox=[Windows.Rect]::new(0,0,$rect.Width,$rect.Height)
        $dc.DrawRectangle($brush,$null,$rect)
    }
    $dc.Close()
    $image=[Windows.Media.Imaging.RenderTargetBitmap]::new(520,$height,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $image.Render($visual)
    $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($image))
    $null=[IO.Directory]::CreateDirectory($RenderTo)
    $out=[IO.File]::Create((Join-Path $RenderTo "$name.png"))
    try{$encoder.Save($out)}finally{$out.Dispose()}
}
$lib.GetType('AI_Island.SuiteLink',$true).GetField('Agents',$s).SetValue($null,$false)
# A held zero opacity animation also covers the presenter's assignment at Animate().
$invisible=[Windows.RoutedEventHandler]{
    param($sender,$eventArgs)
    $sender.IsHitTestVisible=$false
    $zero=[Windows.Media.Animation.DoubleAnimation]::new(0,0,[Windows.Duration]::new([timespan]::Zero))
    $sender.BeginAnimation([Windows.UIElement]::OpacityProperty,$zero)
}
[Windows.EventManager]::RegisterClassHandler($popup,[Windows.FrameworkElement]::LoadedEvent,$invisible)
$isle=[AI_Island.Views.IslandWindow]::Ensure()
$isle.GetType().GetField('_glassClosed',$i).SetValue($isle,$true)
$isle.RemoveHandler([Windows.FrameworkElement]::LoadedEvent,[Windows.RoutedEventHandler]$isle.GetType().GetMethod('IslandWindow_Loaded',$i).CreateDelegate([Windows.RoutedEventHandler],$isle))
$isle.ShowActivated=$false;$isle.Topmost=$false;$isle.Opacity=0;$isle.IsHitTestVisible=$false
$isle.Left=[Math]::Round(([Windows.SystemParameters]::PrimaryScreenWidth-$isle.Width)/2)
$isle.Top=32
$isle.Show();Tick 70
Test ($null -eq (Field $isle _blurTimer)) 'Test started desktop integration'
$isle.FindName('TxtCenter').Text='潮汐桌面'
$isle.FindName('BlurImage').Source=[Windows.Media.Imaging.BitmapSource]::Create(1,1,96,96,[Windows.Media.PixelFormats]::Bgr32,$null,[byte[]]@(0,0,0,255),4)
InvokeView $isle UpdateInkFromBackground @(0)
$view=$pendant.GetConstructors($i)[0].Invoke(@($isle))
$view.Opacity=0;$view.IsHitTestVisible=$false;$view.Topmost=$false
$controller.GetField('host',$s).SetValue($null,$isle)
$controller.GetField('view',$s).SetValue($null,$view)
$popup.GetField('island',$s).SetValue($null,$isle)
$delay=$popup.GetMethod('WaitForLyrics',$s)
try{
    Test ($delay.Invoke($null,@([long]10,$false,$false)) -gt 0) 'No coalescing'
    Test ($delay.Invoke($null,@([long]700,$true,$false)) -gt 0) 'Did not yield to lyrics'
    Test ($delay.Invoke($null,@([long]700,$false,$true)) -eq 0) 'Empty source blocked notice'
    Post 'first'
    Test ($null -eq (Current)) 'Message won simultaneous arrival'
    $controller.GetMethod('Present',$s).Invoke($null,@('歌词显示区域','下一行预览',$null))
    $lm=Field $view motion
    InvokeView $view Rest
    InvokeView $lm Start @($true)
    for($j=0;$j -lt 15;$j++){InvokeView $lm Advance @([double].1)}
    InvokeView $view Paint
    Tick 260
    Test ($view.IsVisible -and $null -eq (Current)) 'Message overran lyric entrance'
    Settle $view Paint
    WaitFor {Current} 'Queued message not released'
    $win=Current
    Tick 65
    Test ($win.Opacity -eq 0 -and !$win.ShowActivated) 'Test window not hidden'
    Test ((Prop ($win.FindName('Wire')) Gold) -and !(Prop ($view.FindName('Wire')) Gold)) 'Wrong metal'
    if([Windows.SystemParameters]::ClientAreaAnimation){
        Test (!(Field $win timer).IsEnabled) 'Dwell started before the text'
        WaitFor {Field $win landed} 'No animation frames'
    }
    Settle $win PaintPendant
    Test ((Field $win timer).IsEnabled) 'Dwell never started'
    CheckLink $win
    $isle.UpdateLayout()
    $chip=$isle.FindName('InboxChip')
    $badgeEdge=$chip.PointToScreen([Windows.Point]::new($chip.ActualWidth,0))
    $silverEdge=$view.PointToScreen((Field $view mount))
    $scale=[Windows.Media.VisualTreeHelper]::GetDpi($isle).DpiScaleX
    Test ($chip.IsVisible -and $silverEdge.X-$badgeEdge.X -ge 13*$scale) 'Unread badge obscured by silver clasp'
    Test ($win.Foreground.Color.R -gt 200 -and $view.Foreground.Color.R -gt 200) 'Dark sample expected white glyphs'
    SaveSample 'pendant-both' @($isle,$view,$win)
    SendCard 'progress' '文件传输 · 演示' '正在复制   68%' 'progress:sample' .68
    WaitFor {Lower} 'Second card missing under lyric + first message'
    $next=Lower
    Settle $next PaintPendant
    $topCard=$win.FindName('Card')
    Test ((Prop ($next.FindName('Wire')) Gold) -and $next.Opacity -eq 0) 'Lower card is not hidden gold'
    CheckV $next $topCard $topCard.ActualWidth
    Post 'queued'
    Test ($next.FindName('TxtTime').Text -eq '还有 1 条' -and $win.FindName('TxtTime').Text -notlike '还有*') 'Pending count is wrong or duplicated'
    SaveSample 'pendant-stack' @($isle,$view,$win,$next)
    $popup.GetField('shownAt',$i).SetValue($next,[long]([Environment]::TickCount64-5000))
    SendCard 'progress' '文件传输 · 演示' '传输完成' 'progress:sample' 1
    Test ((Lower) -eq $next -and $next.FindName('ProgressScale').ScaleX -eq 1 -and (Field $next timer).Interval.TotalMilliseconds -gt 2500) 'Progress completion blinked or opened an extra card'
    $popup.GetMethod('RemoveKey',$s).Invoke($null,@('queued'))
    $wm=Field $win motion
    InvokeView $wm Grab
    InvokeView $wm Pull @([double]36,[double]83,[double].04)
    InvokeView $win PaintPendant
    $win.UpdateLayout();$next.UpdateLayout()
    CheckV $next $topCard $topCard.ActualWidth
    Test ([math]::Abs((Prop ($next.FindName('Wire')) HalfSpan).Y) -gt 5) 'Lower chain ignored tilt of upper card'
    Settle $win PaintPendant
    InvokeView $next Dismiss
    WaitFor {$null -eq (Lower)} 'Individual dismissal did not close lower slot'
    Test ((Current) -eq $win -and (Field $win timer).IsEnabled) 'Lower dismissal also closed or froze upper slot'
    'PASS: lyrics + two gold cards, pending count, progress completion, tilt, independent dismissal'
    InvokeView $lm Grab
    InvokeView $lm Pull @([double]40,[double]80,[double].04)
    InvokeView $view Paint
    $view.UpdateLayout();$win.UpdateLayout()
    CheckLink $win
    Test ([Math]::Abs((Prop ($win.FindName('Wire')) HalfSpan).Y) -gt 5) 'Side mounts ignored tilt'
    Settle $view Paint
    $wm=Field $win motion
    InvokeView $wm Grab
    InvokeView $wm Pull @([double]-38,[double]82,[double].04)
    InvokeView $win PaintPendant
    $win.UpdateLayout()
    CheckLink $win
    Settle $win PaintPendant
    InvokeView $view LayoutTools @($true);Tick 280;CheckLink $win
    InvokeView $view LayoutTools @($false);Tick 225;CheckLink $win
    'PASS: same-tick notice first -> silver lyric settles -> gold message; links follow 78/136/78'
    InvokeView $view Park;Tick 70
    Test (!(Field $win fromLyric)) 'No fallback after lyrics hide'
    CheckV $win ($isle.FindName('Card')) 360
    $win.Retract()
    WaitFor {$null -eq (Current)} 'Reverse motion did not close'
    Test (!(Field $win drawing) -and !(Field $win timer).IsEnabled) 'Frame loop leaked'
    Post 'second'
    WaitFor {Current} 'Solo message blocked'
    $win=Current
    Settle $win PaintPendant
    Test (!(Field $win fromLyric) -and (Field $win landed) -and !(Field $win drawing)) 'Solo mount'
    $bottom=$isle.PointToScreen([Windows.Point]::new(0,$isle.ActualHeight)).Y
    Test ([math]::Abs($win.PointToScreen((Field $win mount)).Y-$bottom) -lt 5) 'Not attached to main capsule'
    $videoType=$lib.GetType('AI_Island.Views.DouyinDrawer',$true)
    $mediaType=$lib.GetType('AI_Island.Services.MediaCard',$true)
    $clip=$mediaType.GetConstructors()[0].Invoke(@('electron.app.douyin','视频预览','测试',$true,$false,$true,$false,$null))
    $rail=$isle.FindName('AgentRail')
    $rail.Visibility='Visible'
    $cell=[Windows.Controls.ContentControl]::new()
    $null=$rail.Children.Add($cell)
    $isle.UpdateLayout()
    $drawer=$videoType.GetConstructors($i)[0].Invoke(@($isle,$cell,$clip))
    $drawer.Opacity=0;$drawer.Topmost=$false;$drawer.IsHitTestVisible=$false
    $isle.GetType().GetField('_videoDrawer',$i).SetValue($isle,$drawer)
    $drawer.Show();Tick 30
    (Field $drawer timer).Stop()
    foreach($open in $false,$true,$false){
        InvokeView $drawer Expand @($open)
        Tick 60
        $drawer.UpdateLayout()
        $win.UpdateLayout()
        $plate=$drawer.FindName('Plate')
        $silver=$drawer.FindName('Wire')
        $peg=Field $silver start
        Test ($peg.Y -ge 47) 'Silver winding clipped by video window'
        InvokeView $silver Frame @([double]2,$peg,(Field $silver tip),[int]1)
        $drawer.UpdateLayout()
        $render=[Windows.Media.Imaging.RenderTargetBitmap]::new([int]$drawer.Width,[int]$drawer.Height,96,96,[Windows.Media.PixelFormats]::Pbgra32)
        $render.Render($silver)
        foreach($side in -1,1){
            $region=[Windows.Int32Rect]::new([int]$peg.X+($side*6)-4,[int]$peg.Y-39,8,24)
            $buf=[byte[]]::new(768)
            $render.CopyPixels($region,$buf,32,0)
            Test (($buf|Measure-Object -Maximum).Maximum -gt 90) 'Missing silver winding'
        }
        Test (Field $win fromLyric) 'Missing video clasp'
        CheckV $win $plate $plate.ActualWidth
    }
    $drawer.Close()
    $isle.GetType().GetField('_videoDrawer',$i).SetValue($isle,$null)
    $rail.Children.Remove($cell)
    $popup.GetMethod('Reanchor',$s).Invoke($null,@($false))
    $win.UpdateLayout()
    Test (!(Field $win fromLyric)) 'Video did not detach'
    'PASS: Douyin collapsed / expanded / collapsed -> main capsule'
    SaveSample 'pendant-solo' @($isle,$win)
    CheckV $win ($isle.FindName('Card')) 360
    InvokeView $isle DrawSplit @([double]1)
    $isle.UpdateLayout()
    $popup.GetMethod('Reanchor',$s).Invoke($null,@($false))
    $win.UpdateLayout()
    CheckV $win ($isle.FindName('Card')) 286
    InvokeView $isle DrawSplit @([double]0)
    $isle.UpdateLayout()
    $isle.Top=[Windows.SystemParameters]::WorkArea.Bottom-95;Tick 90
    Test ((Field $win direction) -eq -1) 'Bottom edge did not flip'
    CheckV $win ($isle.FindName('Card')) 360
    'PASS: two gold arms and one centre clasp, tilted lyric, dragged message, solo, split rail, inverted'
    $popup.GetMethod('StopAll',$s).Invoke($null,@())
    Post 'stopped'
    $popup.GetMethod('StopAll',$s).Invoke($null,@())
    Tick 220
    Test (!$popup.GetField('admission',$s).GetValue($null).IsEnabled -and $null -eq (Current)) 'Admission after stop'
    'PASS: lyric hidden -> main capsule; reverse, independent arrival, bottom edge and stop'
    Post 'one';Post 'two';Post 'three'
    WaitFor {Current} 'First card absent'
    $first=Current;Settle $first PaintPendant
    WaitFor {Lower} 'Second card absent'
    $second=Lower;Settle $second PaintPendant
    Test ((Field $second direction) -eq -1 -and (Field $second item).Key -eq 'two') 'Inverted stack failed'
    CheckV $second ($first.FindName('Card')) 372
    InvokeView $first Dismiss
    WaitFor {(Current) -eq $second -and $null -ne (Lower)} 'Second not promoted / queue not drained'
    $third=Lower;Settle $third PaintPendant
    Test ((Field $third item).Key -eq 'three') 'FIFO order lost'
    CheckV $second ($isle.FindName('Card')) 360
    CheckV $third ($second.FindName('Card')) 372
    StopStack;Tick 60
    Test (!$second.IsVisible -and !$third.IsVisible -and $null -eq (Current) -and $null -eq (Lower)) 'Shutdown orphaned a window'
    'PASS: inverted stack, upper dismissal, surviving HWND promotion, FIFO refill and stop both'
    $isle.Top=32;Tick 70
    SendCard 'im' '潮汐 · 消息演示' '收到一条演示消息。' 'first-test'
    SendCard 'agent' 'Codex · 演示' '任务已完成，点击查看结果。' 'second-test'
    WaitFor {Current} 'First card missing at top'
    $a=Current;Settle $a PaintPendant
    WaitFor {Lower} 'Second card missing at top'
    $b=Lower;Settle $b PaintPendant
    CheckV $b ($a.FindName('Card')) 372
    SaveSample 'pendant-stack-solo' @($isle,$a,$b)
    $isle.Top=[Windows.SystemParameters]::WorkArea.Bottom-302;Tick 110
    WaitFor {$null -eq (Lower)} 'Clipped lower slot after island move'
    Test ((Current) -eq $a -and $a.FindName('TxtTime').Text -eq '还有 1 条') 'Missing deferred card on tight screen'
    $popup.GetField('shownAt',$i).SetValue($a,[long]([Environment]::TickCount64-7200))
    InvokeView $a Schedule
    WaitFor {$null -ne (Current) -and (Current) -ne $a} 'Auto timeout failed'
    Test ((Field (Current) item).Key -eq 'second-test') 'Wrong deferred card'
    StopStack
    'PASS: first timeout, limited room after move, lower card deferred and shown next'
    $isle.Top=32;Tick 70
    Post 'interrupt-a';Post 'interrupt-b'
    WaitFor {Current} 'No card before interrupt'
    $a=Current;Settle $a PaintPendant
    WaitFor {Lower} 'No lower before interrupt'
    $b=Lower;Settle $b PaintPendant
    $popup.GetMethod('PlayerOpened',$s).Invoke($null,@())
    Test ((Field $a closing) -and (Field $b closing)) 'Media did not preempt both'
    if([Windows.SystemParameters]::ClientAreaAnimation){
        Test ($a.FindName('Card').Visibility -eq 'Hidden' -and $b.FindName('Card').Visibility -eq 'Hidden') 'Shatter did not start'
    }
    WaitFor {$null -ne (Current) -and (Current) -ne $a -and (Current) -ne $b} 'Unread interruption lost'
    $a2=Current;Settle $a2 PaintPendant
    WaitFor {Lower} 'Second unread interruption lost'
    $b2=Lower;Settle $b2 PaintPendant
    Test ((Field $a2 item).Key -eq 'interrupt-a' -and (Field $b2 item).Key -eq 'interrupt-b') 'Interrupted order'
    StopStack
    SendCard 'reset' '额度提醒 · 演示' '仅测试，不改变真实额度' 'unit:reset'
    WaitFor {Current} 'Reset card missing'
    $r=Current;Settle $r PaintPendant
    Tick 160
    Test (!(Field $r acknowledged)) 'Reset acknowledged while unread'
    $popup.GetField('landedAt',$i).SetValue($r,[long]([Environment]::TickCount64-2200))
    Tick 190
    Test (Field $r acknowledged) 'Reset never acknowledged'
    StopStack
    $popup.GetField('locked',$s).SetValue($null,$true)
    Post 'locked';Tick 240
    Test ($null -eq (Current) -and $null -eq (Lower)) 'Message appeared while locked'
    $popup.GetField('locked',$s).SetValue($null,$false)
    'PASS: simultaneous shatter, unread replay, delayed reset receipt and locked suppression'
    $entries=$popup.GetField('inbox',$s).GetValue($null)
    $entries.Clear()
    $cmd=$popup.GetMethod('FromInbox',$s)
    $privacy=$popup.GetMethod('SetPrivacy',$s)
    $privacy.Invoke($null,@($true))
    [AI_Island.Views.MsgPopupWindow]::ShowQueued('微信','联系人演示：第一条测试',7)
    [AI_Island.Views.MsgPopupWindow]::ShowQueued('微信','联系人演示：第二条测试',7)
    WaitFor {Current} 'Grouped card missing'
    $grouped=Current;Settle $grouped PaintPendant
    Test ($entries.Count -eq 2 -and $null -eq (Lower)) 'Group lost original events or duplicated cards'
    Test ($grouped.FindName('TxtBody').Text -eq '悬停查看内容' -and $null -eq $grouped.FindName('TxtBody').ToolTip) 'Private body leaked'
    Test ($grouped.FindName('TxtTitle').Text -notmatch '联系人' -and $isle.FindName('InboxCount').Text -eq '2') 'Sender leaked or unread wrong'
    Test ($chip.Margin.Right -eq 12) 'Unread badge did not reclaim space after lyrics folded'
    $privacy.Invoke($null,@($false))
    Test ($grouped.FindName('TxtBody').Text -eq '第二条测试') 'Latest text lost'
    $popup.GetField('cursor',$i).SetValue($grouped,1);InvokeView $grouped PresentText
    Test ($grouped.FindName('TxtBody').Text -eq '第一条测试') 'Older item inaccessible'
    InvokeView $grouped TogglePin
    Test (!(Field $grouped timer).IsEnabled -and $grouped.FindName('TxtTime').Text.Contains('已固定')) 'Pin did not hold'
    InvokeView $grouped TogglePin
    Test ((Field $grouped timer).IsEnabled) 'Unpin did not resume'
    SendCard 'reset' 'Codex · 重置预告' '这是一条合成的重要提醒。' 'unit:important'
    WaitFor {(Current) -ne $grouped -and (Lower) -eq $grouped} 'Priority card did not push regular card down'
    $urgent=Current;Settle $urgent PaintPendant
    $grouped.UpdateLayout()
    CheckV $grouped ($urgent.FindName('Card')) 372
    Test ((Field $urgent item).Key -eq 'unit:important' -and (Field $grouped item).Kind -eq 'im') 'Priority incorrect'
    SaveSample 'pendant-priority' @($isle,$urgent,$grouped)
    $swipe=$popup.GetMethod('Swipe',$s)
    Test ($swipe.Invoke($null,@([Windows.Vector]::new(143,10),150L)) -and !$swipe.Invoke($null,@([Windows.Vector]::new(145,99),90L)) -and !$swipe.Invoke($null,@([Windows.Vector]::new(145,3),650L))) 'Swipe interferes with normal drag'
    InvokeView $grouped Fling @([double]144)
    WaitFor {$null -eq (Lower)} 'Swipe did not finish'
    Test ((Current) -eq $urgent -and $isle.FindName('InboxCount').Text -eq '1') 'Swipe dismissed wrong group'
    $urgent.Retract();WaitFor {$null -eq (Current)} 'Timed recall stuck'
    $cmd.Invoke($null,@(0L,'clear'))
    Test ($entries.Count -eq 1 -and (Field $entries[0] Unread)) 'Unconfirmed high priority reminder discarded'
    $id=Prop (Field $entries[0] Value) Row
    Test ($id -gt 0) 'Missing record id'
    $cmd.Invoke($null,@([long]$id,'confirm'))
    Test (!(Field $entries[0] Unread) -and $isle.FindName('InboxChip').Visibility -eq 'Collapsed') 'Explicit read did not clear badge'
    $popup.GetMethod('EnterQuiet',$s).Invoke($null,@());StopStack
    Post 'quiet1';Post 'quiet2';Tick 240
    Test ($null -eq (Current) -and !($popup.GetField('monitor',$s).GetValue($null)).IsEnabled) 'Fullscreen timers or cards leaked'
    $popup.GetMethod('LeaveQuiet',$s).Invoke($null,@())
    WaitFor {Current} 'No fullscreen digest'
    Test ((Field (Current) item).Kind -eq 'digest' -and (Field (Current) item).Title -match '2 条' -and $null -eq (Lower)) 'Wrong digest'
    StopStack
    'PASS: grouped private history, pin, priority slide, fling, important confirmation, fullscreen summary and shared timer stop'
}finally{
    $popup.GetMethod('StopAll',$s).Invoke($null,@())
    $view.Close();$isle.Close()
}
