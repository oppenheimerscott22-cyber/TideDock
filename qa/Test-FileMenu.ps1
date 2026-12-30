param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationFramework,PresentationCore
[Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
$t=[Reflection.Assembly]::LoadFrom("$AppPath\TideDock.Panels.dll").GetType('TideDock.Panels.DesktopPanel',$true)
$token=[Threading.CancellationToken]::None
$st=[reflection.bindingflags]'NonPublic,Static'
$dir=[io.directory]::CreateTempSubdirectory('inboxTest')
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
function Menu{
 $event=[Windows.Input.KeyEventArgs]::new([Windows.Input.Keyboard]::PrimaryDevice,[Windows.PresentationSource]::FromVisual($list),0,[Windows.Input.Key]::Apps)
 $event.RoutedEvent=[Windows.Input.Keyboard]::PreviewKeyDownEvent
 $list.RaiseEvent($event);Pump
}
try{
 $root=$dir.FullName
 $dest=[io.directory]::CreateDirectory("$root\out").FullName
 $name=[guid]::NewGuid().ToString()
 [io.file]::WriteAllText("$root\$name.txt",'a')
 [io.file]::WriteAllText("$root\$name.md",'b')
 $p=[Activator]::CreateInstance($t,@(0,[Action]{},[Action[int]]{}))
 $p.ShowActivated=$false;$p.Left=-16000;$p.Top=-16000;$p.Show();Pump
 $flags=[reflection.bindingflags]'NonPublic,Instance'
 $tab=$t.GetField('tabs',$flags).GetValue($p)[0];$tab.Path=$root
 $t.GetField('reload',$flags).GetValue($p).Invoke();Pump
 $list=FindControl $p '当前文件夹内容'
 $list.SelectedItem=($list.Items|? Name -eq "$name.txt")
 Menu
 Click '重命名'
 (FindControl $p '新名称').Text="$name-new.txt"
 Click '保存新名称';Pump
 if(!(Test-Path "$root\$name-new.txt")){throw 'rename'}
 Menu;Click '全选'
 if($list.SelectedItems.Count -ne 3){throw 'select'}
 Menu;Click '移到回收站';Click '取消文件操作'
 'menu, select, rename and cancel OK'
 $paths=[string[]]@("$root\$name-new.txt","$root\$name.md")
 $op=$t.GetMethod('ShellBatch',$st)
 if($op.Invoke($null,@($paths,$dest)) -ne 2){throw 'move'}
 'move OK'
 $paths=[string[]]@("$dest\$name-new.txt","$dest\$name.md")
 if($op.Invoke($null,@($paths,$null)) -ne 2){throw 'bin'}
 $ns=(New-Object -ComObject Shell.Application).Namespace(10)
 $matches=@($ns.Items()|?{$_.Name.StartsWith($name) -and $_.ExtendedProperty('System.Recycle.DeletedFrom') -eq $dest})
 if($matches.Count -ne 2){throw 'missing recycle'}
 foreach($i in $matches){$i.InvokeVerb('undelete')}
 Pump
 'batch recycle OK'
}finally{if($p){$p.Close()};$dir.Delete($true)}
