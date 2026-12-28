param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'),[switch]$CheckLocal)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,WindowsBase,PresentationCore
$t=[Reflection.Assembly]::LoadFrom((Join-Path $AppPath 'TideDock.Panels.dll')).GetType('TideDock.Panels.DesktopPanel',$true)
$flags=[Reflection.BindingFlags]'NonPublic,Static'
$read=$t.GetMethod('Library',$flags)
$ct=[Threading.CancellationToken]::None
$root=[IO.Directory]::CreateTempSubdirectory('DockQA')
$sub=$root.CreateSubdirectory('镜头')
$files=@("$root\photo.JPG","$sub\photo.jpg","$sub\preview.MOV","$sub\未完成.mp4.tmp")
try{
    foreach($f in $files){[IO.File]::WriteAllText($f,'fixture')}
    foreach($name in '图片','视频','媒体来源'){
        $rows=$read.Invoke($null,@($name,[string[]]@($root.FullName),[string[]]@($sub.FullName,$root.FullName),$ct))
        if($rows.Count -ne $(if($name -eq '视频'){1}else{2})){throw "bad count: $name"}
        if($name -eq '视频' -and $rows[0].Path -ne $files[2]){throw "bad video"}
    }
    if(@($files|Where-Object {!(Test-Path -LiteralPath $_)}).Count){throw 'source changed'}
}finally{
    foreach($f in $files){[IO.File]::Delete($f)}
    $sub.Delete();$root.Delete()
}
'PASS source overlap, nested paths, same names, case, temporary file, originals'
if($CheckLocal){
    $auto=[string[]]@($t.GetMethod('AutoFolders',$flags).Invoke($null,@()))
    "Known Downloads: "+$t.GetMethod('DownloadsFolder',$flags).Invoke($null,@())
    "Ready drives: "+$t.GetMethod('Drives',$flags).Invoke($null,@()).Count
    foreach($kind in '媒体来源','图片','视频'){
        $timer=[Diagnostics.Stopwatch]::StartNew()
        $rows=$read.Invoke($null,@($kind,$auto,[string[]]@(),$ct))
        "$kind $($rows.Count) items, $($timer.ElapsedMilliseconds) ms"
    }
}
[Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
$p=[Activator]::CreateInstance($t,@(0,[Action]{},[Action[int]]{}))
try{
    $reload=$t.GetField('reload','Instance,NonPublic').GetValue($p)
    if(!$reload){throw 'panel not ready'}
    $tab=$t.GetField('tabs','Instance,NonPublic').GetValue($p)[0]
    foreach($view in '此电脑','图片','视频','媒体来源','此电脑'){
        $tab.Path=$view;$reload.Invoke()
        if($t.GetField('folderGeneration','Instance,NonPublic').GetValue($p) -lt 2){throw 'not reloaded'}
    }
    'PASS hidden panel: load, switch, cancel, close'
}finally{$p.Close()}
