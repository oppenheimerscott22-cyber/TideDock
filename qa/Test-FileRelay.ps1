#requires -Version 7.6
# pwsh -NoProfile -STA. Synthetic WPF drags, hidden windows, private temp folder only.
param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'),[string]$PreviewDir)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
$ins=[Reflection.BindingFlags]'NonPublic,Public,Instance'
$stat=[Reflection.BindingFlags]'NonPublic,Public,Static'
$top=[Reflection.Assembly]::LoadFrom((gi "$AppPath\Island\AI-Island.dll").FullName)
$bottom=[Reflection.Assembly]::LoadFrom((gi "$AppPath\TideDock.dll").FullName)
$app=[AI_Island.App]::new()
$app.InitializeComponent()
function Preview($visual,$name){
    if(!$PreviewDir){return}
    $surface=[Windows.Media.Imaging.RenderTargetBitmap]::new([int]$visual.ActualWidth*2,[int]$visual.ActualHeight*2,192,192,[Windows.Media.PixelFormats]::Pbgra32)
    $surface.Render($visual)
    $png=[Windows.Media.Imaging.PngBitmapEncoder]::new()
    $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($surface))
    $file=[IO.File]::Create((Join-Path $PreviewDir "$name.png"))
    try{$png.Save($file)}finally{$file.Dispose()}
}
function Check($ok,$why){if(!$ok){throw $why}}
function Invoke-Row($obj,$method,[object[]]$values){
    $obj.GetType().GetMethod($method,$ins).Invoke($obj,$values)
}
function Field($obj,$name){,$obj.GetType().GetField($name,$ins).GetValue($obj)}
function FileData([string[]]$names){[Windows.DataObject]::new('FileDrop',$names,$false)}
function Drag($source,$event,$bundle,[Windows.DragDropEffects]$allowed='Copy,Move'){
    $ev=[Windows.DragEventArgs].GetConstructors($ins)[0].Invoke(@(
        $bundle,[Windows.DragDropKeyStates]::LeftMouseButton,$allowed,$source,[Windows.Point]::new(18,18)))
    $ev.RoutedEvent=$event
    $source.RaiseEvent($ev)
    $ev.Effects
}
$island=[AI_Island.Views.IslandWindow]::new()
$card=$island.FindName('Card')
$shelf=Field $island '_shelf'
$staged=Field $shelf Staged
$recent=Field $shelf Recent
$input1=FileData @('X:\图\海岸.png','X:\图\地形.PSD')
$input2=FileData @('X:\图\海岸.png','Y:\文档\报告.docx')
$drop=[Windows.DragDrop]::PreviewDropEvent
$enter=[Windows.DragDrop]::PreviewDragEnterEvent
$over=[Windows.DragDrop]::PreviewDragOverEvent
$cue=$island.FindName('FileCue')
$face=$island.FindName('TextRow')
$label=$island.FindName('FileCueText')
$ring=$island.FindName('FileCueRing')
function Cue([string]$expected){
    $visual=$island.Content
    $visual.Measure([Windows.Size]::new($island.Width,44))
    $visual.Arrange([Windows.Rect]::new(0,0,$island.Width,44))
    $visual.UpdateLayout()
    if(!$expected){
        Check ($face.Visibility -eq 'Visible' -and $cue.Visibility -eq 'Collapsed') 'clock not restored'
        return
    }
    Check ($face.Visibility -eq 'Hidden' -and $cue.Visibility -eq 'Visible' -and !$cue.IsHitTestVisible) 'cue should replace, never cover or intercept'
    Check ($label.Text -eq $expected -and $label.ActualWidth -gt 20 -and $label.ActualHeight -ge 12) "bad cue $expected"
    Check ([Math]::Abs($cue.Width-(Field $island _mainDraw)) -lt 1) 'cue outside main lobe'
}
Check ($card.AllowDrop -and $island.FindName('AgentRail').AllowDrop) 'missing drop target'
Check ((Drag $card $enter ([Windows.DataObject]::new('UnicodeText','test',$false))) -eq 'None') 'text'
Check ((Drag $card $enter $input1 Move) -eq 'None') 'must not move'
Cue ''
$hint=$island.GetType().GetNestedType('FileHint',$stat)
$null=Invoke-Row $island ShowFileCue @([Enum]::Parse($hint,'Invite'))
Cue '拖到这里暂存文件'
$idleRim=$ring.Opacity
Preview $island.Content 'relay-invite'
Check ((Drag $card $enter $input1) -eq 'Copy') 'landing before cancel'
Cue '松开即可暂存'
Check ($ring.Opacity -gt $idleRim) 'valid drop should brighten'
$null=Invoke-Row $island EndLanding @($true)
Cue ''
Check (!$staged.Count -and (Field $island '_count') -eq 0) 'cancel left a ghost lobe'
Check ((Drag $card $enter $input1) -eq 'Copy') 'landing'
foreach($n in 1..25){Check ((Drag $card $over $input1) -eq 'Copy') 'unstable drag-over'}
Cue '松开即可暂存'
Check ((Field $island '_landing') -and (Field $island '_count') -eq 1 -and !$staged.Count) 'landing should not collect'
Check ((Drag $card $drop $input1) -eq 'Copy') 'first batch'
Cue ''
'PASS main capsule: invite, highlight, leave, re-enter, repeated Over, drop, clock restored'
Check ((Drag $card $drop $input2) -eq 'Copy') 'second batch'
Check ($staged.Count -eq 3 -and $staged[2].StartsWith('Y:')) 'ordered dedup'
$large=FileData (1..64|%{"X:\$_.psd"})
$null=Invoke-Row $shelf Download @('Y:\audio.flac',[long]5000)
$null=Invoke-Row $island ShelfChanged @()
Check ($recent.Count -eq 1 -and (Field $island '_count') -eq 2) 'separate download capsule'
$group=@(Invoke-Row $island Bundle @('文件暂存'))
$latest=@(Invoke-Row $island Bundle @('下载接力'))
Check ($group.Count -eq 3 -and $latest.Count -eq 1 -and $latest[0] -notin $group) 'never mix files and recent downloads'
$island.Content.Measure([Windows.Size]::new($island.Width,44))
$island.Content.Arrange([Windows.Rect]::new(0,0,$island.Width,44))
$island.Content.UpdateLayout()
$handle=[Windows.Interop.WindowInteropHelper]::new($island).EnsureHandle()
$drawerType=$top.GetType('AI_Island.Views.FileDrawer',$true)
$drawer=$drawerType.GetConstructors($ins)[0].Invoke(@($island,$shelf,[Action]{},$null))
try{
    $null=Invoke-Row $drawer Refresh @()
    $drawer.Content.Measure([Windows.Size]::new($drawer.Width,$drawer.Height))
    $drawer.Content.Arrange([Windows.Rect]::new(0,0,$drawer.Width,$drawer.Height))
    $drawer.Content.UpdateLayout()
    $list=Field $drawer list
    Check ($list.Children.Count -eq 6 -and $drawer.Width -gt 0) 'file drawer'
    $grip=$list.Children[1].Children[2]
    $cmd=$list.Children[1].Children[1]
    $name=$grip.Content.Children[1]
    $glass=$drawer.FindName('Glass')
    $back=$drawer.FindName('Backdrop')
    $rim=$drawer.FindName('Rim')
    $sheen=$drawer.FindName('Sheen')
    $clock=$island.FindName('TxtTime')
    $frame=$island.FindName('BlurImage')
    $tip=$grip.ToolTip
    Check ($drawer.Resources['TipMaterial'].Visual -eq $glass -and $glass.Children.Count -eq 3) 'tip should sample material only'
    $tip.PlacementTarget=$grip
    $null=$tip.ApplyTemplate()
    $tip.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.ToolTip]::OpenedEvent,$tip))
    Check ($tip.Background -eq $drawer.Resources['TipMaterial'] -and $tip.BorderBrush -eq $rim.BorderBrush) 'glass path tooltip'
    Check (!$drawer.Resources.Contains($top.GetType('AI_Island.Views.PopupGlass'))) 'second sampler'
    foreach($control in $cmd,$grip,$list.Children[2].Children[1]){
        Check ($control.Style -eq $drawer.Resources['RelayTouch']) 'mismatched row, command or bundle style'
        $light=$control.Template.FindName('Light',$control)
        Check ($light -and $light.Opacity -eq 0 -and !$light.IsHitTestVisible) 'idle glass overlay'
    }
    # Change the running capsule, not the drawer. No screen capture or theme edits.
    foreach($tone in 'dark','light'){
        $color=if($tone -eq 'dark'){0x223242}else{0xc0d0e0}
        $bytes=[byte[]]::new(96*4)
        for($x=0;$x -lt 96;$x++){
            $offset=[int](19*[Math]::Sin($x/10))
            for($c=0;$c -lt 3;$c++){$bytes[4*$x+$c]=(($color -shr (8*$c)) -band 255)+$offset}
        }
        $frame.Source=[Windows.Media.Imaging.BitmapSource]::Create(96,1,96,96,[Windows.Media.PixelFormats]::Bgr32,$null,$bytes,384)
        $null=Invoke-Row $island UpdateInkFromBackground @($color)
        # Do not pump the application dispatcher: that would start the real island.
        $island.Content.UpdateLayout()
        $drawer.Content.UpdateLayout()
        Check ($back.Source -eq $frame.Source -and $back.Effect -eq $frame.Effect -and $back.Opacity -eq $frame.Opacity) 'live frame and blur'
        Check ($sheen.Background -eq $island.FindName('GlassSheen').Background -and $sheen.Opacity -eq $island.FindName('GlassSheen').Opacity) 'sheen'
        Check ($rim.BorderBrush -eq $island.FindName('GlassRim').BorderBrush -and $rim.BorderThickness -eq $island.FindName('GlassRim').BorderThickness) 'rim'
        Check ($drawer.FindName('ReadVeil').Fill -eq $island.FindName('ReadVeil').Fill) 'veil'
        Check (($clock.Foreground.Color.R -gt 128) -eq ($tone -eq 'dark')) 'expected ink polarity'
        Check ($drawer.Resources['InkText'].Color -eq $clock.Foreground.Color) 'scroll ink'
        foreach($text in $name,$cmd.Content,$tip.Content,(Field $drawer lead)){
            Check ($text.Foreground.Color -eq $clock.Foreground.Color -and $text.FontFamily -eq $clock.FontFamily) "ink or font on $($text.Text) / $tone"
            for($p=$text;$p;$p=[Windows.Media.VisualTreeHelper]::GetParent($p)){
                Check (!$p.Effect -and !$p.CacheMode) 'blur on text'
            }
        }
        Preview $island.Content "relay-capsules-$tone"
        Preview $drawer.Content "relay-drawer-$tone"
        Check ((Drag $card $enter $input1) -eq 'Copy') 'staged files must accept another drop'
        Cue '松开即可暂存'
        Check ($label.Foreground.Color -eq $clock.Foreground.Color -and $ring.BorderBrush.Color -eq $clock.Foreground.Color) "cue ink $tone"
        Preview $island.Content "relay-main-drop-$tone"
        $null=Invoke-Row $island EndLanding @($true)
        Cue ''
    }
    $scroll=$drawer.FindName('Layout').Children[2]
    try{
        while($staged.Count -lt 64){$staged.Add("X:\test-$($staged.Count).txt")}
        $null=Invoke-Row $drawer Refresh @()
        $drawer.Content.Measure([Windows.Size]::new($drawer.Width,$drawer.Height))
        $drawer.Content.Arrange([Windows.Rect]::new(0,0,$drawer.Width,$drawer.Height))
        $drawer.Content.UpdateLayout()
        $bar=$scroll.Template.FindName('PART_VerticalScrollBar',$scroll)
        Check ($scroll.ScrollableHeight -gt 0 -and $bar.ActualWidth -eq 16 -and $bar.Visibility -eq 'Visible') 'long list scroll target'
        Check ($drawer.FindName('GlassClip').Rect.Size -eq $glass.RenderSize) 'clip after resize'
        $null=Invoke-Row $island UpdateInkFromBackground @(0x111111)
        Check ($drawer.Resources['InkText'].Color -eq $clock.Foreground.Color) 'active scroll polarity'
        # Exercise the post-OLE path without changing the mouse, clipboard or the real desktop.
        $island.GetType().GetField('_drawer',$ins).SetValue($island,$drawer)
        $row=$list.Children[1]
        $scroll.ScrollToVerticalOffset(240);$drawer.Content.UpdateLayout()
        $offset=$scroll.VerticalOffset
        $watch=[Diagnostics.Stopwatch]::StartNew()
        try{
            foreach($n in 1..100){
                foreach($key in '_sending','_fromShelf'){$island.GetType().GetField($key,$ins).SetValue($island,$true)}
                Check ((Drag $card $enter $input1) -eq 'None' -and (Drag $card $drop $input1) -eq 'None') 'own outgoing drag re-entered shelf'
                $null=Invoke-Row $island FinishFileDrag @()
                Check (!(Field $island _sending) -and !(Field $island _landing) -and $list.Children[1] -eq $row) 'unnecessary outgoing drawer rebuild'
            }
            $watch.Stop()
            Check ($list.Children.Count -eq 67 -and $scroll.VerticalOffset -eq $offset -and $staged.Count -eq 64) 'post-OLE shelf or scroll changed'
            "PASS 100 drag returns, 64 items, no row rebuild or re-entry, unchanged scroll; synthetic loop $($watch.ElapsedMilliseconds) ms"
            $island.GetType().GetField('_sending',$ins).SetValue($island,$true)
            $null=Invoke-Row $island RefreshFlow @()
            $null=Invoke-Row $island ShelfChanged @()
            Check ((Field $island _pendingFlow) -and (Field $island _pendingShelf) -and $list.Children[1] -eq $row) 'refresh inside OLE'
            $null=Invoke-Row $island FinishFileDrag @()
            Check (!(Field $island _pendingShelf) -and !(Field $island _pendingFlow)) 'stale queued work'
        }finally{$island.GetType().GetField('_drawer',$ins).SetValue($island,$null)}
    }finally{while($staged.Count -gt 3){$staged.RemoveAt($staged.Count-1)}}
    'PASS attached relay: live glass, adaptive ink, type, path, controls, scroll, no extra capture'
}finally{$drawer.Close()}
Check ((Invoke-Row $shelf Expire @([long]64999)) -eq $false) 'early expiry'
Check ((Invoke-Row $shelf Expire @([long]65000)) -and $staged.Count -eq 3) 'expiry affected staged files'
$arg=[object[]]::new(1);$arg[0]=$large.GetData('FileDrop',$false)
Check (!(Invoke-Row $shelf Add $arg) -and $staged.Count -eq 3) 'partial overflow'
'PASS WPF drop, split, copy-only, Unicode batches, deduplication, drawer layout, separate downloads, expiry, overflow'

