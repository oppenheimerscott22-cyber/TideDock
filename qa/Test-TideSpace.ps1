param([Parameter(Mandatory)][string]$AppPath,[switch]$OnScreen,[switch]$ReadDeskBox,[string]$Preview,[switch]$MotionSample,[switch]$ViewsOnly,[switch]$RequireAcrylic,[switch]$GlassOnly,[switch]$GripOnly)
$ErrorActionPreference='Stop'
# Match the shipping PerMonitorV2 manifest; otherwise pwsh virtualizes every
# display at the primary monitor's DPI, masking cross-monitor size changes.
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class SpaceTestDpi {
    [DllImport("user32")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x,int y,int w,int h,uint flags);
    [DllImport("user32")] public static extern int GetWindowRgnBox(IntPtr hwnd,[Out] int[] rect);
    [DllImport("user32")] public static extern IntPtr GetWindowLongPtrW(IntPtr hwnd,int index);
    [DllImport("user32")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr mode);
    [DllImport("user32", EntryPoint="GetWindowRect")] static extern bool ReadRect(IntPtr hwnd, [Out] int[] rect);
    public static bool GetWindowRect(IntPtr hwnd, int[] rect){
        var prev=SetThreadDpiAwarenessContext(new IntPtr(-4));
        try{return ReadRect(hwnd,rect);}
        finally{if(prev!=IntPtr.Zero)SetThreadDpiAwarenessContext(prev);}
    }
}
'@
$priorDpi=[SpaceTestDpi]::SetThreadDpiAwarenessContext(-4)
Add-Type -AssemblyName WindowsBase,PresentationFramework,PresentationCore,System.Windows.Forms
[Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
$asm=[Reflection.Assembly]::LoadFrom("$AppPath\TideDock.dll")
$layout=$asm.GetType('TideDock.Space.SpaceLayout',$true)
$storage=$asm.GetType('TideDock.Space.SpaceStore',$true)
$instance=[Reflection.BindingFlags]'Public,NonPublic,Instance'
$static=[Reflection.BindingFlags]'Public,NonPublic,Static'
$root=Join-Path ([IO.Path]::GetTempPath()) ('TideSpace-QA-'+[guid]::NewGuid().ToString('N'))
$null=mkdir -Path $root
$hostView=$null
function Assert($ok,$reason){if(!$ok){throw $reason}}
function Snap([string]$path){$layout.GetMethod('Snapshot',$static).Invoke($null,@($path))}
function Pump([int]$duration=280){
    $clock=[Diagnostics.Stopwatch]::StartNew()
    do{
        [Windows.Threading.Dispatcher]::CurrentDispatcher.Invoke([Action]{},[Windows.Threading.DispatcherPriority]::ApplicationIdle)
        Start-Sleep -Milliseconds 15
    }while($clock.ElapsedMilliseconds -lt $duration)
}
function Control($o,$name){
    if($null -eq $o){return}
    if(($o -is [Windows.Controls.Primitives.ButtonBase] -or $o -is [Windows.Controls.ComboBox] -or $o -is [Windows.Controls.Slider] -or $o -is [Windows.Controls.TextBox]) -and [Windows.Automation.AutomationProperties]::GetName($o) -eq $name){return $o}
    for($i=0;$i -lt [Windows.Media.VisualTreeHelper]::GetChildrenCount($o);$i++){
        $match=Control ([Windows.Media.VisualTreeHelper]::GetChild($o,$i)) $name
        if($match){return $match}
    }
}
function Click([string]$name){
    $b=Control $hub $name
    Assert ($null -ne $b) "Button not rendered: $name, page=$($hub.GetType().GetField('page',$instance).GetValue($hub)), focus=$($real.Focus.Active.Title), ui=$($hub.Content.Child.Children[0].Content.GetType().Name)"
    if($b -is [Windows.Controls.CheckBox]){$b.IsChecked=!$b.IsChecked}
    $b.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent,$b))
    Pump
}
function Choose([string]$title,[string]$value){
    $pick=Control $hub $title
    Assert ($pick -is [Windows.Controls.ComboBox] -and $pick.Items.Contains($value)) "missing dropdown $title / $value"
    $pick.BringIntoView();Pump 60
    $pick.IsDropDownOpen=$true;Pump 110
    $popup=$pick.Template.FindName('PART_Popup',$pick)
    Assert ($popup.IsOpen -and $popup.Child.ActualWidth -gt 80) "popup failed for $title open=$($popup.IsOpen) width=$($popup.Child.ActualWidth) loaded=$($pick.IsLoaded) owner=$($pick.IsDropDownOpen) same=$([object]::ReferenceEquals($pick,(Control $hub $title)))"
    $pick.SelectedItem=$value;$pick.IsDropDownOpen=$false;Pump 170
}
try{
    if($ReadDeskBox){
        $actual=[string](Join-Path $env:LOCALAPPDATA 'DeskBox\data')
        $hash=(Get-FileHash "$actual\widget-layout.json").Hash
        $copy=Snap $actual
        $rulesType=$asm.GetType('TideDock.Space.FilingRule',$true)
        $rulesType.GetMethod('Import',$static).Invoke($null,@($copy,$actual))
        $count=$copy.FilingRules.Count
        $rulesType.GetMethod('Import',$static).Invoke($null,@($copy,$actual))
        Assert ($copy.FilingRules.Count -eq $count) 'duplicate import'
        $copy.FilingRules.Clear()
        $testRule=[Activator]::CreateInstance($rulesType)
        $target=$copy.Groups.Tabs|? Kind -eq File|select -first 1
        $testRule.Target=$target.Id;$testRule.Include='表格,图片';$testRule.Exclude='.png'
        $copy.FilingRules.Add($testRule)
        $route=$rulesType.GetMethod('Match',$static)
        Assert (!$route.Invoke($null,@($copy,'a.xlsx'))) 'disabled import'
        $testRule.Enabled=$true
        Assert ($route.Invoke($null,@($copy,'a.xlsx')) -eq $target -and !$route.Invoke($null,@($copy,'a.PNG'))) 'subtype and exclusion'
        "PASS: imported $count rules, disabled rule, subtype, exclusion"
        Assert ($layout.GetMethod('Valid',$instance).Invoke($copy,$null)) 'local layout'
        $tabCount=($copy.Groups|% {$_.Tabs.Count}|measure -Sum).Sum
        $groups=($copy.Groups|? {$_.Tabs.Count -gt 1}|measure).Count
        $shelves=($copy.Groups.Tabs|? Kind -eq File|measure).Count
        Assert ((Get-FileHash "$actual\widget-layout.json").Hash -eq $hash) 'source changed'
        "DeskBox snapshot: $tabCount widgets, $groups multi-tab groups, $shelves mapped folders, unchanged"
        if($copy.Finish){"Acrylic: opacity=$($copy.Finish.Opacity) intensity=$($copy.Finish.Intensity)"}
    }
    $a=mkdir "$root\A";$b=mkdir "$root\B"
    [IO.File]::WriteAllText("$a\blue.txt","original")
    [IO.File]::WriteAllText("$a\green.md","original")
    $data=@{schemaVersion=3;layout=@{widgets=@(
        @{id='a';name='文件';widgetKind='File';mappedFolderPath=$a.FullName;items=@(@{path="$a\blue.txt";sortOrder=1})},
        @{id='b';name='音乐';widgetKind='Music'},
        @{id='c';name='时光';widgetKind='Glance'},
        @{id='d';name='不在本机';widgetKind='File';mappedFolderPath='\\invalid\file'}
    );widgetGroupDefaultNavigationStyle='DotStack';widgetGroups=@(@{memberIds=@('a','b');activeMemberId='a';navigationStyle='FollowDefault';width=384;height=290;x=12;y=64})}}
    $json="$root\widget-layout.json"
    $data|ConvertTo-Json -Depth 12|Set-Content $json
    $model=Snap $root
    Assert ($model.Groups.Count -eq 2 -and $model.Focus.Navigation -eq 'DotStack' -and $model.Focus.Active.Order[0] -eq 'blue.txt') 'groups, order or network isolation'
    $ga=$model.Groups[0];$gb=$model.Groups[1]
    $gb.Locked=$true
    Assert (!$model.Join($ga,$gb)) 'locked merge'
    $gb.Locked=$false
    Assert ($model.Join($ga,$gb) -and $model.Groups.Count -eq 1 -and $gb.Active.Title -eq '文件') 'join'
    $sep=$model.Separate($gb)
    Assert ($sep.Active.Title -eq '文件' -and $model.Groups.Count -eq 2) 'split'
    $data.layout.widgets[0].mappedFolderPath=$b.FullName
    $data|ConvertTo-Json -Depth 12|Set-Content $json
    Assert ($model.FollowFrom((Snap $root)) -and $sep.Active.Folder -eq $b.FullName) 'follow'
    $data.schemaVersion=999
    $data|ConvertTo-Json -Depth 12|Set-Content $json
    Assert ($null -eq (Snap $root)) 'future schema'
    $model= $layout::Create($null)
    if($ReadDeskBox){$model.Finish=$copy.Finish}
    $model.Groups[0].Active.Folder=$a.FullName
    $model.Groups[0].Active.Title='文件'
    foreach($kind in 'Music','Weather','Clipboard','Search','Custom','Link'){$null=$model.Add($kind,$kind,'')}
    $model.Selected=$model.Groups[0].Id
    $store=$storage.GetConstructors()[0].Invoke(@([string]$root))
    $store.Save($model);$model.Mode='学习';$store.Save($model)
    Assert ($store.Read().Mode -eq '学习') 'persist'
    [IO.File]::WriteAllText("$root\TideSpace\workspace.json","{")
    Assert ($store.Read().Mode -eq '日常') 'recovery'
    $model.Mode='日常';$store.Save($model)
    $scan=$asm.GetType('TideDock.Space.SpaceLibrary').GetMethod('Scan',$static)
    $files=$scan.Invoke($null,@([string]$a.FullName,[string[]]@('blue.txt'),[string[]]@(),[Collections.Generic.Dictionary[string,string]]::new(),[Threading.CancellationToken]::None))
    Assert ($files.Count -eq 2 -and $files[0].Category -eq '文档') 'non-destructive classification'
    $deliver=$asm.GetType('TideDock.Space.SpaceLibrary').GetMethod('Deliver',$static)
    $one=$deliver.Invoke($null,@("$a\blue.txt","$root\B"))
    $two=$deliver.Invoke($null,@("$a\blue.txt","$root\B"))
    Assert ($one -ne $two -and (gc $one) -eq 'original' -and (gc $two) -eq 'original' -and (gc "$a\blue.txt") -eq 'original') 'collision or original altered'
    'PASS: verified transfer, duplicate names retained, original preserved'
    $intake=$asm.GetType('TideDock.Space.SpaceIntake',$true)
    $make=$intake.GetMethod('CreateShelf',$static)
    foreach($bad in '..','COM1','a\b','x:foo','bad.'){
        $rejected=$false
        try{$null=$make.Invoke($null,@([string]$root,$bad))}catch{$rejected=$true}
        Assert $rejected 'unsafe partition name'
    }
    $managed=$make.Invoke($null,@([string]$root,'设计'))
    Assert ($managed -eq "$root\分区\设计" -and (Test-Path -LiteralPath $managed)) 'new managed folder'
    $rejected=$false
    try{$null=$make.Invoke($null,@([string]$root,'设计'))}catch{$rejected=$true}
    Assert $rejected 'must not repurpose an existing folder'
    'PASS: independent storage, invalid names and collisions'
    $ledgerType=$asm.GetType('TideDock.Space.MoveBook',$true)
    $ledger=$ledgerType.GetConstructors()[0].Invoke(@("$root\history.json","$root\分区"))
    $owned=[Activator]::CreateInstance($asm.GetType('TideDock.Space.SpaceItem'))
    $owned.Folder=$managed;$owned.Managed=$true
    $original="$a\staged.txt"
    [io.file]::WriteAllText($original,"do not lose this")
    [io.file]::WriteAllText("$managed\staged.txt","old")
    $sources=[string[]]@($a.FullName)
    Assert ($ledgerType.GetMethod('Move',$instance).Invoke($ledger,@($original,$owned,$sources,'batch'))) 'manual move'
    $ledgerType.GetMethod('Read',$instance).Invoke($ledger,$null)
    $row=$ledgerType.GetProperty('Rows',$instance).GetValue($ledger)[0]
    Assert (!(Test-Path $original) -and (gc $row.Destination) -eq 'do not lose this' -and (gc "$managed\staged.txt") -eq 'old') 'collision move'
    [io.file]::WriteAllText($original,"new")
    $undo=$ledgerType.GetMethod('Undo',$instance)
    Assert (!$undo.Invoke($ledger,@($row,$sources))) 'undo clobber'
    Rename-Item -LiteralPath $original -NewName 'kept.txt'
    Assert ($undo.Invoke($ledger,@($row,$sources)) -and (gc $original) -eq 'do not lose this') 'restore original'
    $sensitive=$asm.GetType('TideDock.Space.SpaceHost').GetMethod('Sensitive',$static)
    Assert ($sensitive.Invoke($null,@('验证码 234521')) -and !$sensitive.Invoke($null,@('example excerpt'))) 'clipboard heuristic'
    foreach($testItem in 'A\staged.txt','A\kept.txt','分区\设计\staged.txt','history.json'){Remove-Item -LiteralPath (Join-Path $root $testItem)}
    'PASS: isolated move journal, collision, undo, clipboard exclusions'
    'PASS: import, unsupported schema, restore, grouping, locking, follow, classification'
    if($OnScreen){
        $type=$asm.GetType('TideDock.Space.SpaceHost',$true)
        $ctor=$type.GetConstructors()[0]
        $nowType=$ctor.GetParameters()[1].ParameterType
        $snapshot=[Activator]::CreateInstance($nowType.GetGenericArguments()[0])
        $now=[Management.Automation.LanguagePrimitives]::ConvertTo([scriptblock]{return $snapshot},$nowType)
        $hostView=$ctor.Invoke(@([string]$root,$now,[Action[string]]{},[Action[bool]]{},[Action[string]]{}))
        $hostView.Open();Pump 850
        $hub=$type.GetField('Hub',$instance).GetValue($hostView)
        Assert ($null -ne $hub -and $hub.IsVisible) 'hub failed'
        $real=$type.GetProperty('Model',$instance).GetValue($hostView)
        $cards=$type.GetField('Cards',$instance).GetValue($hostView)
        if($ViewsOnly){
            if(!$Preview){throw 'Choose a fresh preview prefix'}
            foreach($view in 'home','prefs','look','ring'){
                $hub.GetType().GetMethod('Page',$instance).Invoke($hub,@($view))
                Pump 340
                $shot=[Windows.Media.Imaging.RenderTargetBitmap]::new([int]$hub.ActualWidth,[int]$hub.ActualHeight,96,96,[Windows.Media.PixelFormats]::Pbgra32)
                $shot.Render($hub.Content)
                $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new()
                $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($shot))
                $file=[IO.File]::Open("$Preview.$view.png",[IO.FileMode]::CreateNew)
                try{$encoder.Save($file)}finally{$file.Dispose()}
            }
            return
        }
        if($Preview){
            $shot=[Windows.Media.Imaging.RenderTargetBitmap]::new([int]$hub.ActualWidth,[int]$hub.ActualHeight,96,96,[Windows.Media.PixelFormats]::Pbgra32)
            $shot.Render($hub.Content)
            $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new()
            $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($shot))
            $file=[IO.File]::Open($Preview,[IO.FileMode]::CreateNew)
            try{$encoder.Save($file)}finally{$file.Dispose()}
        }
        function ActionOnHost($name,$values){$type.GetMethod($name,$instance).Invoke($hostView,$values)}
        # A 150% primary and a 100% secondary exposed a 2/3-width glass plate:
        # popup and activation callbacks may re-enter with system-DPI coordinates.
        $ht=$hub.GetType()
        $paneField=$ht.GetField('glass',$instance)
        $frame=$ht.GetProperty('Box',$instance).GetValue($hub)
        $originDesk=$ht.GetProperty('Display',$instance).GetValue($hub)
        $windowHandle=[Windows.Interop.WindowInteropHelper]::new($hub).Handle
        function HubPair([string]$step){
            $plate=$paneField.GetValue($hub)
            $handle=$plate.GetType().GetProperty('Handle',$instance).GetValue($plate)
            $fore=[int[]]::new(4);$back=[int[]]::new(4)
            Assert ([SpaceTestDpi]::GetWindowRect($windowHandle,$fore) -and [SpaceTestDpi]::GetWindowRect($handle,$back)) "$step : missing window"
            Assert (($fore -join ',') -eq ($back -join ',')) "$step : foreground=$fore glass=$back"
            Assert ($ht.GetMethod('HubStackValid',$instance).Invoke($hub,$null)) "$step : lost glass behind window"
        }
        foreach($desk in $type.GetField('screens',$instance).GetValue($hostView)){
            $target=[Activator]::CreateInstance($frame.GetType(),[object[]]@([int]($desk.X+45),[int]($desk.Top+110),[int](994*$desk.Scale),[int](670*$desk.Scale)))
            $ht.GetMethod('Position',$instance).Invoke($hub,@($target,$desk))
            Pump 150
            HubPair 'cross-screen layout'
            $plate=$paneField.GetValue($hub)
            $plate.Hide()
            $context=[SpaceTestDpi]::SetThreadDpiAwarenessContext(-2)
            try{$ht.GetMethod('Back',$instance).Invoke($hub,$null)}
            finally{if($context){$null=[SpaceTestDpi]::SetThreadDpiAwarenessContext($context)}}
            HubPair "system DPI callback on $($desk.Scale)x"
            $plate.Hide()
            $ht.GetMethod('CheckHubStack',$instance).Invoke($hub,$null)
            HubPair 'hidden pane recovery'
            $ht.GetMethod('SyncHubGlass',$instance).Invoke($hub,$null)
            Assert ([object]::ReferenceEquals($plate,$paneField.GetValue($hub))) 'same-material change recreated glass'
        }
        $ht.GetMethod('Position',$instance).Invoke($hub,@($frame,$originDesk));Pump 120
        $color=$ht.GetField('ink',$instance).GetValue($hub)
        $autoInk=$ht.GetMethod('UpdateHubInk',$instance)
        $autoInk.Invoke($hub,@([uint32]2097151))
        Assert ($color.Color.R -lt 128) 'light glass needs dark ink'
        $autoInk.Invoke($hub,@([uint32]1023))
        Assert ($color.Color.R -lt 128) 'mixed glass flipped the text color'
        $autoInk.Invoke($hub,@([uint32]0))
        Assert ($color.Color.R -gt 128) 'dark glass needs light ink'
        $ht.GetMethod('QueueHubContrast',$instance).Invoke($hub,$null)
        'PASS: workspace glass bounds after mixed DPI callbacks, recovery, stable surface, and ink contrast'
        if($GlassOnly){
            $main=$type.GetProperty('Primary',$instance).GetValue($hostView)
            $frame=[Activator]::CreateInstance($frame.GetType(),[object[]]@([int]($main.X+180),[int]($main.Top+165),[int](994*$main.Scale),[int](670*$main.Scale)))
            $ht.GetMethod('Position',$instance).Invoke($hub,@($frame,$main));Pump 320
            # Keep the same backing HWND and change only its pixels, as a
            # moving wallpaper would. No wallpaper or system theme is changed.
            $under=[Windows.Window]::new()
            $under.WindowStyle='None';$under.ShowInTaskbar=$false;$under.ShowActivated=$false
            $under.Left=$hub.Left;$under.Top=$hub.Top;$under.Width=$hub.ActualWidth;$under.Height=$hub.ActualHeight
            try{
                $under.Background=[Windows.Media.Brushes]::Black;$under.Show()
                $underHandle=[Windows.Interop.WindowInteropHelper]::new($under).Handle
                $ctx=[SpaceTestDpi]::SetThreadDpiAwarenessContext(-4)
                try{
                    Assert ([SpaceTestDpi]::SetWindowPos($underHandle,0,$frame.X,$frame.Y,$frame.W,$frame.H,16)) 'backing position'
                }finally{if($ctx){$null=[SpaceTestDpi]::SetThreadDpiAwarenessContext($ctx)}}
                $ht.GetMethod('Raise',$instance).Invoke($hub,$null)
                $glassPane=$paneField.GetValue($hub)
                $gh=$glassPane.GetType().GetProperty('Handle',$instance).GetValue($glassPane)
                Assert ([SpaceTestDpi]::SetWindowPos($underHandle,$gh,$frame.X,$frame.Y,$frame.W,$frame.H,16)) 'underlay order'
                Pump 450
                foreach($light in $false,$true,$false){
                    $under.Background=if($light){[Windows.Media.Brushes]::White}else{[Windows.Media.Brushes]::Black}
                    Pump 2700
                    $bounds=[int[]]::new(4)
                    $null=[SpaceTestDpi]::GetWindowRect([Windows.Interop.WindowInteropHelper]::new($under).Handle,$bounds)
                    $exposed=$ht.GetMethod('Exposed',$instance).Invoke($hub,@([int]($frame.X+$frame.W/2),[int]($frame.Y+$frame.H/2)))
                    $bits=$asm.GetType('TideDock.Views.QuickContrast').GetMethod('Sample',$static).Invoke($null,@($frame.X,$frame.Y,$frame.W,$frame.H))
                    "bright=$light bounds=$bounds expected=$frame exposed=$exposed bits=$bits next=$($ht.GetField('contrastDue',$instance).GetValue($hub)-[Environment]::TickCount64) color=$($color.Color)"
                    Assert (($color.Color.R -lt 128) -eq $light) "live ink under bright=$light, actual=$($color.Color)"
                }
                'PASS: same-window black -> white -> black live background changes'
            }finally{$under.Close()}
            return
        }
        Click '收纳设置';Choose '设置分类' '交互';Choose '滚轮切换分组' '关闭';Assert (!$real.Wheel) 'wheel setting'
        Click '返回工作台'
        Click '＋ 新建组件';Click '自定义卡片';Click '保存'
        foreach($group in $real.Groups){
            ActionOnHost 'Select' @($group);Pump 85
            Assert ($hub.Content.Child.Children[0].Content -is [Windows.Controls.Grid]) ("failed "+$group.Active.Kind)
        }
        ActionOnHost 'Select' @($real.Groups[0]);Pump
        Click '只放这组'
        Assert ($cards.Count -eq 1) 'solo'
        $card=$cards[$real.Groups[0]]
        $search=Control $card '搜索文件'
        $options=Control $card '卡片选项'
        Assert ($search -and $options -and $search.Parent.Children.Count -eq 2) 'expected only search and more in the card header'
        $sort=Control $card '切换名称与自定义排序'
        $next=Control $card '下一页'
        Assert ($sort -and $next -and !$sort.IsVisible -and !$next.IsVisible) 'desktop toolbar or pager visible at rest'
        $search.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent,$search));Pump 180
        Assert ($sort.IsVisible -and !$next.IsVisible) 'search did not expand in place'
        foreach($owner in $card,$hub){
            $filter=Control $owner '筛选文件名'
            Assert ($filter -is [Windows.Controls.TextBox] -and $filter.IsVisible) 'missing inline search'
            $editor=$filter.Template.FindName('PART_ContentHost',$filter)
            $line=$filter.Template.FindName('Indicator',$filter)
            Assert ($editor -and $line -and $filter.Background.Color.A -eq 0 -and $editor.Background.Color.A -eq 0) 'search chrome obscured glass'
            $filter.Text='blue';$filter.SelectAll();Pump 50
            Assert ($filter.SelectedText -eq 'blue' -and $filter.Foreground.Color -eq $filter.SelectionTextBrush.Color) 'input selection and ink'
            Assert ($editor.ActualHeight -ge $filter.FontSize -and $editor.Background.Color.A -eq 0) 'search cropped or flashed a fill after input'
            $filter.Clear();Pump 50
        }
        'PASS: transparent editors and text selection on desktop and in the workspace'
        $search.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent,$search));Pump 180
        Assert (!$sort.IsVisible -and !$next.IsVisible) 'toolbar did not collapse'
        'PASS: minimal card, contextual search and hidden pager'
        $pane=$hub.GetType().GetField('glass',$instance).GetValue($card)
        Assert ($pane.GetType().GetProperty('Handle',$instance).GetValue($pane) -ne 0) 'missing desktop glass'
        if($RequireAcrylic){
            for($i=0;$i -lt 35 -and !$pane.GetType().GetProperty('NativeActive',$instance).GetValue($pane);$i++){Pump 120}
            Assert ($pane.GetType().GetProperty('NativeActive',$instance).GetValue($pane)) ("native acrylic: "+$pane.GetType().GetProperty('NativeError',$instance).GetValue($pane))
            $hw=$pane.GetType().GetProperty('Handle',$instance).GetValue($pane)
            $fore=[int[]]::new(4);$back=[int[]]::new(4);$clip=[int[]]::new(4)
            Assert ([SpaceTestDpi]::GetWindowRect([Windows.Interop.WindowInteropHelper]::new($card).Handle,$fore) -and [SpaceTestDpi]::GetWindowRect($hw,$back)) 'card geometry'
            Assert ([SpaceTestDpi]::GetWindowRgnBox($hw,$clip) -gt 1 -and $clip[0] -gt 0 -and $clip[1] -gt 0) 'uncropped acrylic frame'
            foreach($j in 0..3){Assert ($back[$j%2]+$clip[$j] -eq $fore[$j]) "visible glass misaligned at $j"}
            Assert (([SpaceTestDpi]::GetWindowLongPtrW($hw,-16).ToInt64() -band 0x00C40000) -eq 0 -and ([SpaceTestDpi]::GetWindowLongPtrW($hw,-20).ToInt64() -band 0x20301) -eq 0) 'native card frame'
            Assert ($card.Content.BorderThickness.Top -eq 0 -and $card.Content.BorderBrush.Color.A -eq 0) 'WPF card outline'
            'PASS: native acrylic attached, frameless, clipped to exact card bounds'
        }
        # Exercise the real mode selectors, including an actual round trip between
        # the attached displays when available. Only the disposable card moves.
        $g=$real.Groups[0]
        function ReadBox($w){$w.GetType().GetProperty('Box',$instance).GetValue($w)}
        function ReadScreen($w){$w.GetType().GetProperty('Display',$instance).GetValue($w)}
        $first=ReadBox $card
        $mon=ReadScreen $card
        $poseType=$asm.GetType('TideDock.Space.CardPose')
        $pose=$poseType.GetMethod('Capture',$static).Invoke($null,@('monitor','工作',$mon,$first))
        $project=$poseType.GetMethod('Project',$instance)
        $small=$mon.GetType().GetConstructors()[0].Invoke(@([intptr]99,-1920,-80,0,1000,[double]1,$false))
        $previewBox=$project.Invoke($pose,@($small))
        Assert ($previewBox.X -ge -1920 -and $previewBox.X+$previewBox.W -le 0 -and
            [Math]::Abs($previewBox.W-$first.W/$mon.Scale) -le 1) 'DPI-aware projection'
        Assert ($first.Equals($project.Invoke($pose,@($mon)))) 'anchor round trip'
        if($type.GetProperty('MultiScreen',$instance).GetValue($hostView)){
            $screens=$type.GetField('screens',$instance).GetValue($hostView)
            $dest=$screens[([array]::IndexOf($screens,$mon)+1)%$screens.Count]
            function PullCard($target,[bool]$cancel){
                $from=ReadBox $card
                $at=[Drawing.Point]::new($from.X+25,$from.Y+19)
                $to=[Drawing.Point]::new($target.X+200,$target.Top+310)
                $ht.GetMethod('StartGrip',$instance).Invoke($card,@($at,$false))
                $ctx=[SpaceTestDpi]::SetThreadDpiAwarenessContext(-2)
                try{$ht.GetMethod('MoveGrip',$instance).Invoke($card,@($to))}
                finally{if($ctx){$null=[SpaceTestDpi]::SetThreadDpiAwarenessContext($ctx)}}
                Pump 130
                Assert ((ReadScreen $card).Monitor -eq $target.Monitor) 'drag did not cross seam'
                $ht.GetMethod('EndGrip',$instance).Invoke($card,@($to,$cancel,$false))
                Pump 180
                $result=ReadBox $card
                if($cancel){Assert ($result.Equals($from)) 'drag cancel failed'}
                else{Assert ((ReadScreen $card).Monitor -eq $target.Monitor) 'drag snapped back'}
                $physical=[int[]]::new(4)
                Assert ([SpaceTestDpi]::GetWindowRect([Windows.Interop.WindowInteropHelper]::new($card).Handle,$physical) -and $physical[0] -eq $result.X -and $physical[1] -eq $result.Y -and $physical[2]-$physical[0] -eq $result.W) 'physical bounds after drag'
            }
            PullCard $dest $true
            if($GripOnly){
                PullCard $dest $false
                PullCard $mon $false
                "PASS: file card drag $($mon.Scale)x -> $($dest.Scale)x -> $($mon.Scale)x, release, cancel and physical bounds"
                return
            }
            ActionOnHost 'NextScreen' @($g);Pump 350
            $other=ReadScreen $card
            $there=ReadBox $card
            Assert ($mon.Monitor -ne $other.Monitor -and [math]::Abs($there.W/$other.Scale-$first.W/$mon.Scale) -le 1) 'cross-monitor DPI change'
            $adjusted=$first.GetType().GetConstructors()[0].Invoke(@([int]($other.X+64),[int]($other.Top+140),[int](452*$other.Scale),[int](286*$other.Scale)))
            $card.GetType().GetMethod('Position',$instance).Invoke($card,@($adjusted,$other))
            ActionOnHost 'Remember' @($g,$adjusted,$other)
            for($i=1;$i -lt $screens.Count;$i++){ActionOnHost 'NextScreen' @($g);Pump 100}
            Assert ($first.Equals((ReadBox $card))) 'lost first screen position'
            ActionOnHost 'NextScreen' @($g);Pump 150
            Assert ($adjusted.Equals((ReadBox $card))) 'lost second screen size'
            $rect=[int[]]::new(4)
            $handle=[Windows.Interop.WindowInteropHelper]::new($card).Handle
            Assert ([SpaceTestDpi]::GetWindowRect($handle,$rect) -and $rect[0] -eq $adjusted.X -and $rect[1] -eq $adjusted.Y -and
                ($rect[2]-$rect[0]) -eq $adjusted.W -and ($rect[3]-$rect[1]) -eq $adjusted.H) ("actual HWND "+($rect -join ',')+" vs "+$adjusted+" scales "+$mon.Scale+"/"+$other.Scale)
            # Simulate unplug without touching system display settings.
            $only=[Array]::CreateInstance($mon.GetType(),1);$only[0]=$mon
            $type.GetField('screens',$instance).SetValue($hostView,$only)
            $key=$type.GetField('displayKey',$instance)
            $originalKey=$key.GetValue($hostView);$key.SetValue($hostView,'temporary-display')
            # Inspect the synthetic desktop synchronously: a queued real WM_DPICHANGED
            # would replace our fake hardware map if we pumped messages here.
            ActionOnHost 'Sync' @($true)
            Assert ((ReadScreen $card).Monitor -eq $mon.Monitor) 'unplug fallback'
            $soloSize=$first.GetType().GetConstructors()[0].Invoke(@([int]($mon.X+90),[int]($mon.Top+180),[int](376*$mon.Scale),[int](264*$mon.Scale)))
            ActionOnHost 'Remember' @($g,$soloSize,$mon)
            $key.SetValue($hostView,'dual-altered-dpi')
            $type.GetField('screens',$instance).SetValue($hostView,$screens)
            $returnSlot=ActionOnHost 'Slot' @($g)
            Assert ($returnSlot.Equals($adjusted)) 'single-screen edit leaked into changed-DPI dual layout'
            $scaleTest=$mon.GetType().GetConstructors()[0].Invoke(@($mon.Monitor,0,0,1920,1080,[double]1.25,$true))
            $only[0]=$scaleTest
            $type.GetField('screens',$instance).SetValue($hostView,$only)
            $key.SetValue($hostView,'single-altered-dpi')
            $scaledSolo=ActionOnHost 'Slot' @($g)
            Assert ([math]::Abs($scaledSolo.W-470) -le 1 -and [math]::Abs($scaledSolo.H-330) -le 1) 'expected 376x264 DIP on 125% single monitor'
            "PASS: dual -> single custom size -> dual -> single at 125% ($($scaledSolo.W)x$($scaledSolo.H) px)"
            # Neither original monitor is online. Two independent identities
            # even if C and the notebook D report identical bounds and DPI.
            $hardware=$type.GetField('hardware',$instance).GetValue($hostView)
            $c=$mon.GetType().GetConstructors()[0].Invoke(@([intptr]9903,0,0,1920,1080,[double]1.25,$true))
            $d=$mon.GetType().GetConstructors()[0].Invoke(@([intptr]9904,0,0,1920,1080,[double]1.25,$true))
            $hardware[$c.Monitor]='QA_EXTERNAL';$hardware[$d.Monitor]='QA_INTERNAL'
            $cSize=$first.GetType().GetConstructors()[0].Invoke(@(64,100,690,425))
            $dSize=$first.GetType().GetConstructors()[0].Invoke(@(955,200,480,330))
            function OnlyPanel($which,$signature){
                $only[0]=$which
                $type.GetField('screens',$instance).SetValue($hostView,$only)
                $key.SetValue($hostView,$signature)
            }
            OnlyPanel $c 'C';ActionOnHost 'Remember' @($g,$cSize,$c)
            ActionOnHost 'SaveRingPoint' @($c,0,400)
            OnlyPanel $d 'D';ActionOnHost 'Remember' @($g,$dSize,$d)
            ActionOnHost 'SaveRingPoint' @($d,1919,500)
            ActionOnHost 'Flush' $null
            $fromDisk=$store.Read().Groups[0]
            OnlyPanel $c 'C-reconnected'
            Assert ($cSize.Equals((ActionOnHost 'Slot' @($fromDisk)))) 'notebook overwrote C'
            Assert ((ActionOnHost 'RingPoint' $null).Item2 -eq 0) 'notebook overwrote C ring'
            OnlyPanel $d 'D-reconnected'
            Assert ($dSize.Equals((ActionOnHost 'Slot' @($fromDisk)))) 'C overwrote notebook'
            $d150=$mon.GetType().GetConstructors()[0].Invoke(@([intptr]9904,0,0,2560,1600,[double]1.5,$true))
            OnlyPanel $d150 'D-rescaled'
            Assert ((ActionOnHost 'RingPoint' $null).Item2 -eq 2559) 'notebook lost ring docking side'
            $scaled=ActionOnHost 'Slot' @($fromDisk)
            Assert ($scaled.W -eq 576 -and $scaled.H -eq 396 -and $scaled.X+$scaled.W -lt 2560) 'notebook DPI applied twice'
            [void]$hardware.Remove($c.Monitor);[void]$hardware.Remove($d.Monitor)
            'PASS: simulated A+B -> C -> notebook -> disk reload -> C -> notebook 125% / 150%, distinct equal-size displays'
            $key.SetValue($hostView,$originalKey)
            $type.GetField('screens',$instance).SetValue($hostView,$screens)
            ActionOnHost 'Sync' @($true);Pump 200
            Assert ($adjusted.Equals((ReadBox $card))) 'temporary fallback damaged saved placement'
            "PASS: real monitor round trip $($mon.Scale)x / $($other.Scale)x, per-screen size, simulated unplug and reconnect"
        }
        $storedBox=ReadBox $card
        $context=[SpaceTestDpi]::SetThreadDpiAwarenessContext(-2)
        try{ActionOnHost 'Screens' $null}finally{if($context){$null=[SpaceTestDpi]::SetThreadDpiAwarenessContext($context)}}
        Assert ($storedBox.Equals((ActionOnHost 'Slot' @($g)))) 'DPI virtualization changed remembered placement'
        $widget=$null
        foreach($group in $real.Groups){if($group.Tabs.Kind -notcontains 'File'){$widget=$group;break}}
        Assert ($null -ne $widget) 'non-folder widget fixture missing'
        ActionOnHost 'Pin' @($widget,$true);Pump 140
        Assert ($cards.ContainsKey($widget) -and $cards.ContainsKey($g)) 'missing card fixtures'
        Choose '桌面模式' '圆环收纳'
        Assert ($real.PreferRing -and $real.Ring -and !$real.Live -and $cards.Count -eq 0) 'card overlaps ring'
        Assert ((Control $hub '＋ 新建分区') -and !(Control $hub '工作场景') -and !(Control $hub '＋ 新建组件')) 'ring still shows card controls'
        Click '隐藏圆环'
        Assert (!$real.Ring -and $real.PreferRing -and $cards.Count -eq 0) 'hiding ring unexpectedly restored cards'
        Click '显示圆环'
        Choose '桌面模式' '卡片收纳'
        Assert ($cards.ContainsKey($widget) -and $cards.ContainsKey($g) -and !(Control $hub '＋ 新建分区')) 'widgets not restored'
        ActionOnHost 'Pin' @($widget,$false);Pump 140
        $card=$cards[$g]
        Assert (!$real.PreferRing -and !$real.Ring -and $storedBox.Equals((ReadBox $card))) "mode lost placement: $storedBox -> $(ReadBox $card); ring=$($real.Ring) prefer=$($real.PreferRing) poses=$($g.Poses.Count)"
        ActionOnHost 'Flush' $null
        $restored=$store.Read()
        Assert ($restored.Groups[0].Poses.Count -ge 1 -and $restored.Groups[0].Positions.ContainsValue($storedBox)) 'durable display state'
        'PASS: storage modes, DPI projection, disk layout round trip'
        Click '收纳设置';Assert ((Control $hub '设置分类').Items.Count -eq 5) '5 categories'
        Choose '设置分类' '收纳';Choose '功能选项' '便捷收纳';Assert (Control $hub '资源管理器右键 · 便捷收纳') 'intake'
        Choose '功能选项' '整理历史';Choose '设置分类' '高级';Choose '功能选项' '快捷方式修复';Choose '功能选项' 'DeskBox 适配'
        Choose '设置分类' '外观';Choose '材质预设' '自定义'
        $plate=$card.GetType().GetField('shell',$instance).GetValue($card)
        Assert ($plate.BorderThickness.Left -eq 0) 'new card has outline'
        (Control $hub '卡片倒角').Value=35
        Assert (!(Control $hub '圆环材质')) 'ring in cards'
        Choose '卡片材质' '磨砂';Choose '字体' '微软雅黑';Choose '字重' '加粗'
        Choose '排列密度' '密集'
        (Control $hub '图标大小').Value=20
        (Control $hub '模糊强度').Value=42
        (Control $hub '字号比例').Value=110
        Choose '设置分类' '交互';Choose '过渡' '缩放';Choose '缓动' '利落';Choose '设置分类' '外观';Click '应用更改'
        ActionOnHost 'Flush' $null
        $look=$store.Read().Look
        Assert ($look.Surface -eq '磨砂' -and $look.Typeface -eq '微软雅黑' -and $look.Bold -and $look.Easing -eq '利落' -and $look.Transition -eq '缩放') ("personal settings did not persist - "+$look.ToString())
        Assert ($look.Strength -eq 42 -and $look.TextScale -eq 110) 'sliders'
        Assert ($plate.CornerRadius.TopLeft -eq 35 -and $look.Corner -eq 35 -and $look.OrbitSurface -eq '液态玻璃' -and $look.HubSurface -eq '液态玻璃') 'corner and surfaces'
        'PASS: no outline, adjustable corner, independent materials, settings categories'
        Assert ($look.IconSize -eq 20 -and $look.ItemsPerFan -eq 14) 'icon size and density not persisted'
        $settingsShell=$hub.GetType().GetField('shell',$instance).GetValue($hub)
        $glassType=$settingsShell.Background.GetType()
        $caps=[Reflection.Assembly]::LoadFrom("$AppPath\TideDock.Panels.dll").GetType('TideDock.Panels.CapsuleGlass')
        Assert ([object]::ReferenceEquals($settingsShell.Background,$caps.GetField('Wash',$static).GetValue($null))) 'settings not using capsule wash'
        Assert ([object]::ReferenceEquals($settingsShell.BorderBrush,$caps.GetField('Rim',$static).GetValue($null))) 'settings not using capsule rim'
        Choose '材质预设' '潮汐液态';Choose '设置分类' '交互';Choose '过渡' '关闭';Click '应用更改'
        Assert (!$card.GetType().GetProperty('Motion',$instance).GetValue($card)) 'disabled animations'
        Click '恢复默认';Choose '设置分类' '外观';Click '恢复默认';Click '返回工作台'
        Assert ($real.Look.Surface -eq '原生亚克力' -and $real.Look.OrbitSurface -eq '液态玻璃' -and $real.Look.HubSurface -eq '液态玻璃' -and !$real.Look.Bold -and $real.Look.Duration -eq 210) 'reset'
        Assert ($real.Look.Opacity -eq 20 -and $real.Look.Strength -eq 60 -and !$real.Look.CardOutline) 'reset to 20/60 and no border'
        Assert ($real.Look.IconSize -eq 26 -and $real.Look.ItemsPerFan -eq 10) 'icon defaults'
        'PASS: icon slider and density selector, 20 / 14 persisted, 26 / 10 restored'
        'PASS: appearance, type, transition preview and persistence, disabled animations, reset'
        Click '始终展开'
        Assert ($real.Focus.Compact) 'compact'
        ActionOnHost 'Pin' @($real.Groups[1],$true);Pump
        Assert ($cards.Count -eq 2) 'pin'
        $merged=ActionOnHost 'Merge' @($real.Groups[1],$real.Groups[0]);Pump
        Assert ($merged -and $cards.Count -eq 1) 'merge live'
        Click '拆出当前'
        Assert ($cards.Count -eq 2) 'detach live'
        $from=$real.Groups[0];$to=$real.Groups[1]
        $extra=$real.Add('File','分类合并',[string]$a.FullName)
        $null=ActionOnHost 'Merge' @($extra,$from);Pump
        $entry=$from.Active
        $itemIndex=$from.Index
        $count=$from.Tabs.Count
        Assert (ActionOnHost 'Transfer' @($from,[int]$itemIndex,$to)) 'merge single tab'
        Assert ($to.Active -eq $entry -and $from.Tabs.Count -eq $count-1) 'wrong tab moved'
        $d=ReadScreen $cards[$to]
        ActionOnHost 'DropTab' @($to,[int]$to.Index,[int]($d.X+240),[int]($d.Top+180));Pump 300
        Assert ($cards.Count -eq 3 -and $real.Focus.Active -eq $entry -and $real.Focus.Tabs.Count -eq 1) 'detach to desktop'
        $null=ActionOnHost 'Merge' @($real.Focus,$from);Pump 250
        Assert ($cards.Count -eq 2 -and $from.Active -eq $entry) 'merge detached card back'
        $from.Tabs.Remove($entry)|Out-Null
        $from.Index=0
        'PASS: move a single category, detach on desktop, regroup'
        Choose '工作场景' '极简';Assert ($cards.Count -eq 0) 'minimal'
        Choose '工作场景' '自选';Assert ($cards.Count -eq 2) 'restore scene'
        Click '收起卡片';Assert ($cards.Count -eq 0) 'shelve'
        foreach($name in '娱乐','工具','应用与快捷方式','文档'){
            $null=$real.Add('File',$name,[string]$a.FullName)
        }
        Assert (!(Control $hub '分区管理') -and !(Control $hub '我的组件')) 'duplicate mode tabs'
        Assert (!$real.PreferRing -and !$real.Ring -and !(Control $hub '显示圆环')) 'partition manager changed mode or duplicated the selector'
        Choose '桌面模式' '圆环收纳'
        Assert ($real.Ring -and (Control $hub '隐藏圆环') -and !(Control $hub '收起全部')) 'duplicate visibility button for a lone ring'
        Click '隐藏圆环'
        Assert (!$real.Ring -and $real.PreferRing -and (Control $hub '显示圆环')) 'hidden ring lost mode'
        Click '显示圆环'
        $ring=$type.GetField("Ring",$instance).GetValue($hostView)
        Assert ($ring -and $ring.IsVisible) 'ring missing'
        Click '收纳设置';Choose '设置分类' '外观';Assert (!(Control $hub '卡片倒角')) 'card in ring';Choose '圆环材质' '亚克力';Choose '字重' '加粗';Click '应用更改'
        Assert ($ring.GetType().GetField('name',$instance).GetValue($ring).FontWeight -eq [Windows.FontWeights]::Bold) 'ring font'
        Click '恢复默认';Click '返回工作台'
        Assert ((Control $hub '＋ 新建分区') -and (Control $hub '桌面模式')) 'settings did not return to partition manager'
        'PASS: partition manager, sole mode selector, contextual visibility, settings return'
        function RingValue([string]$key){$ring.GetType().GetProperty($key,$instance).GetValue($ring)}
        function RingAction([string]$key,$values){$ring.GetType().GetMethod($key,$instance).Invoke($ring,$values)}
        $screen=$type.GetProperty('Primary',$instance).GetValue($hostView)
        $cx=[int](($screen.X+$screen.Right)/2);$cy=[int](($screen.Top+$screen.Bottom)/2)
        $halfDiameter=RingValue 'Diameter'
        Assert ((RingValue 'Attached') -eq 'Left' -and (RingValue 'VisibleWidth')*2 -eq $halfDiameter) 'initial edge'
        $face=$ring.GetType().GetField('face',$instance).GetValue($ring)
        $material=$type.GetProperty('RingMaterial',$instance).GetValue($hostView)
        $isLight=$ring.GetType().GetField('ink',$instance).GetValue($ring).Color.R -lt 128
        Assert ([object]::ReferenceEquals($material.GetType().GetMethod('Fill',$instance).Invoke($material,@($isLight)),$face.Fill)) 'different card and ring material'
        Assert ([object]::ReferenceEquals($material.GetType().GetMethod('Rim',$instance).Invoke($material,@($isLight)),$face.Stroke)) 'different card and ring rim'
        if($Preview){
            $shot=[Windows.Media.Imaging.RenderTargetBitmap]::new(972,972,96,96,[Windows.Media.PixelFormats]::Pbgra32)
            $shot.Render($ring.Content.Child.Children[0])
            $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new()
            $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($shot))
            $file=[IO.File]::Open($Preview+'.half.png',[IO.FileMode]::CreateNew)
            try{$encoder.Save($file)}finally{$file.Dispose()}
        }
        RingAction 'Place' @($screen,$cx,$cy,$false);Pump 345
        Assert ((RingValue 'Diameter') -eq $halfDiameter -and (RingValue 'VisibleWidth') -eq $halfDiameter) 'diameter changed on release'
        $oldRadius=RingValue 'RingRadius'
        Assert ((RingValue 'SegmentCount') -eq 5) 'expected five sectors'
        RingAction 'Unfold' @(0);Pump 480
        Assert ([object]::ReferenceEquals($face.Fill,$ring.GetType().GetField('shell',$instance).GetValue($ring).Fill)) 'different fan material'
        Assert ((RingValue 'GlassReady') -eq $true) 'native fan clip'
        Assert ((RingValue 'FanCount') -eq 2) 'read mapped folder'
        if($Preview){
            $shot=[Windows.Media.Imaging.RenderTargetBitmap]::new(972,972,96,96,[Windows.Media.PixelFormats]::Pbgra32)
            $shot.Render($ring.Content.Child.Children[0])
            $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new()
            $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($shot))
            $file=[IO.File]::Open($Preview+'.ring.png',[IO.FileMode]::CreateNew)
            try{$encoder.Save($file)}finally{$file.Dispose()}
        }
        ActionOnHost 'AddPartition' @([string]$b.FullName);Pump 380
        Assert ((RingValue 'SegmentCount') -eq 6 -and (RingValue 'RingRadius') -gt $oldRadius) 'partition morph'
        ActionOnHost 'AddPartition' @([string]$b.FullName);Pump 350
        Assert ((RingValue 'SegmentCount') -eq 6) 'duplicate folder'
        $real.Focus.Active.OffRing=$true
        RingAction 'Rebuild' @($null);Pump 300
        Assert ((RingValue 'SegmentCount') -eq 5 -and (RingValue 'RingRadius') -eq $oldRadius) 'shrink'
        RingAction 'Unfold' @(4);Pump 360
        Assert ((RingValue 'GlassReady') -eq $true) 'rotate glass'
        RingAction 'Fold' $null
        $real.Focus.Active.OffRing=$false
        RingAction 'Rebuild' @($null);Pump 300
        foreach($i in 1..10){[IO.File]::WriteAllText("$a\item-$i.txt","example")}
        $full=RingValue 'Diameter'
        foreach($side in 'Left','Top','Right','Bottom'){
            $x=switch($side){Left{$screen.X} Right{$screen.Right-1} default{$cx}}
            $y=switch($side){Top{$screen.Top} Bottom{$screen.Bottom-1} default{$cy}}
            RingAction 'Place' @($screen,$x,$y,$true);Pump 340
            Assert ((RingValue 'Attached') -eq $side -and (RingValue 'SegmentCount') -eq 5) "edge $side"
            Assert ((RingValue 'Diameter') -eq $full) "shrank on $side"
            Assert ($null -ne $ring.Content.Child.Children[0].Clip) "clip $side"
            RingAction 'Unfold' @(0);Pump 260
            Assert ((RingValue 'GlassReady') -and (RingValue 'FanCount') -eq 12) "files $side glass=$(RingValue 'GlassReady') count=$(RingValue 'FanCount')"
            $before=RingValue 'OpenFolder'
            RingAction 'Scroll' @($true,-60)
            Assert ((RingValue 'FilePage') -eq 0) 'precision scroll accumulation'
            RingAction 'Scroll' @($true,-60)
            Assert ((RingValue 'FilePage') -eq 1 -and (RingValue 'OpenFolder') -eq $before) 'outer changed folder'
            RingAction 'Scroll' @($false,-120);Pump 320
            Assert ((RingValue 'FirstFolder') -eq 1 -and !(RingValue 'OpenFolder')) 'inner scroll'
            RingAction 'Unfold' @(4);Pump 230
            Assert ((RingValue 'GlassReady') -and (RingValue 'FanCount') -eq 2 -and (RingValue 'FilePage') -eq 0) 'reveal overflow partition'
            RingAction 'Scroll' @($false,120);Pump 300
            Assert ((RingValue 'FirstFolder') -eq 0) 'return to first folder'
        }
        RingAction 'Settle' $null
        RingAction 'Reposition' $null
        Assert ((RingValue 'Attached') -eq 'Bottom') 'dock not retained'
        if($MotionSample){
            # A nested WPF frame, not Pump (which intentionally sleeps).
            # Measure unique render callbacks, not monitor refresh or presents.
            $frame=[Windows.Threading.DispatcherFrame]::new()
            $samples=[Collections.Generic.List[double]]::new()
            $time=[Diagnostics.Stopwatch]::StartNew()
            $clock=@{last=-1;next=0}
            $handler=[EventHandler]{
                param($sender,$event)
                if($event.RenderingTime.Ticks -eq $clock.last){return}
                $clock.last=$event.RenderingTime.Ticks
                $ms=$time.Elapsed.TotalMilliseconds
                if($ms -ge 350){$samples.Add($ms)}
                if($ms -ge 2150){$frame.Continue=$false;return}
                if($ms -ge $clock.next){RingAction 'Scroll' @($false,-120);$clock.next=$ms+184}
            }
            $safety=[Windows.Threading.DispatcherTimer]::new()
            $safety.Interval=[TimeSpan]::FromSeconds(4)
            $safety.add_Tick({$frame.Continue=$false})
            [Windows.Media.CompositionTarget]::add_Rendering($handler)
            try{$safety.Start();[Windows.Threading.Dispatcher]::PushFrame($frame)}
            finally{$safety.Stop();[Windows.Media.CompositionTarget]::remove_Rendering($handler)}
            if($samples.Count -gt 2){
                $rate=[math]::Round(($samples.Count-1)*1000/($samples[-1]-$samples[0]),1)
                $intervals=for($j=1;$j -lt $samples.Count;$j++){$samples[$j]-$samples[$j-1]}
                $p95=[math]::Round(($intervals|sort-object)[[math]::Floor(.95*($intervals.Count-1))],1)
                "MOTION: $rate WPF callbacks/s, p95 interval $p95 ms, $($samples.Count) unique render times"
            }
            Pump 360
            Assert (!$ring.GetType().GetField('animating',$instance).GetValue($ring)) 'render subscription did not retire'
        }
        RingAction 'SwitchEdge' $null;Pump 320
        Assert ($real.FullAtEdge -and (RingValue 'Attached') -eq 'Free' -and (RingValue 'Diameter') -eq $full) 'whole snap'
        RingAction 'SwitchEdge' $null;Pump 320
        Assert (!$real.FullAtEdge -and (RingValue 'Attached') -eq 'Bottom' -and (RingValue 'Diameter') -eq $full) 'restore clipped snap'
        RingAction 'Place' @($screen,$cx,$cy,$false);Pump 325
        Assert ((RingValue 'Attached') -eq 'Free' -and (RingValue 'SegmentCount') -eq 6 -and !$ring.Content.Child.Children[0].Clip) 'undock full ring'
        "PASS: 4 edges, dual scroll, precision delta, overflow folder, position restore, full ring. Diameter $halfDiameter px (5 folders) / $full px (6), same at edge"
        $target=$real.Focus.Active
        $target.Accept='md,txt'
        $argsQuick=[object[]]::new(1)
        $argsQuick[0]=[string[]]@("$a\blue.txt","$a\green.md","$a\blue.txt")
        ActionOnHost 'Quick' $argsQuick;Pump 340
        Click '确认收纳'
        Assert ($target.Links.Count -eq 2 -and $target.Links.Contains("$a\blue.txt") -and !(Test-Path "$b\green.md")) 'mapped view changed original or misrouted'
        ActionOnHost 'Collect' @($target,[string[]]@("$a\blue.txt","$b\blue.txt"));Pump 210
        Assert ($target.Links.Count -eq 2) 'duplicate links'
        $target.Managed=$true
        Assert (!$intake.GetMethod('Copy',$static).Invoke($null,@($target,"$a\green.md"))) 'foreign folder write'
        $target.Managed=$false
        'PASS: intake preview, extension priority, multi-select, duplicate suppression, no writes into mapped folders'
        Click '返回收纳'
        Assert (Control $hub '＋ 新建分区') 'ring content missing after quick intake'
        Click '隐藏圆环'
        Assert (!$ring.IsVisible) 'close ring'
        'PASS: WPF ring, D2D fan backdrop and file listing, reflow 5 -> 6 -> 5, duplicate prevention'
        Assert ((gc "$a\blue.txt") -eq "original") 'unexpected changes'
        "PASS: WPF controls, all widget renderers, GlassPane, compact, live grouping and scenes"
    }
}finally{
    if($hostView){$hostView.Dispose();Pump 80}
    if($priorDpi -ne [intptr]::Zero){[void][SpaceTestDpi]::SetThreadDpiAwarenessContext($priorDpi)}
    $tmp=[io.path]::GetFullPath($root)
    if([io.path]::GetDirectoryName($tmp) -eq [io.path]::TrimEndingDirectorySeparator([io.path]::GetTempPath()) -and
        [io.path]::GetFileName($tmp) -match '^TideSpace-QA-[a-f0-9]{32}$' -and !(gi -LiteralPath $tmp).LinkType){
        foreach($file in 'A\staged.txt','A\kept.txt','分区\设计\staged.txt','history.json','A\blue.txt','A\green.md','B\blue.txt','B\blue (1).txt','widget-layout.json','TideSpace\workspace.json','TideSpace\workspace.json.bak'){
            $f=Join-Path $tmp $file;if(Test-Path -LiteralPath $f){Remove-Item -LiteralPath $f}
        }
        foreach($i in 1..10){$file=Join-Path $tmp "A\item-$i.txt";if(Test-Path -LiteralPath $file){Remove-Item -LiteralPath $file}}
        foreach($part in 'A','B','TideSpace','分区\设计','分区','.'){$dir=[io.path]::GetFullPath((Join-Path $tmp $part));if([io.directory]::Exists($dir)){[io.directory]::Delete($dir)}}
    }
}
