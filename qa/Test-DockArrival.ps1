#requires -Version 7.6
# -Render only uses hidden WPF test windows. No Explorer lease, registry or input.
param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'),[switch]$Render)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,WindowsBase,PresentationCore,System.Windows.Forms
$a=[Reflection.Assembly]::LoadFrom((Get-Item "$AppPath\TideDock.dll").FullName)
$static=[Reflection.BindingFlags]'NonPublic,Public,Static'
$inst=[Reflection.BindingFlags]'NonPublic,Public,Instance'
$t=$a.GetType('TideDock.Views.DockArrival',$true)
$allowed=$t.GetMethod('Allowed',$static)
$shell=$t.GetMethod('Shell',$static)
$icon=$t.GetMethod('Icon',$static)
$tray=$t.GetMethod('Tray',$static)
$duration=$t.GetField('Duration',$static).GetRawConstantValue()
function Check($ok,$msg){if(!$ok){throw $msg}}
foreach($motion in $true,$false){foreach($os in $true,$false){foreach($contrast in $true,$false){
    Check ($allowed.Invoke($null,@($motion,$os,$contrast)) -eq ($motion -and $os -and !$contrast)) 'Motion gate'
}}}
foreach($hz in 60,90,120,144,165,240){
    foreach($width in 195.0,720.0,1141.5,2048.0,3800.0){
        $last=0.0
        for($frame=0;$frame -le $hz;$frame++){
            $ms=1000.0*$frame/$hz
            $r=$shell.Invoke($null,@($ms,$width,60.0))
            Check ($r.Width -ge $last -and $r.Width -ge $r.Height -and $r.Height -ge 8 -and
                $r.Left -ge 0 -and $r.Right -le $width+.001 -and $r.Top -ge 0 -and $r.Bottom -le 60.001) 'Glass out of bounds'
            Check ([Math]::Abs($r.Left+$r.Right-$width) -lt .001) 'Not centred'
            $last=$r.Width
            $alpha=$tray.Invoke($null,@($ms))
            Check ($alpha -ge 0 -and $alpha -le 1 -and ($r.Width -eq $width -or $alpha -eq 0)) 'Tray ahead of glass'
        }
        Check ($r.Equals([Windows.Rect]::new(0,0,$width,60)) -and $alpha -eq 1) 'Final shell'
    }
    $rise=$false
    for($frame=0;$frame -le $hz;$frame++){
        $ms=1000.0*$frame/$hz
        $inner=$icon.Invoke($null,@($ms,0.0))
        $outer=$icon.Invoke($null,@($ms,-.91))
        Check ($outer.Equals($icon.Invoke($null,@($ms,.91)))) 'Asymmetric reveal'
        Check ($inner.Item1 -ge $outer.Item1 -and $outer.Item1 -ge 0 -and $inner.Item1 -le 1) 'Cascade order'
        if($inner.Item3 -lt 0){$rise=$true}
    }
    Check ($rise -and $outer.Item1 -eq 1 -and $outer.Item2 -eq 1 -and $outer.Item3 -eq 0) 'Icon settling'
}
"PASS: $duration ms, 6 refresh rates, 5 widths, 8 motion policies, symmetrical wave, tray, exact endpoint"
if(!$Render){return}
if([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA'){throw 'Use pwsh -STA'}
$native=[Runtime.InteropServices.NativeLibrary]::Load((Get-Item "$AppPath\TideGlass.dll").FullName)
$null=[Runtime.InteropServices.NativeLibrary]::GetExport($native,'GlassReveal')
$barType=$a.GetType('TideDock.Views.TideBar',$true)
$deskType=$a.GetType('TideDock.Native.Desk',$true)
$entry=$a.GetType('TideDock.Services.DockApp',$true)
$apps=[Array]::CreateInstance($entry,10)
for($i=0;$i -lt $apps.Length;$i++){
    $apps[$i]=$entry.GetConstructors()[0].Invoke(@("app$i","key$i","T$i",$null,[IntPtr[]]@(),$null))
}
function Field($name){$barType.GetField($name,$inst).GetValue($bar)}
function Call($name,$values){$barType.GetMethod($name,$inst).Invoke($bar,$values)}
$empty=[Collections.Generic.HashSet[string]]::new()
foreach($scale in 1.0,1.5){
    $desk=$deskType.GetConstructors()[0].Invoke(@([IntPtr]::Zero,0,0,1920,1080,$scale,$true))
    $bar=$barType.GetConstructors()[0].Invoke(@($desk,$null,[Action]{},[Action]{}))
    try{
        $bar.Motion=$true;$bar.Links=$false
        Call Update @($apps,$false)
        Check ($bar.HasGlass) 'Missing GPU surface'
        $width=Field width
        $baseline=$null
        foreach($ms in -1.0,0.0,165.0,325.0,452.0,590.0,760.0){
            if($ms -eq 0){Call BeginArrival @()}
            if($ms -ge 0){Call StepArrival @($ms)}
            Call Draw @([Environment]::TickCount64,$empty,$null,'')
            $v=Field paint
            $bitmap=[Windows.Media.Imaging.RenderTargetBitmap]::new([int][Math]::Ceiling($width),60,96,96,[Windows.Media.PixelFormats]::Pbgra32)
            $bitmap.Render($v)
            $stride=$bitmap.PixelWidth*4
            $data=[byte[]]::new($stride*60)
            $bitmap.CopyPixels($data,$stride,0)
            $hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($data))
            if($ms -eq -1){$baseline=$hash}
            if($ms -eq 0){Check ($hash -ne $baseline -and (Field revealing) -and (Field tray).Opacity -eq 0) 'First-frame flash'}
            if($ms -eq 590){Check ((Field tray).Opacity -gt 0 -and (Field tray).Opacity -lt 1) 'Tray opacity'}
            if($ms -eq 760){Check ($hash -eq $baseline -and !(Field revealing) -and (Field tray).Opacity -eq 1 -and $bar.HasGlass) 'Final visual changed'}
        }
        Call BeginArrival @()
        $bar.Motion=$false;Call StepArrival @(75.0)
        Check (!(Field revealing) -and (Field tray).Opacity -eq 1) 'Disable while playing'
        "PASS: actual off-screen TideBar, GPU clip, WPF baseline pixels, interruption at scale $scale"
    }finally{$bar.Dispose()}
}
