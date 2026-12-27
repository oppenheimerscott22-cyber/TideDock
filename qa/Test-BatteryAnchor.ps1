param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$a=[Reflection.Assembly]::LoadFrom((Join-Path $AppPath 'TideDock.Panels.dll'))
$bounds=$a.GetType('TideDock.Panels.DesktopPanel').GetMethod('BatteryBounds',[reflection.bindingflags]'Public,Static')
$passed=0
foreach($monitor in @(@(0,0,3840,2160),@(-1440,-108,1440,2560),@(1920,-900,1280,720),@(0,0,1024,768))){
 $left,$top,$w,$h=$monitor
 foreach($dpi in 1.0,1.25,1.5,1.75,2.0){
  $bar=$top+$h-[int](64*$dpi)
  $margin=[int](16*$dpi)
  foreach($x in @($left,($left+36),($left+[int]($w/2)),($left+$w-35),($left+$w-1))){
   $r=$bounds.Invoke($null,@($left,$top,$w,$bar,$dpi,$x,1052.0,692.0))
   if($r.X -lt ($left+$margin) -or $r.Y -lt ($top+$margin) -or ($r.X+$r.Width) -gt ($left+$w-$margin) -or
      ($r.Y+$r.Height) -ne ($bar-[int](10*$dpi)) -or $r.Width -lt 1 -or $r.Height -lt 1){throw "outside: $r"}
   if($x -eq ($left+$w/2) -and [math]::Abs($x-$r.X-$r.Width/2) -gt .5){throw "anchor: $r"}
   $passed++
  }
 }
}
"PASS $passed battery positions across 4 screens / 5 scales"
$lib=[Reflection.Assembly]::LoadFrom((Join-Path $AppPath 'TideDock.dll'))
$shell=$lib.GetType('TideDock.Native.ShellAdapter',$true)
$static=[Reflection.BindingFlags]'Static,NonPublic'
$theme=$shell.GetMethod('ThemeKey',$static)
foreach($kind in 'Settings','Start','Notifications','Explorer'){
 $expected=if($kind -eq 'Explorer'){'AppsUseLightTheme'}else{'SystemUsesLightTheme'}
 if($theme.Invoke($null,@($kind)) -ne $expected){throw "Wrong native theme source $kind"}
}
foreach($dark in $false,$true){
 $surface=$shell.GetMethod('Profile',$static).Invoke($null,@('Settings',$dark))
 $tint=if($dark){0x09FFFFFF}else{0x55FFFFFF}
 if($surface.Flag -ne 8 -or $surface.Tint -ne $tint){throw "Settings theme $dark"}
}
'PASS native theme routing and original light/dark Settings profile values'
$mayRaise=$shell.GetMethod('MayRaise',$static)
foreach($case in @(@(1,1,2,120,1),@(1,2,2,145,1),@(1,0,2,150,1),@(1,3,2,200,0),@(1,1,2,1800,0),@(1,1,0,150,0))){
 $actual=$mayRaise.Invoke($null,@([intptr]$case[0],[intptr]$case[1],[intptr]$case[2],[long]$case[3]))
 if($actual -ne [bool]$case[4]){throw "Settings foreground guard $case"}
}
'PASS settings activation, unrelated focus, timeout and missing target guards'
