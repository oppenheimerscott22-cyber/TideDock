param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$a=[Reflection.Assembly]::LoadFrom((Join-Path $AppPath 'TideDock.Panels.dll'))
$bounds=$a.GetType('TideDock.Panels.DesktopPanel').GetMethod('BatteryBounds',[reflection.bindingflags]'NonPublic,Static')
$passed=0
foreach($monitor in @(@(0,0,3840,2160),@(-1440,-108,1440,2560),@(1920,-900,1280,720),@(0,0,1024,768))){
 $left,$top,$w,$h=$monitor
 foreach($dpi in 1.0,1.25,1.5,1.75,2.0){
  $bar=$top+$h-[int](64*$dpi)
  $margin=[int](16*$dpi)
  foreach($x in @($left,($left+36),($left+[int]($w/2)),($left+$w-35),($left+$w-1))){
   $r=$bounds.Invoke($null,@($left,$top,$w,$bar,$dpi,$x,1052.0,748.0))
   if($r.X -lt ($left+$margin) -or $r.Y -lt ($top+$margin) -or ($r.X+$r.Width) -gt ($left+$w-$margin) -or
      ($r.Y+$r.Height) -ne ($bar-[int](10*$dpi)) -or $r.Width -lt 1 -or $r.Height -lt 1){throw "outside: $r"}
   if($x -eq ($left+$w/2) -and [math]::Abs($x-$r.X-$r.Width/2) -gt .5){throw "anchor: $r"}
   $passed++
  }
 }
}
"PASS $passed battery positions across 4 screens / 5 scales"
