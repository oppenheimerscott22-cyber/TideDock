param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'),[switch]$Live)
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
        $layers=$t.GetField('layers',$binding).GetValue($p)
        if($Live){
            $p.ShowActivated=$false;$p.ShowInTaskbar=$false
            $p.Left=-12000;$p.Top=-12000;$p.Show();$p.UpdateLayout()
            if(!$layers.Count){throw "No glass layers on panel $n; check accessibility and transparency"}
        }
        $body=$stage.Children[$stage.Children.Count-2]
        foreach($liquid in @($false,$true,$false,$true)){
            $p.LiquidGlass=$liquid
            $field=$t.GetField('fieldFill',$binding).GetValue($p)
            if($field.Color.A -gt 32){throw 'Opaque field fill'}
            if($n -eq 3 -and $field.Color.A -and $field.Color.R -ne 255){throw 'Dark search tile'}
            if(!$p.TryFindResource('GlassEdit')){throw 'Missing transparent editor'}
            if($n -eq 2 -and !$liquid -and $layers.Count -and $t.GetField('card',$binding).GetValue($p).Color.A -ne 0){throw 'Opaque notification'}
            foreach($layer in $layers){
                if($layer.GetType().GetField('liquid',$binding).GetValue($layer) -ne $liquid){throw 'Wrong glass mode'}
                if($Live -and !$layer.Live){throw "Composition fallback on panel $n liquid=$liquid"}
            }
            if(![object]::ReferenceEquals($body,$stage.Children[$stage.Children.Count-2])){throw 'Lost page on material switch'}
        }
        if($stage.Children.Count -ne 2 -or $stage.Height -ne 692){throw "Floating caption or missing panel body: $n"}
        if($layers.Count -and $layers.Count -ne @(1,1,4,1)[$n]){throw "Missing glass layers: $n"}
        if($stage.Children[0].Margin.Top -ne 0){throw "Unexpected title gap: $n"}
        $root=$stage.Children[0]
        $nav=[Windows.Markup.XamlWriter]::Save($root)
        if($nav -match 'ToolTip="(最小化|关闭)"' -or $p.ShowInTaskbar){throw "Unexpected caption or task entry: $n"}
        $leave=$t.GetMethod('LeaveDue',$binding)
        foreach($test in @(@(0,0,1,0),@(0,0,5000,0),@(1,0,5020,0),@(0,0,5030,0),@(1,0,5150,0),@(0,1,5500,0),@(0,1,6500,0),@(0,0,6700,0),@(0,0,6879,0),@(0,0,6880,1))){
            if($leave.Invoke($p,@([bool]$test[0],[bool]$test[1],[long]$test[2])) -ne [bool]$test[3]){throw "Leave regression $n : $test"}
        }
        if($nav -match 'ToolTip="(开始|文件|通知|设置)"'){throw 'Shared navigation found'}
        $null=([Windows.Interop.WindowInteropHelper]::new($p)).EnsureHandle()
        if($Live){
            "Panel $n : $($layers.Count) live layers, classic and liquid, gap=$($root.Margin.Top)"
            $t.GetMethod('WatchPointer',$binding).Invoke($p,@())
            if($p.IsVisible -or $t.GetField('leaveWatch',$binding).GetValue($p).IsEnabled){throw "Auto hide failed $n"}
            $p.Show();$p.UpdateLayout()
            $t.GetMethod('WatchPointer',$binding).Invoke($p,@())
            if(!$p.IsVisible){throw "Panel hid before entry: $n"}
            $p.Hide()
        }
    }
    $handles=$windows|ForEach-Object{([Windows.Interop.WindowInteropHelper]::new($_)).Handle}|Sort-Object -Unique
    if($handles.Count -ne 4 -or $handles -contains [IntPtr]::Zero){throw 'Expected four independent HWNDs'}
    $windows[1].Close()
    foreach($n in 0,2,3){if($t.GetField('dead',$binding).GetValue($windows[$n])){throw 'Closing one panel closed another'}}
    'PASS: four independent HWNDs, in-place liquid/classic switching, immutable identities, no shared navigation; isolated close'
} finally {
    [Threading.SynchronizationContext]::SetSynchronizationContext($old)
    foreach($p in $windows){if(!$t.GetField('dead',$binding).GetValue($p)){$p.Close()}}
}
