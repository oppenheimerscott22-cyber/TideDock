# Run on a Windows desktop with transparency enabled. Does not write Windows settings.
param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'))
$target=$AppPath
$ErrorActionPreference='Stop';Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$lib=[Reflection.Assembly]::LoadFrom((Join-Path $target 'TideDock.Panels.dll'))
$t=$lib.GetType('TideDock.Panels.DesktopPanel',$true)
$binding=[Reflection.BindingFlags]'Instance,NonPublic'
$switchInk=$t.GetMethod('DarkInk',[Reflection.BindingFlags]'Static,NonPublic')
foreach($prior in $false,$true){
 foreach($level in 0,95,118,144,255){
  $wanted=if($level -eq 118){$prior}else{$level -gt 118}
  if($switchInk.Invoke($null,@($level,$prior)) -ne $wanted){throw "Unstable ink for $level"}
 }
}
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class PanelDwm {
 [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h,int key,out int value,int size);
 public static int Read(IntPtr h)=>DwmGetWindowAttribute(h,38,out int v,4)==0?v:-1;
}
'@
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
 $textInk=$t.GetField('Ink',$binding).GetValue($p)
 $railInk=$p.Resources['InkText']
 if($textInk.IsFrozen -or $railInk.Color -ne $textInk.Color -or [object]::ReferenceEquals($textInk,$railInk)){
   throw "Frozen or stale live ink on panel $n"
 }
 $l=$layers[0];$actual=$l.GetType().GetField("acrylic",$binding).GetValue($l)
 if($n -eq 0 -and !$liquid -and !$night){"System acrylic: $actual"}
 foreach($layer in $layers){
  if($liquid){
   $back=$layer.GetType().GetField('hwnd',$binding).GetValue($layer)
   $face=$t.GetField('handle',$binding).GetValue($p)
   if($layer.GetType().GetField('acrylic',$binding).GetValue($layer) -or
      [PanelDwm]::Read($back) -ne 1 -or [PanelDwm]::Read($face) -ne 1){throw "Panel $n double backdrop"}
  }
  if($layer.GetType().GetField('acrylic',$binding).GetValue($layer)){continue}
  $tint=$layer.GetType().GetField('appliedTint',$binding).GetValue($layer).ToString('X8')
  $expected=if($liquid){'14090909'}elseif($night){'A6101114'}else{'A6F6F7F9'}
  if($tint -ne $expected){throw "Panel $n live tint $tint expected $expected"}
 }
 $texts=@(GetInk $p)
 if($texts.Count -lt 2 -or ($texts|? {$null -ne $_.Effect})){throw "Panel $n has a text effect or missing content"}
 if([Windows.Media.TextOptions]::GetTextRenderingMode($p) -ne 'Grayscale'){throw "Unexpected text rendering mode on $n"}
 if($n -eq 1 -and !($texts|? {$_ -is [Windows.Controls.TextBox]})){throw 'Missing search field'}
 $ink=if($night){'#FFFFFFFF'}elseif($n -eq 1){'#FF080B10'}else{'#FF0B1017'}
 if(!($texts|? {$_.Foreground.Color -eq $ink})){throw "No solid text in $ink on panel $n"}
 }
 }
 }finally{$p.Close()}
}
if($lib.GetType('TideDock.Panels.InkEdge')){throw 'Legacy glyph edge filter still bundled'}
$dock=[Reflection.Assembly]::LoadFrom((Join-Path $target 'TideDock.dll'))
$factory=$dock.GetType('TideDock.Views.CardSkin',$true).GetMethod('Text')
foreach($name in '输入法 · 选择后切换','快速设置','音量 30%','English','任务栏提示'){
 $label=$factory.Invoke($null,@($name,13.0,$null))
 if($label.Effect -or $label.Foreground.Color.A -ne 255){throw "Outlined or faded ink: $name"}
}
"PASS: three panels, both themes, classic/liquid/classic, no DWM backdrop in liquid mode, solid menu and quick labels"
