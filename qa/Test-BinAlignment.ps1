param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationFramework,PresentationCore
[Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
$t=[Reflection.Assembly]::LoadFrom("$AppPath\TideDock.Panels.dll").GetType('TideDock.Panels.DesktopPanel',$true)
$token=[Threading.CancellationToken]::None
$st=[reflection.bindingflags]'NonPublic,Static'

function Pump{1..6|%{$p.Dispatcher.Invoke([Action]{},[Windows.Threading.DispatcherPriority]::ApplicationIdle);Start-Sleep -Milliseconds 35};$p.UpdateLayout()}
function FindControl($o,$name){
 if($o.IsVisible -and [Windows.Automation.AutomationProperties]::GetName($o) -eq $name){return $o}
 for($i=0;$i -lt [Windows.Media.VisualTreeHelper]::GetChildrenCount($o);$i++){
  $x=FindControl ([Windows.Media.VisualTreeHelper]::GetChild($o,$i)) $name
  if($x){return $x}
 }
}
function Click($name){
 $b=FindControl $p $name
 if(!$b){throw "missing $name"}
 $b.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent,$b));Pump
}

function Verify($name){
 $b=FindControl $p $name
 if(!$b){throw "Missing $name"}
 $label=$b.Content.Child
 if($label -is [Windows.Controls.Grid]){$label=$label.Children[1]}
 $pt=$label.TranslatePoint([Windows.Point]::new($label.ActualWidth/2,$label.ActualHeight/2),$b)
 if($label.TextAlignment -ne 'Center' -or [math]::Abs($pt.X-$b.ActualWidth/2) -gt 1 -or [math]::Abs($pt.Y-$b.ActualHeight/2) -gt 1){throw "offset: $name $pt"}
 "PASS center $name"
}
try{
 $p=[Activator]::CreateInstance($t,@(0,[Action]{},[Action[int]]{}))
 $p.ShowActivated=$false;$p.Opacity=0;$p.Left=-16000;$p.Top=-16000;$p.Show();$t.GetField("leaveWatch",[Reflection.BindingFlags]"NonPublic,Instance").GetValue($p).Stop();Pump
 Verify '智能回收站'
 Click '智能回收站'
 $list=FindControl $p '回收站项目'
 1..15|%{if(!$list.Items.Count){Pump}}
 foreach($key in '全选当前列表','全不选','还原到原位置','彻底删除','一键清空','刷新回收站','文档'){Verify $key}
 if($list.Items.Count){
  Click '全选当前列表'
  if($list.SelectedItems.Count -ne $list.Items.Count){throw 'select all'}
  Click '全不选'
  if($list.SelectedItems.Count){throw 'unselect'}
  'PASS select and unselect'
 }
}finally{if($p){$p.Close();Pump}}
