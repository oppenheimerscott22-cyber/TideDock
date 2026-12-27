param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'),[switch]$Live)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$lib=[Reflection.Assembly]::LoadFrom((Join-Path $AppPath 'TideDock.Panels.dll'))
$t=$lib.GetType('TideDock.Panels.DesktopPanel',$true)
$binding=[Reflection.BindingFlags]'Instance,NonPublic'
$static=[Reflection.BindingFlags]'Static,NonPublic'
$dock=[Reflection.Assembly]::LoadFrom((Join-Path $AppPath 'TideDock.dll'))
$hover=$dock.GetType('TideDock.Views.TideBar').GetMethod('CanHoverStart',$static)
foreach($case in @(@(0,249,0,0,0,0),@(0,250,0,0,0,1),@(0,300,1,0,0,0),@(0,500,0,1,0,0),@(0,400,0,0,1,0),@(1,600,0,0,0,0),@(-2,450,0,0,0,0))){
    if($hover.Invoke($null,@($case[0],[long]$case[1],[bool]$case[2],[bool]$case[3],[bool]$case[4])) -ne [bool]$case[5]){throw "Start hover $case"}
}
$bridge=$t.GetMethod('OverStart',$static)
foreach($x in @(-1236,1105)){
    $button=[Windows.Int32Rect]::new($x,2064,106,90)
    foreach($y in @(2049,2058,2064,2153)){
        if(!$bridge.Invoke($null,@($button,2049,($x+30),$y))){throw 'Lost Start bridge'}
        if($bridge.Invoke($null,@($button,2049,($x+106),$y))){throw 'Adjacent app treated as Start'}
    }
}
'PASS Start: 250 ms hover, drag and repeat guards, button to menu bridge on both screens'
if(!$t.GetField('page',$binding).IsInitOnly -or $t.GetMethod('ShowPage',$binding)){throw 'Mutable panel identity'}
$old=[Threading.SynchronizationContext]::Current
[Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
$windows=@()
try {
    if($t.GetMethod('SettingsPage',$binding)){throw 'Custom settings still compiled'}
    if($t.GetField('Titles',$static).GetValue($null).Length -ne 3){throw 'Expected only three panel routes'}
    foreach($n in 0..2){
        $p=[Activator]::CreateInstance($t,@($n,[Action]{},[Action[int]]{}))
        $windows+=$p
        $themeKey=$t.GetMethod('ThemeKey',$static).Invoke($null,@($n))
        if($themeKey -ne @('AppsUseLightTheme','SystemUsesLightTheme','SystemUsesLightTheme','AppsUseLightTheme')[$n]){throw "Wrong theme source $n"}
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
            if(!$p.TryFindResource('GlassEdit')){throw 'Missing transparent editor'}
            if($layers.Count){
                $night0=$t.GetField('dark',$binding).GetValue($p)
                foreach($night in @((!$night0),$night0)){
                    $t.GetMethod('ApplyTheme',$binding).Invoke($p,@($night))
                    if($Live){$p.UpdateLayout()}
                    $edge=$p.TryFindResource('GlassInk')
                    if($n -eq 1){
                        if($edge -or $p.TryFindResource('TitleInk')){throw 'Start retained a halo'}
                    }else{
                        if(!$edge -or ![object]::ReferenceEquals($p.TryFindResource('TitleInk'),$edge)){throw "No matching body and title contrast: $n liquid=$liquid"}
                        if($edge.GetType().Name -eq 'InkEdge' -and ($edge.Rim.R -eq 0) -ne $night){throw 'Wrong contrast polarity'}
                    }
                    foreach($layer in $layers){
                        $type=$layer.GetType()
                        $surface=($type.GetFields($binding)|Where-Object Name -match 'target').GetValue($layer)
                        $alpha=$surface.Background.Color.A
                        if(!$liquid -and $alpha -ne 0){throw "Classic panel $n has an extra fill $alpha"}
                        if($liquid){
                            if($alpha -ne 0){throw "Extra liquid veil: $n"}
                            if(![object]::ReferenceEquals($surface.BorderBrush,[TideDock.Panels.CapsuleGlass]::Rim)){throw "Different liquid rim: $n"}
                            if($Live -and $type.GetField('appliedTint',$binding).GetValue($layer) -ne [TideDock.Panels.CapsuleGlass]::TintArgb){throw "Different liquid tint: $n"}
                        }
                        if($n -in 1,2){
                            $spec=($type.GetFields($binding)|Where-Object Name -match 'spec').GetValue($layer)
                            if($spec.Tint -ne 0x25323232 -or $spec.Blur -ne 25 -or $spec.Radius -ne 15){throw "Shell brush drift: $n"}
                        }
                    }
                }
            }
            if($n -eq 2 -and !$liquid -and $layers.Count -and $t.GetField('card',$binding).GetValue($p).Color.A -ne 0){throw 'Opaque notification'}
            foreach($layer in $layers){
                if($layer.GetType().GetField('liquid',$binding).GetValue($layer) -ne $liquid){throw 'Wrong glass mode'}
                if($Live -and !$layer.Live){throw "Composition fallback on panel $n liquid=$liquid"}
            }
            if(![object]::ReferenceEquals($body,$stage.Children[$stage.Children.Count-2])){throw 'Lost page on material switch'}
        }
        if($stage.Children.Count -ne 2 -or $stage.Height -ne 692){throw "Floating caption or missing panel body: $n"}
        if($layers.Count -and $layers.Count -ne @(1,1,4)[$n]){throw "Missing glass layers: $n"}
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
            if($p.IsDismissing){
                # Offscreen tests may not receive CompositionTarget.Rendering.
                Start-Sleep -Milliseconds 250
                $t.GetMethod('WatchPointer',$binding).Invoke($p,@())
            }
            if($p.IsVisible -or $t.GetField('leaveWatch',$binding).GetValue($p).IsEnabled){throw "Auto hide failed $n"}
            $p.Show();$p.UpdateLayout()
            $t.GetMethod('WatchPointer',$binding).Invoke($p,@())
            if(!$p.IsVisible){throw "Panel hid before entry: $n"}
            $p.Hide()
            if($n -eq 1){
                $anchor=[Windows.Int32Rect]::new(-12000,-11200,72,60)
                $p.Present(-12800,-12000,1920,900,1.0,-11964,-11200,$anchor,$true)
                if(!$p.IsVisible -or $p.IsActive -or $p.ShowActivated -or !$t.GetField('entered',$binding).GetValue($p)){throw 'Passive Start activation'}
                $p.Hide()
                'PASS Start passive opening: visible, not activated, leave armed'
            }
        }
    }
    $handles=$windows|ForEach-Object{([Windows.Interop.WindowInteropHelper]::new($_)).Handle}|Sort-Object -Unique
    if($handles.Count -ne 3 -or $handles -contains [IntPtr]::Zero){throw 'Expected three independent HWNDs'}
    $windows[1].Close()
    foreach($n in 0,2){if($t.GetField('dead',$binding).GetValue($windows[$n])){throw 'Closing one panel closed another'}}
    'PASS: three independent HWNDs; no custom Settings compiled; isolated close'
} finally {
    [Threading.SynchronizationContext]::SetSynchronizationContext($old)
    foreach($p in $windows){if(!$t.GetField('dead',$binding).GetValue($p)){$p.Close()}}
}