$one=[string]$staged[0]
$batch=@([string[]]$staged.ToArray(),$false,$true)
Check (Invoke-Row $shelf TogglePin @($one)) 'pin'
Check (!(Invoke-Row $shelf CompleteDrag $batch) -and $staged.Count -eq 3) 'cancel drag'
$batch[1]=$true
Check ((Invoke-Row $shelf CompleteDrag $batch) -and $staged.Count -eq 1 -and $staged[0] -eq $one) 'keep pinned'
$null=Invoke-Row $shelf TogglePin @($one)
Check ((Invoke-Row $shelf CompleteDrag $batch) -and !$staged.Count) 'unpin and consume'
$null=Invoke-Row $shelf Download @($one,[long]100)
$arg[0]=[string[]]@($one)
$null=Invoke-Row $shelf Add $arg
$batch[2]=$false
Check (!(Invoke-Row $shelf CompleteDrag $batch) -and $staged.Count -eq 1) 'recent to staged'
'PASS pin, cancellation, successful copy, recent to staged'
$affinity=$bottom.GetType('TideDock.Native.FileAffinity',$true)
$read=$affinity.GetMethod('Read',$stat)
$fits=$affinity.GetMethod('Fits',$stat)
foreach($case in @(@('x.png','photoshop','wps'),@('x.psd','adobephotoshop2026','excel'),@('x.docx','wps','blender'),
  @('x.pdf','msedge','photoshop'),@('x.xlsx','excel','winword'),@('x.pptx','powerpnt','excel'),
  @('x.mp4','resolve','winword'),@('x.mp3','audacity','chrome'),@('x.py','code','vlc'),@('x.glb','blender','wps'))){
    $k=$read.Invoke($null,@((FileData @("X:\$($case[0])"))))
    Check ($fits.Invoke($null,@($k,$case[1])) -and !$fits.Invoke($null,@($k,$case[2]))) "affinity $case"
}
$types=$read.Invoke($null,@($input2))
$mask=$top.GetType('TideDock.Native.FileAffinity').GetMethod('Union',$stat)
$arg[0]=$input2.GetData('FileDrop',$false)
Check ([int]$types -eq [int]$mask.Invoke($null,$arg) -and [int]$types -eq 3) 'mixed type mask'
$input2.SetData('FileGroupDescriptorW',[IO.MemoryStream]::new(),$false)
Check ([int]$read.Invoke($null,@($input2)) -eq 0) 'virtual data requested'
'PASS native HDROP, 10 app matches and exclusions, mixed category hint, virtual file guard'

