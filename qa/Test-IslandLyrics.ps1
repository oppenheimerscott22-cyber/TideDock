#requires -Version 7.6
# Synthetic tests by default. -Player checks the local lyric bridge without logging any text.
param([string]$Dll=(Join-Path $PSScriptRoot '..\app\Island\AI-Island.dll'),[switch]$Player,[string]$RenderTo)
$ErrorActionPreference='Stop'
if([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA'){ throw 'Run pwsh -STA' }
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework,UIAutomationClient,UIAutomationTypes
$lib=[Reflection.Assembly]::LoadFrom((Get-Item $Dll).FullName)
$stat=[Reflection.BindingFlags]'Static,NonPublic,Public'
$inst=[Reflection.BindingFlags]'Instance,NonPublic,Public'
$sheet=$lib.GetType('AI_Island.Services.LyricSheet',$true)
$playerType=$lib.GetType('AI_Island.Services.PlayerWords',$true)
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
}finally{$w.Close()}
"PASS: local LRC, strip scope, $n placements, 30/60/144 Hz, spring settling, glass and reveal"
if($Player){
    $read=$playerType.GetMethod('Read',$stat)
    $changes=0;$count=0;$last='';$name=''
    for($i=0;$i -lt 8;$i++){
        if($i){Start-Sleep -Milliseconds 810}
        $work=$read.Invoke($null,@('',[Threading.CancellationToken]::None))
        Check ($work.Wait(4800)) 'Player lyric scan timed out'
        $pair=$work.GetAwaiter().GetResult()
        if(!$pair.Main){continue}
        if($last -and $pair.Main -ne $last){$changes++}
        $last=$pair.Main;$name=$pair.Player;$count++
    }
    "PLAYER: $name  nonempty=$count/8  changes=$changes"
}
