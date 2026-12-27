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
    $dc.DrawRectangle([Windows.Media.Brushes]::Black,$null,[Windows.Rect]::new(0,0,520,435))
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
    $image=[Windows.Media.Imaging.RenderTargetBitmap]::new(520,435,96,96,[Windows.Media.PixelFormats]::Pbgra32)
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
    Test ($win.Foreground.Color.R -gt 200 -and $view.Foreground.Color.R -gt 200) 'Dark sample expected white glyphs'
    SaveSample 'pendant-both' @($isle,$view,$win)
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
}finally{
    $popup.GetMethod('StopAll',$s).Invoke($null,@())
    $view.Close();$isle.Close()
}
