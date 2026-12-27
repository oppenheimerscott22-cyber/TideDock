# Geometry regression tests. Uses no real tray window or pointer input.
param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$a=[reflection.assembly]::LoadFrom((Join-Path $AppPath 'TideDock.dll'))
$method=$a.GetType('TideDock.Views.TrayGlass').GetMethod('Aligned',[reflection.bindingflags]'Static,NonPublic')
$mask=$a.GetType('TideDock.Views.TrayGlass').GetMethod('IconRegion',[reflection.bindingflags]'Static,NonPublic')
Add-Type -Name Mask -Namespace TideDockQA -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("gdi32.dll")]public static extern bool PtInRegion(System.IntPtr r,int x,int y);
[System.Runtime.InteropServices.DllImport("gdi32.dll")]public static extern bool DeleteObject(System.IntPtr h);
'@
foreach($dpi in 1.0,1.25,1.5,1.75,2.0){
 foreach($count in 1,4,7,19,20,21){
   $side=[int](40*$dpi)
   $edge=[int](17*$dpi)
   $w=[int]([math]::Min(5,$count)*$side+2*$edge)
   $h=[int]([math]::Ceiling($count/5)*$side+2*$edge)
   $cells=[Windows.Rect[]]@(for($j=0;$j -lt $count;$j++){
     [Windows.Rect]::new($edge+$side*($j%5),$edge+$side*[math]::Floor($j/5),$side,$side)
   })
   if(!$method.Invoke($null,@($cells,$w,$h,$dpi))){throw "valid grid rejected $dpi $count"}
   foreach($hot in @([Windows.Rect]::Empty,$cells[0])){
     $region=$mask.Invoke($null,@($cells,$hot,$dpi))
     try{
       if(!$region -or [TideDockQA.Mask]::PtInRegion($region,6,6)){throw 'tray background leak'}
       foreach($c in $cells){
         $y=[int]($c.Y+$side/2)
         if(![TideDockQA.Mask]::PtInRegion($region,[int]($c.X+$side/2),$y)){throw 'icon clipped'}
         if([TideDockQA.Mask]::PtInRegion($region,[int]($c.X+4),$y) -ne $c.Equals($hot)){throw 'wrong hover area'}
       }
     }finally{if($region){$null=[TideDockQA.Mask]::DeleteObject($region)}}
   }
   if($method.Invoke($null,@($cells,$w,($h+12),$dpi))){throw 'unsettled layout accepted'}
   if($count -gt 1){
     $cells[0]=$cells[1]
     if($method.Invoke($null,@($cells,$w,$h,$dpi))){throw 'overlap accepted'}
   }
 }
}
'PASS tray: 30 layouts at 5 scales, 60 native masks, motion and overlap rejection'
