param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationFramework,PresentationCore
[Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
$t=[Reflection.Assembly]::LoadFrom("$AppPath\TideDock.Panels.dll").GetType('TideDock.Panels.DesktopPanel',$true)
$token=[Threading.CancellationToken]::None
$st=[reflection.bindingflags]'NonPublic,Static'
$dir=[io.directory]::CreateDirectory((Join-Path $PSScriptRoot ("org-test-"+[guid]::NewGuid())))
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
 $scan=$t.GetMethod('DetectOrganizers',$st)
 $args1=@($root,"$root\local","$root\roaming","$root\desktop","$root\docs")
 if($scan.Invoke($null,$args1).Count){throw 'false detection'}
 $tx=[io.directory]::CreateDirectory("$root\roaming\Tencent\DeskGo\Config")
 $qh=[io.directory]::CreateDirectory("$root\roaming\360DesktopLite")
 $one=[io.directory]::CreateDirectory("$root\异地 目录\甲").FullName
 $two=[io.directory]::CreateDirectory("$root\异地 目录\乙").FullName
 $three=[io.directory]::CreateDirectory("$root\异地 目录\丙").FullName
 $txfile="$tx\Settings.ini"
 $qhfile="$qh\layout.json"
 $xmlfile="$qh\config.xml"
 [io.file]::WriteAllText($txfile,"[Store]$( [char]10 )StoragePath=%USERPROFILE%\异地 目录\甲")
 @{boxes=@(@{folderPath=$two},@{folderPath=$two});history=@{savePath=$root}}|ConvertTo-Json -Depth 5|Set-Content $qhfile
 [io.file]::WriteAllText($xmlfile,"<settings><add key='BoxDir' value='$three'/></settings>")
 $beforeHash=(Get-FileHash $txfile,$qhfile,$xmlfile).Hash -join ','
 $entries=$scan.Invoke($null,$args1)
 $entries|%{"$($_.Name) $(Split-Path $_.Path -Leaf)"}
 if($entries.Count -ne 3 -or $one -notin $entries.Path -or $two -notin $entries.Path -or $three -notin $entries.Path){throw 'relocated vendor config'}
 if(((Get-FileHash $txfile,$qhfile,$xmlfile).Hash -join ',') -ne $beforeHash){throw 'layout changed'}
 'PASS candidate INI JSON XML, duplicate, history and untouched config'
 $d=[io.directory]::CreateDirectory("$root\local\DeskBox\data")
 $target=[io.directory]::CreateDirectory("$root\relocated").FullName
 @{defaultManagedStorageRootPath=$target}|ConvertTo-Json|Set-Content "$d\settings.json"
 [io.file]::WriteAllText("$d\widget-layout.json",'{')
 $before=(Get-FileHash "$d\settings.json").Hash
 $found=$scan.Invoke($null,$args1)
 if($found.Count -ne 4 -or $found[0].Path -ne $target -or (Get-FileHash "$d\settings.json").Hash -ne $before){throw 'redirect'}
 $actual=$scan.Invoke($null,@($HOME,$env:LOCALAPPDATA,$env:APPDATA,[environment]::GetFolderPath('DesktopDirectory'),[environment]::GetFolderPath('MyDocuments')))
 $actual|select Name,Path
 $p=[Activator]::CreateInstance($t,@(0,[Action]{},[Action[int]]{}))
 $p.ConfigureWorkspace($root)
 $p.ShowActivated=$false;$p.Left=-16000;$p.Top=-16000;$p.Show();Pump
 Click '桌面收纳';Pump
 (FindControl $p '软件名称').Text='Fixture'
 (FindControl $p '粘贴其他收纳软件的分类目录').Text=$target
 Click '添加入口'
 if(!(FindControl $p $target)){throw 'link'}
 Click '仅移除潮汐入口'
 if(!(Test-Path $target) -or (FindControl $p $target)){throw 'unlink'}
 'PASS empty, relocated, bad JSON, add and unlink'
}finally{if($p){$p.Close();Pump};$dir.Delete($true)}
