# Geometry regression tests. Uses no real tray window or pointer input.
param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$a=[reflection.assembly]::LoadFrom((Join-Path $AppPath 'TideDock.dll'))
$method=$a.GetType('TideDock.Views.TrayGlass').GetMethod('Aligned',[reflection.bindingflags]'Static,NonPublic')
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
   if($method.Invoke($null,@($cells,$w,($h+12),$dpi))){throw 'unsettled layout accepted'}
   if($count -gt 1){
     $cells[0]=$cells[1]
     if($method.Invoke($null,@($cells,$w,$h,$dpi))){throw 'overlap accepted'}
   }
 }
}
'PASS tray: 30 layouts at 5 scales, motion and overlap rejection'
