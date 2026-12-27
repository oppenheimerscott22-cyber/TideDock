param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$lib=[Reflection.Assembly]::LoadFrom((Join-Path $AppPath 'TideDock.dll'))
$panels=[Reflection.Assembly]::LoadFrom((Join-Path $AppPath 'TideDock.Panels.dll'))
$type=$lib.GetType('TideDock.Native.ShellLiquid',$true)
$static=[Reflection.BindingFlags]'Static,NonPublic'
# Only touch a disposable test HWND. Exercise both recovery and yield-to-system.
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class ProbeBackdrop {
 [DllImport("dwmapi.dll")]static extern int DwmGetWindowAttribute(IntPtr h,int key,out int value,int size);
 [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(IntPtr h,int key,ref int value,int size);
 public static int Read(IntPtr h)=>DwmGetWindowAttribute(h,38,out int v,4)==0?v:-1;
 public static bool Set(IntPtr h,int v)=>DwmSetWindowAttribute(h,38,ref v,4)==0;
}
'@
$window=[Windows.Window]::new()
$owner=$lib.GetType('TideDock.Native.ShellBackdrop',$true)
$take=$owner.GetMethod('Acquire',[Reflection.BindingFlags]'Instance,NonPublic')
$lease=[Activator]::CreateInstance($owner,$true)
try{
 $hwnd=[Windows.Interop.WindowInteropHelper]::new($window).EnsureHandle()
 foreach($previous in 0,1,2,3,4){
  if(![ProbeBackdrop]::Set($hwnd,$previous)){throw 'test DWM unavailable'}
  if(!$take.Invoke($lease,@($hwnd)) -or [ProbeBackdrop]::Read($hwnd) -ne 1){throw 'double shell material'}
  $lease.Dispose()
  if([ProbeBackdrop]::Read($hwnd) -ne $previous){throw "shell backdrop $previous not returned"}
 }
 $recover=$owner.GetMethod('RecoverLaunch',[Reflection.BindingFlags]'Instance,NonPublic')
 if(!$take.Invoke($lease,@($hwnd)) -or ![ProbeBackdrop]::Set($hwnd,4)){throw 'settling frame'}
 if(!$recover.Invoke($lease,@()) -or [ProbeBackdrop]::Read($hwnd) -ne 1){throw 'missed initial backdrop reset'}
 $lease.Dispose()
 if(!$take.Invoke($lease,@($hwnd)) -or ![ProbeBackdrop]::Set($hwnd,2)){throw 'switch failed'}
 if($recover.Invoke($lease,@())){throw 'reclaimed external change'}
 $lease.Dispose()
 if([ProbeBackdrop]::Read($hwnd) -ne 2){throw 'overwrote newer shell material'}
 'PASS 5 DWM modes suspended and restored; external change preserved'
}finally{$lease.Dispose();$window.Close()}
$rect=$lib.GetType('TideDock.Native.Win32+RECT',$true)
$clip=$type.GetMethod('QuickSurface',$static)
$mix=$type.GetMethod('Mix',$static)
function Bounds([int]$x,[int]$y,[int]$width,[int]$height){
    $r=[Activator]::CreateInstance($rect)
    $r.Left=$x;$r.Top=$y;$r.Right=$x+$width;$r.Bottom=$y+$height
    return $r
}
foreach($scale in 1.0,1.25,1.5,1.75,2.0){
    $w=[int](384*$scale)
    $h=[int](408*$scale)
    foreach($x in -1324,0,2124){
        $frame=Bounds $x -13 $w 2062
        $region=Bounds 0 (2062-$h) $w $h
        $b=$clip.Invoke($null,@($frame,$region,$scale))
        if($b.Left -ne $x+12*$scale -or $b.Right -ne $x+$w-12*$scale -or
           $b.Top -ne 2049-$h+8*$scale -or $b.Bottom -ne 2049-12*$scale){throw "shadow inset $x $scale"}
        foreach($invalid in @((Bounds 0 0 $w 2062),(Bounds -1 0 $w $h),(Bounds 0 0 0 0),(Bounds 0 1900 $w $h))){
            if($clip.Invoke($null,@($frame,$invalid,$scale)).Right -ne 0){throw 'invalid region accepted'}
        }
        $small=Bounds 0 0 $w $h
        if($clip.Invoke($null,@($small,$small,$scale)).Right -ne 0){throw 'entire host accepted'}
    }
}
'PASS 15 native flyout clips, negative monitor coordinates and 75 invalid/oversized regions'
function Lightness([double]$v){
    $v/=255
    if($v -le 0.04045){return $v/12.92}
    return [math]::Pow(($v+0.055)/1.055,2.4)
}
# Synthetic foreground/background endpoints. Do not mistake this for
# measuring glyph antialiasing or disabled controls on a physical display.
$minimum=100
foreach($dark in $true,$false){
    foreach($quick in $false,$true){
        $m=$mix.Invoke($null,@($quick,$dark))
        $a=$m.Item1/255.0
        if($a -lt .71 -or $a -gt .75){throw "unexpected native mix $a"}
        if($m.Item2 -ne [TideDock.Panels.CapsuleGlass]::TintArgb){throw 'capsule wash drift'}
        $ta=($m.Item2 -shr 24)/255.0
        $tone=($m.Item2 -shr 8) -band 255
        foreach($wall in 0..255){
            $base=($ta*$tone+(1-$ta)*$wall)*(1-$a)
            $light=if($dark){255}else{235}
            $shade=if($dark){60}else{35}
            $ratio=((Lightness ($light*$a+$base))+.05)/((Lightness ($shade*$a+$base))+.05)
            $minimum=[math]::Min($minimum,$ratio)
        }
    }
}
if($minimum -lt 5.0){throw "primary ink contrast $minimum"}
"PASS 1024 primary ink samples; minimum modeled ratio $([math]::Round($minimum,2)):1"
