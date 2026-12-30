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
try{
 $root=$dir.FullName
 $sub=[io.directory]::CreateDirectory("$root\Tencent Files\12345\nt_qq\nt_data\File")
 [io.file]::WriteAllText("$sub\a.txt","")
 [io.file]::WriteAllText("$sub\b.part","")
 $d=$t.GetMethod('ResolveInbox',$st).Invoke($null,@([string[]]@(),[string[]]@($root)))
 if($d[$sub.FullName] -ne 'QQ'){throw 'QQNT'}
 $d=$t.GetMethod('ReceiveFolders',$st).Invoke($null,(,[string[]]@("自定义|$root","QQ|$sub")))
 $rows=$t.GetMethod('Incoming',$st).Invoke($null,@($d,$false,$token))

 if(@($rows|? {$_.Path.StartsWith($root)}).Count -ne 1){throw 'nested'}
 $p=[Activator]::CreateInstance($t,@(0,[Action]{},[Action[int]]{}))
 $p.ShowActivated=$false;$p.Left=-16000;$p.Top=-16000;$p.Show();Pump
 Click '智能收件箱';Click 'QQ';Click '添加软件或接收目录'
 $n=FindControl $p '软件名称'
 if($n.Text -ne 'QQ'){throw 'prefill'}
 $n.Text='样例软件'
 (FindControl $p '接收文件夹路径（可粘贴）').Text=$root
 Click '保存来源'
 if($p.InboxSources[0] -ne "样例软件|$root"){throw 'binding'}
 Click '微信';Click '样例软件'
 $list=FindControl $p '当前文件夹内容'
 if($list.Items.Count -ne 1 -or $list.Items[0].Type -ne '样例软件'){throw "list count $($list.Items.Count)"}
 $saved=$p.InboxSources
 $p.Close()
 $p=[Activator]::CreateInstance($t,@(0,[Action]{},[Action[int]]{}))
 $p.InboxSources=$saved
 $p.ShowActivated=$false;$p.Left=-16000;$p.Top=-16000;$p.Show();Pump
 Click '智能收件箱';Click '样例软件';Click '收件来源'
 $list=FindControl $p '当前文件夹内容'
 $list.SelectedItem=($list.Items|? Path -eq $root)
 Click '移除收件来源（保留文件）'
 if($p.InboxSources.Count -or !(Test-Path "$sub\a.txt")){throw 'remove'}
 $cache="$root\catalog"
 $null=$t.GetMethod('BuildNames',$st).Invoke($null,@($cache,[string[]]@($root),[Action[long]]{},$token))
 $p.ConfigureWorkspace($cache)
 $map=$t.GetMethod('PanelInbox',[reflection.bindingflags]'Instance,NonPublic').Invoke($p,@([string[]]@(),$token))
 if($map[$sub.FullName] -ne 'QQ'){throw 'relocated QQ via local index'}
 'PASS relocated QQ via local index'
 'PASS QQNT detection, nested sources, incomplete filtering, custom channel, restore and unbind'
}finally{if($p){$p.Close()};$dir.Delete($true)}
