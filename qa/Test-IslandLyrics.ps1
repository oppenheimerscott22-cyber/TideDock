#requires -Version 7.6
# Synthetic tests by default. -Player checks the local lyric bridge without logging any text.
param([string]$Dll=(Join-Path $PSScriptRoot '..\app\Island\AI-Island.dll'),[switch]$Player,[string]$RenderTo,[switch]$Handover,[switch]$Minimized,[switch]$CheckRepark)
$ErrorActionPreference='Stop'
if($CheckRepark -and !$Handover){throw 'CheckRepark requires a verified live handover'}
if([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA'){ throw 'Run pwsh -STA' }
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework,UIAutomationClient,UIAutomationTypes
$lib=[Reflection.Assembly]::LoadFrom((Get-Item $Dll).FullName)
$stat=[Reflection.BindingFlags]'Static,NonPublic,Public'
$inst=[Reflection.BindingFlags]'Instance,NonPublic,Public'
$sheet=$lib.GetType('AI_Island.Services.LyricSheet',$true)
$playerType=$lib.GetType('AI_Island.Services.PlayerWords',$true)
$lease=$lib.GetType('TideLyrics.LyricLease',$true)
$type=$lib.GetType('AI_Island.Views.LyricPendant',$true)
$physics=$lib.GetType('AI_Island.Views.LyricMotion',$true)
function Check($ok,[string]$why){if(!$ok){throw $why}}
$parse=$sheet.GetMethod('Parse',$stat)
$lyrics=$parse.Invoke($null,@("[ar:测试]`n[offset:+200]`n[00:01.2][00:03.200]第一行`n[00:01.20]翻译`n[00:02.20]<00:02.2>第二行`n[00:04.2]`n[01:01:04.000]结束"))
function Cue([int]$ms){$sheet.GetMethod('At',$inst).Invoke($lyrics,@($ms))}
Check ((Cue 999).Item1 -eq '' -and (Cue 999).Item2 -eq '第一行') 'Lead-in'
Check ((Cue 1000).Item2 -eq '翻译' -and (Cue 2000).Item1 -eq '第二行') 'Offset / translation / word stamps'
Check ((Cue 3050).Item1 -eq '第一行' -and (Cue 4050).Item1 -eq '' -and (Cue 3663800).Item1 -eq '结束') 'Repeat or break'
Check ((Cue 1600).Item1 -eq '第一行' -and !$parse.Invoke($null,@('no timestamps'))) 'Seeking or malformed'
$strip=$playerType.GetMethod('Strip',$stat)
Check ($strip.Invoke($null,@('DesktopLyrics','',1200,145)) -and $strip.Invoke($null,@('Widget','桌面歌词',786,126))) 'Player lyrics match'
Check (!$strip.Invoke($null,@('Window','网易云音乐',1280,860)) -and !$strip.Invoke($null,@('Window','播放器',950,90))) 'Player main window excluded'
Check (!$strip.Invoke($null,@('LyricsSettings','桌面歌词设置',900,200))) 'Settings window excluded'
Check (!$strip.Invoke($null,@('OrpheusBrowserHost','',237,39))) 'Minimized main window treated as lyrics'
$conductor=$lib.GetType('AI_Island.Views.LyricConductor',$true)
$returned=$conductor.GetField('returned',$stat)
$standby=$conductor.GetMethod('Standby',$stat)
$card=$lib.GetType('AI_Island.Services.MediaCard',$true).GetConstructors()[0]
$activeTrack=$card.Invoke(@('cloudmusic','test','offline',$true,$false,$false,$false,$null))
$pausedTrack=$card.Invoke(@('cloudmusic','test','offline',$false,$false,$false,$false,$null))
try{
    Check (!$standby.Invoke($null,@($null))) 'Cold start should allow regular desktop lyrics'
    $returned.SetValue($null,$true)
    Check ($standby.Invoke($null,@($null))) 'Lost session left the strip reader asleep'
    Check ($standby.Invoke($null,@($pausedTrack))) 'Paused player lost strip ownership'
    Check (!$standby.Invoke($null,@($activeTrack))) 'Standby preempted active playback'
}finally{$returned.SetValue($null,$false)}
'PASS: cold start, minimized standby after session loss, explicit pause and playback priority'
foreach($pt in @(@(-2160,504),@(0,0),@(355,-790),@(-3840,-1024),@(1920,920))){
    $saved=$lease.GetMethod('SavePoint',$stat).Invoke($null,$pt)
    $pos=$lease.GetMethod('ReadPoint',$stat).Invoke($null,@($saved))
    Check ($saved -ne 0 -and $pos.Item1 -eq $pt[0] -and $pos.Item2 -eq $pt[1]) 'Restored point'
}
foreach($y in 0,-108,-2160){
    foreach($height in 35,125,261,560){
        $top=$lease.GetMethod('ParkTop',$stat).Invoke($null,@($y,$height))
        Check ($top+$height -lt $y) 'Native strip would remain visible'
    }
}
$n=0
foreach($scale in 1.0,1.25,1.5,2.0){
    foreach($x in -1920,-1400,-120,0){
        foreach($top in 0,480,970){
            $fit=$type.GetMethod('Fit',$stat).Invoke($null,@($x,$top,($top+[int](44*$scale)),-1920,0,0,1080,$scale,726.0,306.0))
            Check ($fit.Item1 -ge -1920 -and $fit.Item1+726*$scale -le 0 -and $fit.Item2 -ge 0 -and $fit.Item2+306*$scale -le 1080) 'Outside work area'
            Check ([math]::Abs($fit.Item1+$fit.Item3*$scale-$x) -lt 1 -and $fit.Item5 -eq $(if($top -eq 970){-1}else{1})) 'Broken anchor'
            $n++
        }
    }
}
$motion=[Activator]::CreateInstance($physics)
function Step([double]$dt){$physics.GetMethod('Advance',$inst).Invoke($motion,@($dt))}
function Val([string]$key){$physics.GetProperty($key,$inst).GetValue($motion)}
foreach($fps in 30,60,144){
    $physics.GetMethod('Start',$inst).Invoke($motion,@($true))
    for($i=0;$i -lt 2*$fps;$i++){Step (1/$fps)}
    $physics.GetMethod('Grab',$inst).Invoke($motion,@())
    $physics.GetMethod('Pull',$inst).Invoke($motion,@(160.0,104.0,.034))
    Check ((Val 'Held') -and (Val 'Stretch') -le 48 -and (Val 'Angle') -gt .6) 'Drag limits'
    $physics.GetMethod('Release',$inst).Invoke($motion,@())
    $reverse=$false
    for($i=0;$i -lt 7*$fps;$i++){Step (1/$fps);if((Val 'Angle') -lt 0){$reverse=$true}}
    Check ($reverse -and !(Val 'Moving') -and (Val 'Angle') -eq 0) 'Damped pendulum failed to settle'
    $physics.GetMethod('Start',$inst).Invoke($motion,@($false))
    Check (!(Val 'Moving')) 'Reduced-motion path'
}
$hostWin=[AI_Island.Views.IslandWindow]::new()
$w=$type.GetConstructors($inst)[0].Invoke(@($hostWin))
try{
    $type.GetMethod('Caption',$inst).Invoke($w,@('海面收拢了夜色','一滴月光，落在掌心'))
    Check (!$w.ShowInTaskbar -and !$w.ShowActivated -and $w.FindName('MainText').Text -eq '海面收拢了夜色') 'Lyric view'
    $media=$lib.GetType('AI_Island.Services.MediaCard',$true)
    foreach($playing in @($true,$false,$true)){
        $mock=$media.GetConstructors()[0].Invoke(@('TestPlayer','sample','artist',$playing,$true,$true,$true,$null))
        $type.GetField('active',$inst).SetValue($w,$media.GetConstructors()[0].Invoke(@('TestPlayer','sample','artist',(!$playing),$true,$true,$true,$null)))
        $type.GetMethod('SetTools',$inst).Invoke($w,@($mock))
        $expected=if($playing){'pause'}else{'start'}
        Check ([object]::ReferenceEquals($w.FindName('PlayMark').Data,$type.GetField($expected,$stat).GetValue($null))) "Toggle geometry: $expected"
    }
    $type.GetField('active',$inst).SetValue($w,$null)
    'PASS: same song pause -> play -> pause geometry'
    foreach($name in 'Plate','Lines','MainText','NextText','Glyphs','Tools','LikeText'){
        Check ($null -eq $w.FindName($name).Effect) "Text layer blurred: $name"
    }
    foreach($name in 'MainText','NextText','LikeText'){
        $line=$w.FindName($name)
        Check ([Windows.Media.TextOptions]::GetTextFormattingMode($line) -eq 'Display' -and
            [Windows.Media.TextOptions]::GetTextHintingMode($line) -eq 'Fixed' -and
            [Windows.Media.TextOptions]::GetTextRenderingMode($line) -eq 'Grayscale' -and
            $line.Parent -isnot [Windows.Controls.Viewbox]) "Unexpected scaling: $name"
    }
    Check ([object]::ReferenceEquals($w.FindName('Sheen').Background,$hostWin.FindName('GlassSheen').Background)) 'Not using island sheen'
    Check ([object]::ReferenceEquals($w.FindName('Rim').BorderBrush,$hostWin.FindName('GlassRim').BorderBrush)) 'Not using island rim'
    $type.GetField('mount',$inst).SetValue($w,[Windows.Point]::new(363,53))
    $type.GetField('centre',$inst).SetValue($w,363.0)
    $motion=$type.GetField('motion',$inst).GetValue($w)
    $physics.GetMethod('Start',$inst).Invoke($motion,@($true))
    $visual=$w.Content
    $visual.Measure([Windows.Size]::new(726,306));$visual.Arrange([Windows.Rect]::new(0,0,726,306))
    foreach($frame in 14,39,52,67,94,160){
        while((Val Age) -lt $frame/60){Step (1/60)}
        $type.GetMethod('Paint',$inst).Invoke($w,@())
        $visual.UpdateLayout()
        if($RenderTo){
            $bmp=[Windows.Media.Imaging.RenderTargetBitmap]::new(1452,612,192,192,[Windows.Media.PixelFormats]::Pbgra32)
            $bmp.Render($visual)
            $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new()
            $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp))
            $stream=[IO.File]::Create((Join-Path $RenderTo ("pendant-$frame.png")))
            try{$encoder.Save($stream)}finally{$stream.Dispose()}
        }
    }
    Check ($w.FindName('Plate').Opacity -eq 1 -and $w.FindName('Plate').IsHitTestVisible) 'Drop failed to expand'
    # Render original multilingual samples through exactly the native ink path.
    $inkType=$lib.GetType('AI_Island.Services.LyricInk',$true)
    foreach($text in @('Привет, мир','Été à Montréal','こんにちは世界')){
        $test=[Windows.Controls.TextBlock]::new()
        $test.Text=$text;$test.FontSize=31;$test.Foreground=[Windows.Media.Brushes]::White
        $test.Measure([Windows.Size]::new(540,100));$test.Arrange([Windows.Rect]::new(0,0,540,100))
        $sample=[Windows.Media.Imaging.RenderTargetBitmap]::new(540,100,96,96,[Windows.Media.PixelFormats]::Pbgra32)
        $sample.Render($test);$data=[byte[]]::new(540*100*4);$sample.CopyPixels($data,2160,0)
        $ink=$inkType.GetMethod('Extract',$stat).Invoke($null,@($data,540,100,[IntPtr]::Zero))
        Check ($ink.Mask.IsFrozen -and $ink.Mask.PixelWidth -gt 30) 'Native multilingual mask'
        $type.GetMethod('ShowInk',$inst).Invoke($w,@($ink))
        Check ($w.FindName('Glyphs').Visibility -eq 'Visible' -and $w.FindName('Words').Visibility -eq 'Collapsed') 'Duplicate captions'
        $glyphs=$w.FindName('Glyphs')
        Check ($glyphs.Stretch -eq 'None' -and $null -eq $glyphs.OpacityMask -and $glyphs.Source.IsFrozen) 'Double sampling'
        $render=$inkType.GetMethod('Render',$inst)
        foreach($dpi in 1.,1.25,1.5,2.){
            $image=$render.Invoke($ink,@($dpi,[Windows.Media.Colors]::White))
            Check ($image.PixelWidth -le [math]::Ceiling(370*$dpi) -and $image.PixelHeight -le [math]::Ceiling(58*$dpi) -and
                [math]::Abs($image.DpiX-96*$dpi) -lt .01) "Wrong lyric density $dpi"
            $buf=[byte[]]::new($image.PixelWidth*$image.PixelHeight*4)
            $image.CopyPixels($buf,$image.PixelWidth*4,0)
            Check ($buf -contains 255 -and $buf -contains 0) 'Empty mask'
        }
        $before=$glyphs.Source
        $w.Foreground=if($w.Foreground.Color.R -gt 128){[Windows.Media.Brushes]::Black}else{[Windows.Media.Brushes]::White}
        Check (![object]::ReferenceEquals($before,$glyphs.Source)) 'No lyric colour update'
    }
    'PASS no shadow or Viewbox on text; 12 native DPI samples and live colour changes'
    $type.GetMethod('Caption',$inst).Invoke($w,@('回到文字',''))
    Check ($w.FindName('Glyphs').Visibility -eq 'Collapsed' -and $w.FindName('Words').Visibility -eq 'Visible') 'Return to timed text'
    "PASS: native glyph masks (Russian, French, Japanese), back to text, no duplicated text layer"
}finally{$w.Close()}
"PASS: local LRC, strip scope, $n placements, 30/60/144 Hz, spring settling, glass and reveal"
if($Player -or $Handover -or $Minimized){
    $read=$playerType.GetMethod('Read',$stat)
    $hostId=0
    $changes=0;$count=0;$last='';$name='';$parked=0;$masks=0;$times=@()
    for($i=0;$i -lt 8;$i++){
        if($i){Start-Sleep -Milliseconds 810}
        $watch=[Diagnostics.Stopwatch]::StartNew()
        if($Minimized){
            $pair=$playerType.GetMethod('SampleMinimized',$stat).Invoke($null,@('',[Threading.CancellationToken]::None))
            Check ($pair.Handle -and $playerType.GetMethod('MinimizedPlayer',$stat).Invoke($null,@($pair.Handle,$pair.Pid,$pair.Player))) 'Expected a separate strip belonging to a minimized player'
            Check (!$playerType.GetMethod('MinimizedPlayer',$stat).Invoke($null,@($pair.Handle,[uint32]$PID,$pair.Player))) 'Wrong PID admitted'
        }else{
            $work=$read.Invoke($null,@('',[Threading.CancellationToken]::None))
            Check ($work.Wait(4800)) 'Player lyric scan timed out'
            $pair=$work.GetAwaiter().GetResult()
        }
        if($Handover -and $pair.Handle){
            $owner=$lease.GetMethod('GetPropW',$stat).Invoke($null,@($pair.Handle,'TideDesktop.Lyrics.Island.v1'))
            $saved=$lease.GetMethod('GetPropW',$stat).Invoke($null,@($pair.Handle,'TideDesktop.Lyrics.Origin.v2'))
            if($owner -and $saved -and $lease.GetMethod('Parked',$stat).Invoke($null,@($pair.Handle))){
                if(!$hostId){
                    $proc=Get-Process -Id $owner.ToInt32() -ErrorAction Stop
                    Check ($proc.Name -in 'TideDock','AI-Island' -and
                      $lib.Location -in $proc.Modules.FileName) 'Unexpected lyric host or DLL'
                    $hostId=$proc.Id
                }
                if($owner.ToInt32() -eq $hostId){$parked++}
            }
        }
        if($i){$times+=$watch.Elapsed.TotalMilliseconds}
        $ink=$pair.GetType().GetProperty('Ink',$inst).GetValue($pair)
        if($ink){
            $masks++;$bmp=$ink.Mask;$stride=4*$bmp.PixelWidth
            $pixels=[byte[]]::new($stride*$bmp.PixelHeight);$bmp.CopyPixels($pixels,$stride,0)
            $stamp=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($pixels))
        }elseif($pair.Main){$stamp=$pair.Main}else{continue}
        if($last -and $stamp -ne $last){$changes++}
        $last=$stamp;$name=$pair.Player;$count++
    }
    "PLAYER: $name  nonempty=$count/8  changes=$changes glyphs=$masks warmMedianMs=$([int](@($times|Sort-Object)[3]))"
    if($Minimized){
        Check ($count -gt 0) 'Minimized player did not expose lyrics'
        'PASS: same-PID minimized player 8/8; desktop strip sampled without showing player'
    }
    if($Handover){
        "HANDOVER: original strip outside desktop=$parked/8"
        Check ($parked -eq 8 -and $count -gt 0) 'Live handover not verified'
    }
    if($CheckRepark){
        # Opt-in: emulate a layout change on the verified desktop-lyrics HWND
        # only. Expose one pixel, never activate, resize or touch playback.
        $hw=$pair.Handle
        function SameLease{
            $playerType.GetMethod('Match',$stat).Invoke($null,@($hw,$pair.Pid)) -and
                $lease.GetMethod('GetPropW',$stat).Invoke($null,@($hw,'TideDesktop.Lyrics.Island.v1')) -eq $owner -and
                $lease.GetMethod('GetPropW',$stat).Invoke($null,@($hw,'TideDesktop.Lyrics.Origin.v2')) -eq $saved
        }
        function IsParked{$lease.GetMethod('Parked',$stat).Invoke($null,@($hw))}
        $boxArgs=[object[]]@($hw,$null)
        Check ((SameLease) -and (IsParked) -and $lease.GetMethod('GetWindowRect',$stat).Invoke($null,$boxArgs)) 'Lease changed'
        $box=$boxArgs[1]
        $y=$lease.GetMethod('GetSystemMetrics',$stat).Invoke($null,@(77))-($box.Bottom-$box.Top)+1
        function ShiftStrip([int]$top){
            $lease.GetMethod('SetWindowPos',$stat).Invoke($null,@($hw,[IntPtr]::Zero,$box.Left,$top,0,0,[uint32]1557))
        }
        try{
            $timer=[Diagnostics.Stopwatch]::StartNew()
            Check (ShiftStrip $y) 'Could not displace leased strip'
            while(!(IsParked) -and $timer.ElapsedMilliseconds -lt 2500){Start-Sleep -Milliseconds 12}
            $elapsed=$timer.ElapsedMilliseconds
            Check ((SameLease) -and (IsParked)) 'Did not repark or lost original coordinates'
            Start-Sleep -Milliseconds 380
            Check ((SameLease) -and (IsParked)) 'Lease not stable after repair'
            "PASS: reparked in $elapsed ms without replacing owner or original coordinates"
        }finally{
            if((SameLease) -and !(IsParked)){$null=ShiftStrip $box.Top}
        }
    }
}
