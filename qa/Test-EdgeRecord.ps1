#requires -Version 7.6
# Synthetic metadata only. No media playback, shell changes or mouse injection.
param([string]$Dll=(Join-Path $PSScriptRoot '..\app\Island\AI-Island.dll'),[switch]$Measure)
$ErrorActionPreference='Stop'
if([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA'){throw 'Use pwsh -STA'}
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$lib=[Reflection.Assembly]::LoadFrom((Get-Item -LiteralPath $Dll).FullName)
$inst=[Reflection.BindingFlags]'NonPublic,Instance'
$stat=[Reflection.BindingFlags]'NonPublic,Static'
$t=$lib.GetType('AI_Island.Views.RecordFace',$true)
$music=$lib.GetType('AI_Island.Services.MediaCard',$true)
$face=$t.GetConstructors($inst)[0].Invoke(@())
function Val($key){$t.GetField($key,$inst).GetValue($face)}
function Song($play,$title='Test'){
    $card=$music.GetConstructors()[0].Invoke(@('offline',$title,'',$play,$true,$true,$true,$null))
    $t.GetMethod('Set',$inst).Invoke($face,@($card))
}
function Check($ok,$name){if(!$ok){throw $name}}
$rim=$lib.GetType('AI_Island.Views.IslandWindow+RecordRim',$true)
$anchor=$rim.GetMethod('Center',$stat)
foreach($scale in 1,1.25,1.5,2){
    $rad=[int](32*$scale);$gap=[int](8*$scale)
    foreach($w in 360,600,914){
        $width=[int]($w*$scale)
        foreach($center in 1920,([int]($width/2)),(3840-[int]($width/2))){
            $x=$anchor.Invoke($null,@(0,3840,$center,$width,$rad,$gap))
            Check ($x-$rad -ge 0 -and $x+$rad -le 3840) 'Record off screen'
            Check (($x+$rad -le $center-[int][math]::Floor($width/2)-$gap) -or ($x-$rad -ge $center+[int][math]::Ceiling($width/2)+$gap)) 'Capsule collision'
        }
    }
}
'PASS: 36 top-edge positions, side selection and clearance'
# 64 DIP at 150% scaling -> 96 by 48 visible pixels, upper half clipped.
$owner=[AI_Island.Views.IslandWindow]::new()
$null=[Windows.Interop.WindowInteropHelper]::new($owner).EnsureHandle()
$surface=$rim.GetConstructors($inst)[0].Invoke(@($owner))
try{
    $testFace=$rim.GetField('face',$inst).GetValue($surface)
    $sample=$music.GetConstructors()[0].Invoke(@('offline','test','',$true,$true,$true,$true,$null))
    $t.GetMethod('Set',$inst).Invoke($testFace,@($sample))
    $panel=$surface.Content
    $panel.Measure([Windows.Size]::new(88,44))
    $panel.Arrange([Windows.Rect]::new(0,0,88,44))
    $panel.UpdateLayout()
    $bitmap=[Windows.Media.Imaging.RenderTargetBitmap]::new(132,66,144,144,[Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($panel)
    $pixels=[byte[]]::new(132*66*4)
    $bitmap.CopyPixels($pixels,528,0)
    $x1=132;$x2=$bottom=-1;$top=66
    for($i=3;$i -lt $pixels.Length;$i+=4){
        if($pixels[$i] -le 32){continue}
        $x=[int][math]::Floor(($i%528)/4);$y=[int][math]::Floor($i/528)
        $x1=[math]::Min($x1,$x);$x2=[math]::Max($x2,$x)
        $top=[math]::Min($top,$y);$bottom=[math]::Max($bottom,$y)
    }
    Check ($panel.ClipToBounds -and $top -eq 0 -and $bottom -in 46,47,48 -and ($x2-$x1+1) -in 94,95,96,97,98) "Only lower half should show: $top $bottom $x1 $x2"
    "PASS: lower semicircle $($x2-$x1+1)x$($bottom+1) at 150% scale"
}finally{$surface.Close();$owner.Close()}
function Tick([int]$ms){
    $frame=[Windows.Threading.DispatcherFrame]::new()
    $timer=[Windows.Threading.DispatcherTimer]::new()
    $timer.Interval=[TimeSpan]::FromMilliseconds($ms)
    $timer.Add_Tick({$timer.Stop();$frame.Continue=$false})
    $timer.Start()
    [Windows.Threading.Dispatcher]::PushFrame($frame)
}
$window=[Windows.Window]::new()
$window.WindowStyle='None';$window.ShowActivated=$false;$window.ShowInTaskbar=$false
$window.AllowsTransparency=$true;$window.Background=[Windows.Media.Brushes]::Transparent
$window.Left=-16000;$window.Top=-16000;$window.Opacity=0;$window.Width=88;$window.Height=44
$window.Content=$face
$script:completed=0
function QuitSong(){
    $t.GetMethod('Dissolve',$inst).Invoke($face,@([Action]{$script:completed++}))
}
try{
    $window.Show()
    $moving=[Windows.SystemParameters]::ClientAreaAnimation
    $hz=$t.GetProperty('Rate',$inst).GetValue($face)
    Check ($hz -ge 60 -and $hz -le 360) 'Invalid frame target'
    Check ($face.Opacity -eq 0 -and !(Val moving)) 'Empty state'
    Song $true
    Tick 510
    Check ((Val moving) -eq $moving -and (Val phase).ToString() -eq 'Playing' -and (Val fragments).Visibility -ne 'Visible') 'Play / join'
    if($Measure -and $moving){
        $script:angles=0;$script:frames=0
        $script:prior=-1.;$script:clock=-1
        $rotor=Val turn
        $observed=[EventHandler]{
            param($sender,$ev)
            if($ev.RenderingTime.Ticks -eq $script:clock){return}
            $script:clock=$ev.RenderingTime.Ticks
            $script:frames++
            if($rotor.Angle -ne $script:prior){$script:prior=$rotor.Angle;$script:angles++}
        }
        $watch=[Diagnostics.Stopwatch]::StartNew()
        [Windows.Media.CompositionTarget]::add_Rendering($observed)
        try{Tick 3200}finally{[Windows.Media.CompositionTarget]::remove_Rendering($observed);$watch.Stop()}
        'WPF target={0} Hz; observed render ticks={1:N1}/s; distinct angle updates={2:N1}/s ({3:N2}s, offscreen, not display presents)' -f $hz,($script:frames/$watch.Elapsed.TotalSeconds),($script:angles/$watch.Elapsed.TotalSeconds),$watch.Elapsed.TotalSeconds
    }
    Song $false
    Tick 540
    $pieces=Val fragments
    $art=(Val pressing).Background.ImageSource
    Check ((Val phase).ToString() -eq 'Broken' -and !(Val moving) -and $pieces.Children.Count -eq 5 -and (Val pressing).Visibility -eq 'Visible') 'Broken pause'
    Check ($art.IsFrozen -and $art.PixelWidth -eq 1254 -and $art.PixelHeight -eq 1254 -and [math]::Abs([math]::IEEERemainder((Val turn).Angle-142,360)) -lt .01) 'Original art or orientation lost'
    $stream=$lib.GetManifestResourceStream('Tide.OriginalPressing.png')
    try{Check ((Get-FileHash -InputStream $stream).Hash -eq (Get-FileHash "$PSScriptRoot\..\Island\Assets\Shattered.png").Hash) 'Pressing changed'}
    finally{$stream.Dispose()}
    Song $true 'Next'
    Tick 85
    QuitSong
    Tick 125
    if($moving){Check ((Val dust).Children.Count -gt 0 -and (Val phase).ToString() -eq 'Leaving') 'Dissolve particles'}
    Song $true 'Rapid resume'
    Tick 760
    Check ($face.Opacity -eq 1 -and (Val phase).ToString() -eq 'Playing' -and (Val dust).Children.Count -eq 0) 'No late hide after resume'
    $script:completed=0
    QuitSong
    Tick 790
    Check ($script:completed -eq 1 -and $face.Opacity -eq 0 -and !(Val moving) -and (Val dust).Children.Count -eq 0) 'Close cleanup'
    Song $true
    $window.Hide()
    Check (!(Val moving)) 'No hidden rotation'
    'PASS: empty, rotation, five-piece pause, dissolve, cancel on resumption, clear on exit, hidden suspend'
}finally{$window.Close()}
