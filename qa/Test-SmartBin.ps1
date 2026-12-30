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
 for($retry=0;!$b -and $retry -lt 6;$retry++){Pump;$b=FindControl $p $name};if(!$b){throw "missing $name visible=$($p.IsVisible) line=$($MyInvocation.ScriptLineNumber)"}
 $b.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent,$b));Pump
}
try{
 $root=$dir.FullName
 $name=[guid]::NewGuid().ToString()+".txt"
 $path=Join-Path $root $name
 [io.file]::WriteAllText($path,'TideDock fixture')
 Add-Type -AssemblyName Microsoft.VisualBasic
 [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteFile($path,'OnlyErrorDialogs','SendToRecycleBin')
 $p=[Activator]::CreateInstance($t,@(0,[Action]{},[Action[int]]{}))
 $p.ShowActivated=$false;$p.ShowInTaskbar=$false;$p.Opacity=0;$p.Left=-16000;$p.Top=-16000;$p.Show();$t.GetField("leaveWatch",[Reflection.BindingFlags]"NonPublic,Instance").GetValue($p).Stop();Pump
 Click '智能回收站'
 $list=FindControl $p '回收站项目'
 1..15|%{if(!$list.Items.Count){Pump}}

 if(!$list.Items.Count){throw 'empty'}
 $search=FindControl $p '搜索文件名、原路径、收件软件或类型'
 $search.Text=$name;Pump
 Click '文档'
 if($list.Items.Count -ne 1 -or $list.Items[0].Path -ne $path){throw 'wrong item'}
 Click '图片'
 if($list.Items.Count){throw 'filter'}
 Click '近 7 天'
 if($list.Items.Count -ne 1 -or $list.Items[0].Path -ne $path){throw 'wrong item'}
 $list.SelectedIndex=0;Pump
 [io.file]::WriteAllText($path,'Existing')
 Click '还原到原位置';Click '还原到原位置';Pump
 if([io.file]::ReadAllText($path) -ne 'Existing'){throw 'conflict'}
 [io.file]::Move($path,"$root\existing.txt")
 if($list.Items.Count -ne 1 -or $list.Items[0].Path -ne $path){throw 'conflict lost'}
 $list.SelectedIndex=0;Pump
 Click '还原到原位置';Click '取消还原'
 if(Test-Path $path){throw 'cancel'}
 if($list.SelectedItem.Path -ne $path){throw 'selection'}
 Click '还原到原位置';Click '还原到原位置'
 1..13|%{if(!(Test-Path $path)){Pump}}
 if(!(Test-Path $path) -or [io.file]::ReadAllText($path) -ne 'TideDock fixture'){throw 'restore'}
 'PASS recycle UI, exact path, category, time, conflict protection, cancel and recover'
}finally{if($p){$p.Close();Pump};$dir.Delete($true)}
