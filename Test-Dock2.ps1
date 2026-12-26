# Local regression tests. No mouse input, window movement, or Taskband writes.
param([string]$AppPath=(Join-Path $PSScriptRoot 'app'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,UIAutomationTypes,UIAutomationClient
$a=[Reflection.Assembly]::LoadFrom("$AppPath\TideDock.dll")
$static=[Reflection.BindingFlags]'NonPublic,Public,Static'
$instance=[Reflection.BindingFlags]'NonPublic,Public,Instance'
$script:n=0
function Verify($check,$why){if(!$check){throw $why};$script:n++}
$fit=$a.GetType('TideDock.Views.TideBar',$true).GetMethod('Fit',$static)
$zones=$a.GetType('TideDock.Views.DockSystemZone',$true)
$script:menu=0;$script:tray=0
$zone=[Activator]::CreateInstance($zones,@([Action]{$script:menu++},[Action]{$script:tray++}))
try{
 $hit=$zones.GetMethod('ActionId',$instance)
 foreach($w in 72,91,116,117,145,151,184,218,222,260,284){
   $seen=@()
   for($x=-1;$x -le $w;$x++){
      $id=$hit.Invoke($zone,@([double]$x,[double]$w))
      if($x -eq -1 -or $x -eq $w){Verify ($id -eq '') 'off edge'}else{
        Verify ($id -ne '') 'dead slot'
        if($seen.Count -eq 0 -or $seen[-1] -ne $id){Verify ($id -notin $seen) 'overlapping controls';$seen+=@($id)}
      }
   }
   Verify ($seen[0] -eq 'Tray' -and $seen[-1] -eq 'Clock') 'system order'
   $zone.Click(5,$w,$false);$zone.Click(5,$w,$true)
 }
 Verify ($script:tray -eq 11 -and $script:menu -eq 11) 'tray invokes tray only'
 foreach($width in 360,540,720,960,1080,1280,1440,1920,2560,3840){
   $tw=$zone.Width([math]::Clamp([double]($width*.35),72.0,284.0))
   $prev=0
   foreach($i in 0..130){
      $f=$fit.Invoke($null,@([double]$width,[double]$tw,$i))
      Verify ($f.Item4+.0001 -ge $prev -and $f.Item4 -le $width-15.9999) 'capsule width'
      Verify ($f.Item1 -ge [math]::Min(1,$i) -and $f.Item1 -le $i) 'slot count'
      Verify ($f.Item3 -ge 24 -and $f.Item3 -le 32 -and $f.Item3 -le $f.Item2-7.999) 'icon spacing'
      if($f.Item3 -lt 32 -or $f.Item1 -lt $i){Verify ($f.Item4 -ge $width-16.001) 'premature shrink'}
      $prev=$f.Item4
   }
 }
 $time=$a.GetType('TideDock.Views.TideDesktop',$true).GetMethod('AwakeMs',$static)
 $then=$time.Invoke($null,$null);Start-Sleep -Milliseconds 145
 Verify ($time.Invoke($null,$null) -gt $then) 'active timer'
 $screen=$a.GetType('TideDock.Native.Desk',$true).GetMethod('List',$static).Invoke($null,$null)
 Verify ($screen.Length -gt 0) 'no display'
 $catalog=[Activator]::CreateInstance($a.GetType('TideDock.Services.DockCatalog',$true))
 try{
   $monitors=[intptr[]]@($screen|% Monitor)
   $scan=$catalog.Scan($monitors)
   foreach($monitor in $monitors){
      $items=$scan[$monitor]
      Verify ($items.Length -eq @($items.Id|sort-object -Unique).Length) 'duplicate ids'
      $windows=@($items|% Windows)
      Verify ($windows.Length -eq @($windows|sort-object -Unique).Length) 'duplicate windows'
      $nullIcons=@($items|?{$null -eq $_.Icon}).Length
      "monitor $monitor : $($items.Length) apps, $($windows.Length) windows, $nullIcons fallback icons"
      foreach($it in $items){Verify ($null -eq $it.Icon -or $it.Icon.IsFrozen) 'unfrozen icon'}
   }
 }finally{$catalog.Dispose()}
}finally{$zone.Dispose()}
"PASS $script:n checks"
