param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$lib=[Reflection.Assembly]::LoadFrom((Join-Path $AppPath 'TideDock.Panels.dll'))
$t=$lib.GetType('TideDock.Panels.DesktopPanel',$true)
$binding=[Reflection.BindingFlags]'Instance,NonPublic'
if(!$t.GetField('page',$binding).IsInitOnly -or $t.GetMethod('ShowPage',$binding)){throw 'Mutable panel identity'}
$old=[Threading.SynchronizationContext]::Current
[Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
$windows=@()
try {
    foreach($n in 0..3){
        $p=[Activator]::CreateInstance($t,@($n,[Action]{},[Action[int]]{}))
        $windows+=$p
        if($p.Title -ne ('潮汐坞 · '+@('文件','开始','通知','设置')[$n])){throw 'Wrong window title'}
        $stage=$t.GetField('stage',$binding).GetValue($p)
        if($stage.Children.Count -lt 3){throw 'Missing panel body'}
        $root=$stage.Children[0]
        $nav=[Windows.Markup.XamlWriter]::Save($root)
        if($nav -match 'ToolTip="(开始|文件|通知|设置)"'){throw 'Shared navigation found'}
        $null=([Windows.Interop.WindowInteropHelper]::new($p)).EnsureHandle()
    }
    $handles=$windows|ForEach-Object{([Windows.Interop.WindowInteropHelper]::new($_)).Handle}|Sort-Object -Unique
    if($handles.Count -ne 4 -or $handles -contains [IntPtr]::Zero){throw 'Expected four independent HWNDs'}
    $windows[1].Close()
    foreach($n in 0,2,3){if($t.GetField('dead',$binding).GetValue($windows[$n])){throw 'Closing one panel closed another'}}
    'PASS: four independent HWNDs, immutable identities, no shared navigation; isolated close'
} finally {
    [Threading.SynchronizationContext]::SetSynchronizationContext($old)
    foreach($p in $windows){if(!$t.GetField('dead',$binding).GetValue($p)){$p.Close()}}
}
