# Synthetic hot paths. No live media, clipboard, shell lease or visible window.
param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'),[switch]$Baseline)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework,System.Windows.Forms,System.Drawing
$inst=[Reflection.BindingFlags]'Instance,Public,NonPublic'
$stat=[Reflection.BindingFlags]'Static,Public,NonPublic'
$island=[Reflection.Assembly]::LoadFrom((Resolve-Path "$AppPath\Island\AI-Island.dll"))
$ink=$island.GetType('AI_Island.Services.LyricInk',$true)
$extract=$ink.GetMethod('Extract',$stat)
$w=1100;$h=114
$data=[byte[]]::new($w*$h*4)
$params=[object[]]@($data,$w,$h,[IntPtr]17)
# Opaque strokes are invariant under the player's alpha conversion.
foreach($pair in $false,$true){
  [Array]::Clear($data)
  for($y=8;$y -lt 105;$y++){
    if($y -gt 48 -and (!$pair -or $y -lt 66)){continue}
    for($x=22;$x -lt 1040;$x+=11){$data[($y*$w+$x)*4]=255}
  }
  1..10|ForEach-Object{$first=$extract.Invoke($null,$params)}
  $mask=$ink.GetProperty('Mask',$inst);$tr=$ink.GetProperty('Translation',$inst)
  if(!$first -or [bool]$tr.GetValue($first) -ne $pair){throw 'synthetic input failed'}
  $before=[GC]::GetAllocatedBytesForCurrentThread()
  for($i=0;$i -lt 120;$i++){$next=$extract.Invoke($null,$params)}
  $alloc=[long](([GC]::GetAllocatedBytesForCurrentThread()-$before)/120)
  $same=[object]::ReferenceEquals($mask.GetValue($first),$mask.GetValue($next))
  "lyrics pair=$pair repeated-mask=$same allocated=$alloc bytes/sample"
  if(!$Baseline -and (!$same -or $alloc -gt 16384)){throw 'repeated raster allocation'}
  $data[(18*$w+23)*4]=255
  $change=$extract.Invoke($null,$params)
  if([object]::ReferenceEquals($mask.GetValue($next),$mask.GetValue($change))){throw 'stale glyphs'}
}
if(!$Baseline){
  $words=$island.GetType('AI_Island.Services.PlayerWords',$true)
  $words.GetField('scratch',$stat).SetValue($null,$data)
  $words.GetMethod('ReleaseFrames',$stat).Invoke($null,@())
  if($null -ne $words.GetField('scratch',$stat).GetValue($null)){throw 'retained capture buffer'}
  foreach($key in 'primary','locked','pattern'){
    if($null -ne $ink.GetField($key,$stat).GetValue($null)){throw "retained lyric state: $key"}
  }
}
$null=[Runtime.InteropServices.NativeLibrary]::Load((Get-Item "$AppPath\TideGlass.dll").FullName)
$a=[Reflection.Assembly]::LoadFrom((Resolve-Path "$AppPath\TideDock.dll"))
$barType=$a.GetType('TideDock.Views.TideBar',$true)
$deskType=$a.GetType('TideDock.Native.Desk',$true)
$entry=$a.GetType('TideDock.Services.DockApp',$true)
$apps=[Array]::CreateInstance($entry,22)
$icon=[Windows.Interop.Imaging]::CreateBitmapSourceFromHIcon([Drawing.SystemIcons]::Application.Handle,[Windows.Int32Rect]::Empty,[Windows.Media.Imaging.BitmapSizeOptions]::FromEmptyOptions())
foreach($i in 0..21){$apps[$i]=$entry.GetConstructors()[0].Invoke(@("app$i","test$i","T$i",$icon,[IntPtr[]]@((101+$i)),$null))}
$busy=[Collections.Generic.HashSet[string]]::new()
foreach($item in $apps){$null=$busy.Add($item.Key);break}
$method=$barType.GetMethod('Render',$inst)
$sig=[Runtime.CompilerServices.RuntimeHelpers]::GetUninitializedObject($method.GetParameters()[4].ParameterType)
$sig.GetType().GetField('_playingProcess',$inst).SetValue($sig,'')
$pos=[Activator]::CreateInstance($method.GetParameters()[1].ParameterType)
$args1=[object[]]@([Environment]::TickCount64,$pos,[IntPtr]::Zero,$busy,$sig)
$desk=$deskType.GetConstructors()[0].Invoke(@([IntPtr]::Zero,0,0,2560,1440,1.0,$true))
$bar=$barType.GetConstructors()[0].Invoke(@($desk,$null,[Action]{},[Action]{}))
$show=$barType.GetField('showing',$inst)
try{
  $bar.Links=$true;$bar.Update($apps,$false)
  $barType.GetField('sysDirty',$inst).SetValue($bar,$false)
  $show.SetValue($bar,$true)
  1..15|ForEach-Object{$on=$method.Invoke($bar,$args1)}
  if(!$on){throw 'activity did not wake'}
  $before=[GC]::GetAllocatedBytesForCurrentThread()
  for($i=0;$i -lt 360;$i++){$on=$method.Invoke($bar,$args1)}
  $alloc=[long](([GC]::GetAllocatedBytesForCurrentThread()-$before)/360)
  "dock active=1 slots=$($apps.Length) allocated=$alloc bytes/frame"
  $layer=$barType.GetField('effects',$inst)
  if(!$Baseline -and (!$layer -or $layer.GetValue($bar).ContentBounds.IsEmpty)){throw 'missing activity'}
  $busy.Clear()
  $null=$method.Invoke($bar,$args1)
  if($method.Invoke($bar,$args1)){throw 'idle render loop'}
  if(!$Baseline -and !$layer.GetValue($bar).ContentBounds.IsEmpty){throw 'stale effect'}
  if(!$Baseline){
    $sig.GetType().GetField('_playingProcess',$inst).SetValue($sig,"$($apps[0].Key).exe")
    if(!$method.Invoke($bar,$args1) -or $layer.GetValue($bar).ContentBounds.IsEmpty){throw 'no playback overlay'}
    $bar.Links=$false
    if($method.Invoke($bar,$args1) -or !$layer.GetValue($bar).ContentBounds.IsEmpty){throw 'links off did not stop'}
    $bar.Links=$true
    if(!$method.Invoke($bar,$args1) -or $layer.GetValue($bar).ContentBounds.IsEmpty){throw 'missing meter after toggle'}
    $sig.GetType().GetField('_playingProcess',$inst).SetValue($sig,'')
    if($method.Invoke($bar,$args1) -or !$layer.GetValue($bar).ContentBounds.IsEmpty){throw 'ghost meter'}
  }
  'PASS: synthetic single/dual lyric rows, live changes, dock activity and idle'
}finally{$show.SetValue($bar,$false);$bar.Dispose()}