$relay=$top.GetType('AI_Island.Services.DownloadRelay',$true)
$tmp=[IO.Directory]::CreateTempSubdirectory('TideRelay-')
$seen=[Collections.Concurrent.ConcurrentQueue[string]]::new()
$action=[Delegate]::CreateDelegate([Action[string]],$seen,'Enqueue')
$partial=Join-Path $tmp.FullName '新文件.png.crdownload'
$finished=Join-Path $tmp.FullName '新文件.png'
$busy=Join-Path $tmp.FullName 'a.pdf'
$old=Join-Path $tmp.FullName 'old.txt'
$watch=$stream=$null
try{
    [IO.File]::WriteAllText($old,'baseline')
    $watch=$relay.GetConstructors($ins)[0].Invoke(@($tmp.FullName,$action))
    [IO.File]::AppendAllText($old,'changed')
    [IO.File]::WriteAllText($partial,'part')
    $open=$drawerType.GetMethod('OpenRequest',$stat)
    $blocked=$false
    try{$null=$open.Invoke($null,@([string]$partial))}catch{$blocked=$_.Exception.GetBaseException() -is [IO.IOException];if(!$blocked){throw}}
    Check $blocked 'partial file opened'
    $stream=[IO.File]::Open($busy,'CreateNew','Write','Read')
    $stream.WriteByte(42);$stream.Flush()
    Start-Sleep -Milliseconds 2600
    Check ($seen.IsEmpty) 'old, temporary or locked file leaked'
    [IO.File]::Move($partial,$finished)
    $stream.Dispose()
    for($n=0;$n -lt 55 -and $seen.Count -lt 2;$n++){Start-Sleep -Milliseconds 100}
    Check ($seen.Count -eq 2 -and $busy -in $seen.ToArray() -and $finished -in $seen.ToArray()) 'ready notifications'
    foreach($path in $finished,$busy,$old){
        $request=$open.Invoke($null,@([string]$path))
        Check ($request.UseShellExecute -and $request.Verb -eq 'open' -and $request.FileName -eq $path) 'wrong default open request'
    }
    $scriptPath=Join-Path $tmp.FullName 'test item.cmd'
    try{
        [IO.File]::WriteAllText($scriptPath,'')
        $select=$open.Invoke($null,@([string]$scriptPath))
        Check (!$select.UseShellExecute -and $select.FileName.EndsWith('explorer.exe') -and $select.ArgumentList[1] -eq $scriptPath) 'direct script launch'
    }finally{[IO.File]::Delete($scriptPath)}
    $missing=$false
    try{$null=$open.Invoke($null,@([string]$scriptPath))}catch{$missing=$_.Exception.GetBaseException() -is [IO.FileNotFoundException]}
    Check $missing 'removed file should not launch'
    'PASS completed image, PDF and text shell requests, partial and deleted files, scripts select only'
    'PASS real filesystem: new files only, ignored temp and partial writes, rename promotion, unlock, no duplicate'
}finally{
    if($watch){$watch.Dispose()}
    if($stream){$stream.Dispose()}
    foreach($file in $partial,$finished,$busy,$old){[IO.File]::Delete($file)}
    $tmp.Delete($false)
}
