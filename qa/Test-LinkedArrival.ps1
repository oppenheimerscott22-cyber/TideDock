#requires -Version 7.6
# Hidden WPF components only; no real agent feed, media commands or global changes.
param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'))
$ErrorActionPreference='Stop'
if([threading.thread]::CurrentThread.ApartmentState -ne 'STA'){throw 'Use pwsh -STA'}
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework,System.Windows.Forms
$hostDll=[Reflection.Assembly]::LoadFrom((Get-Item "$AppPath\TideDock.dll").FullName)
$islandDll=[Reflection.Assembly]::LoadFrom((Get-Item "$AppPath\Island\AI-Island.dll").FullName)
$static=[Reflection.BindingFlags]'Static,NonPublic,Public'
$inst=[Reflection.BindingFlags]'Instance,NonPublic,Public'
$type=$islandDll.GetType('AI_Island.Views.IslandWindow',$true)
$top=$type.GetMethod('TopShell',$static)
$bottom=$hostDll.GetType('TideDock.Views.DockArrival',$true).GetMethod('Shell',$static)
function Assert($ok,$name){if(!$ok){throw $name}}
foreach($hz in 60,90,120,144,165,240){
    foreach($width in 360.,600.,914.,1228.){
        for($i=0;$i -le $hz;$i++){
            $ms=1000.*$i/$hz
            $upper=$top.Invoke($null,@($ms,$width))
            $lower=$bottom.Invoke($null,@($ms,$width,44.))
            Assert ([Math]::Abs($upper.Bottom+$lower.Top-44) -lt .001 -and $upper.Width -eq $lower.Width -and
              $upper.Height -eq $lower.Height -and $upper.X -eq $lower.X) 'Not mirrored'
        }
        Assert ($upper.Equals([Windows.Rect]::new(0,0,$width,44))) 'Incorrect end bounds'
    }
}
'PASS: shared clock geometry, 6 frame rates, 4 capsule widths'
$w=[Activator]::CreateInstance($type)
function Call($name,$args0){$type.GetMethod($name,$inst).Invoke($w,$args0)}
function Field($name){$type.GetField($name,$inst).GetValue($w)}
function InkHash {
    $root=$w.Content
    $root.Measure([Windows.Size]::new(600,44));$root.Arrange([Windows.Rect]::new(0,0,600,44));$root.UpdateLayout()
    $bmp=[Windows.Media.Imaging.RenderTargetBitmap]::new(900,66,144,144,[Windows.Media.PixelFormats]::Pbgra32)
    $bmp.Render($root)
    $data=[byte[]]::new(900*66*4)
    $bmp.CopyPixels($data,3600,0)
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($data))
}
try{
    $root=$w.FindName('Root');$card=$w.FindName('Card')
    $face=$w.FindName('ArrivalFace');$time=$w.FindName('TextRow');$rail=$w.FindName('RailReveal');$line=$w.FindName('FlowLane')
    $sheen=$w.FindName('GlassSheen').Background
    $w.FindName('TxtTime').Text='08:30';$w.FindName('TxtCenter').Text='Tide'
    $w.FindName('FlowLane').Visibility='Visible'
    foreach($split in 0.,1.){
        Call DrawSplit @($split)
        $base=InkHash
        $seam=$card.Child.Clip;$width=$card.Width
        $type.GetField('_awaitingArrival',$inst).SetValue($w,$true)
        foreach($ms in 0.,50.,160.,268.,342.,425.,481.,559.,720.){
            Call DrawArrival @($ms)
            $hash=InkHash
            if($ms -le 160){Assert ($face.Clip.Rect.Height -gt 0 -and $time.Opacity -eq 0 -and $rail.Opacity -eq 0 -and $hash -ne $base) 'Early flash'}
            if($ms -eq 342){Assert ($time.Opacity -gt $rail.Opacity -and $line.Opacity -eq 0) 'Content ordering'}
            if($ms -gt 480){Assert ($null -eq $face.Clip -and $line.Opacity -gt 0) 'Stuck aperture'}
            Assert ($card.Width -eq $width -and [object]::ReferenceEquals($card.Child.Clip,$seam)) 'Split overwritten'
        }
        Call EndArrival @($false)
        Assert ((InkHash) -eq $base -and $line.Opacity -eq 1 -and $root.Opacity -eq 1 -and $null -eq $face.Clip) 'Post entrance pixels or light changed'
        Assert ([object]::ReferenceEquals($sheen,$w.FindName('GlassSheen').Background)) 'Material changed'
    }
    Call PrepareArrival @($true)
    if(Field _awaitingArrival){
        Assert ($root.Opacity -eq 0) 'Cold first frame'
        Call ArrivalLoaded @()
        Assert ((Field _arrivalLimit).IsEnabled) 'No fallback'
        $cue=[Diagnostics.Stopwatch]::GetTimestamp()
        Call ReceiveArrival @($cue,$true)
        Assert ((Field _queuedCue) -eq $cue) 'Cue before Loaded was lost'
        Call ReceiveArrival @([long]0,$false)
        Assert ($null -eq (Field _arrivalLimit) -and $root.Opacity -eq 1 -and !(Field _awaitingArrival)) 'Cancel before Loaded'
        Call ReceiveArrival @($cue,$true)
        Assert ((Field _queuedCue) -eq 0 -and $root.Opacity -eq 1) 'Stale boot replay'
    }
    'PASS: first frame, typing and agent phases, split clips, unchanged final glass pixels, fallback, cancel, no duplicate boot cue'
}finally{
    $type.GetMethod('AllowClose',$static).Invoke($null,@())
    $w.Close()
}
