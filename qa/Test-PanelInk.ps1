# Run on a Windows desktop with transparency enabled. Does not write Windows settings.
param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'))
$target=$AppPath
$ErrorActionPreference='Stop';Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$lib=[Reflection.Assembly]::LoadFrom((Join-Path $target 'TideDock.Panels.dll'))
$t=$lib.GetType('TideDock.Panels.DesktopPanel',$true)
$binding=[Reflection.BindingFlags]'Instance,NonPublic'
[Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
function GetInk([Windows.DependencyObject]$o){
 if($o -is [Windows.Controls.TextBlock] -or $o -is [Windows.Controls.TextBox]){$o}
 for($i=0;$i -lt [Windows.Media.VisualTreeHelper]::GetChildrenCount($o);$i++){
  GetInk ([Windows.Media.VisualTreeHelper]::GetChild($o,$i))
 }
}
foreach($n in 0..2){
 $p=[Activator]::CreateInstance($t,@($n,[Action]{},[Action[int]]{}))
 try {
 $p.ShowActivated=$false;$p.Left=-16000;$p.Top=-16000;$p.Show();$p.UpdateLayout()
 $layers=$t.GetField('layers',$binding).GetValue($p)
 foreach($liquid in $false,$true,$false){
 $p.LiquidGlass=$liquid
 foreach($night in $false,$true){
 $t.GetMethod("ApplyTheme",$binding).Invoke($p,@($night));$p.UpdateLayout()
 $l=$layers[0];$actual=$l.GetType().GetField("acrylic",$binding).GetValue($l)
 if($n -eq 0 -and !$liquid -and !$night){"System acrylic: $actual"}
 foreach($layer in $layers){
  if($layer.GetType().GetField('acrylic',$binding).GetValue($layer)){continue}
  $tint=$layer.GetType().GetField('appliedTint',$binding).GetValue($layer).ToString('X8')
  $expected=if($liquid){'14090909'}elseif($night){'A6101114'}else{'A6F6F7F9'}
  if($tint -ne $expected){throw "Panel $n live tint $tint expected $expected"}
 }
 $texts=@(GetInk $p)
 $edges=@($texts|? {$null -ne $_.Effect -and $_.Effect.GetType().Name -eq "InkEdge"})
 $edits=@($texts|? {$_ -is [Windows.Controls.TextBox]})
 $edgedEdits=@($edges|? {$_ -is [Windows.Controls.TextBox]})
 if($n -eq 1 -and !$night){
  if($texts.Count -lt 2 -or ($texts|? {$null -ne $_.Effect})){throw 'Light Start has a glow, shadow or missing content'}
  if(($texts|? {$_.Foreground.Color -eq '#FF080B10'}).Count -lt 1){throw 'Missing solid ink on light Start'}
 }elseif((!$liquid -and ($edges.Count -le 1 -or $edgedEdits.Count -ne $edits.Count)) -or ($liquid -and $edges.Count)){throw "Effects not bound on $n"}
 if(!$liquid -and ($edges |? {($_.Effect.Rim.R -eq 0) -ne $night})){throw "Stale edge $n"}
 }
 }
 }finally{$p.Close()}
}
"PASS: 3 panels, live light/dark glass tint and ink, classic/liquid/classic, no glow on light Start"
$effectType=$lib.GetType('TideDock.Panels.InkEdge',$true)
foreach($night in $false,$true){
 $sample=[Windows.Controls.Canvas]::new();$sample.Width=48;$sample.Height=32
 $inner=[Windows.Controls.Border]::new();$inner.Width=12;$inner.Height=12;$inner.Background=if($night){[Windows.Media.Brushes]::White}else{[Windows.Media.Brushes]::Black}
 $inner.Effect=$effectType.GetMethod('For',[Reflection.BindingFlags]'Static,NonPublic').Invoke($null,@($night))
 [Windows.Controls.Canvas]::SetLeft($inner,14);[Windows.Controls.Canvas]::SetTop($inner,8)
 $null=$sample.Children.Add($inner)
 $sample.Measure([Windows.Size]::new(48,32));$sample.Arrange([Windows.Rect]::new(0,0,48,32));$sample.UpdateLayout()
 $rt=[Windows.Media.Imaging.RenderTargetBitmap]::new(48,32,96,96,[Windows.Media.PixelFormats]::Pbgra32)
 $rt.Render($sample)
 $pixels=[byte[]]::new(48*32*4);$rt.CopyPixels($pixels,48*4,0)
 # The fill is opaque at 14..25. Only the adjacent pixels get contrast.
 $expected=if($night){198}else{212}
 foreach($x in 0..47){
    $i=(14*48+$x)*4
    $opacity=if($x -in 13,26){$expected}elseif($x -in 14..25){255}else{0}
    if([math]::Abs([int]$pixels[$i+3]-$opacity) -gt 1){throw "Unexpected coverage at $x"}
    if($x -in 13,26 -and ($pixels[$i] -eq 0) -ne $night){throw "Wrong edge polarity"}
 }
}
"PASS: one physical pixel of local contrast, no fill outside the edge"
