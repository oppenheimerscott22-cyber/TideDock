# pwsh -NoProfile -STA. No user input, no Explorer or real drag targets.
param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'),[string]$RenderTo,[switch]$CheckLocal,[string]$DeepFixture)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationFramework,PresentationCore
[Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
$lib=[Reflection.Assembly]::LoadFrom((Join-Path $AppPath 'TideDock.Panels.dll'))
$t=$lib.GetType('TideDock.Panels.DesktopPanel',$true)
$ins=[reflection.bindingflags]'NonPublic,Public,Instance'
$stat=[reflection.bindingflags]'NonPublic,Public,Static'
$token=[Threading.CancellationToken]::None
function Assert($ok,$label){if(!$ok){throw $label}}
function Method($name){$t.GetMethod($name,$stat)}
function Field($name){,$t.GetField($name,$ins).GetValue($p)}
function Pump([int]$ms=80){
    $until=[Environment]::TickCount64+$ms
    do{
        $p.Dispatcher.Invoke([Action]{},[Windows.Threading.DispatcherPriority]::ApplicationIdle)
        Start-Sleep -Milliseconds 12
    }while([Environment]::TickCount64 -lt $until)
    $p.UpdateLayout()
}
function Visual($o,[type]$kind){
    if($o -is $kind){$o}
    for($i=0;$i -lt [Windows.Media.VisualTreeHelper]::GetChildrenCount($o);$i++){
        Visual ([Windows.Media.VisualTreeHelper]::GetChild($o,$i)) $kind
    }
}
function WaitFor([scriptblock]$condition){
    for($i=0;$i -lt 36;$i++){
        if(&$condition){return}
        Pump 120
    }
    throw "Wait expired (visible=$($p.IsVisible)): $condition"
}
function Control([type]$kind,$name){
    $v=Visual $p $kind|Where-Object {$_.IsVisible -and [Windows.Automation.AutomationProperties]::GetName($_) -eq $name}|select -First 1
    if(!$v -and !$p.IsVisible){throw "offscreen panel dismissed before lookup: $name"}
    if(!$v){throw "missing $name"}
    return $v
}
function Click($name){
    $button=Control ([Windows.Controls.Button]) $name
    $button.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent,$button))
    Pump
}
function KeyPress($target,$key){
    $event=[Windows.Input.KeyEventArgs]::new([Windows.Input.Keyboard]::PrimaryDevice,[Windows.PresentationSource]::FromVisual($target),0,$key)
    $event.RoutedEvent=[Windows.Input.Keyboard]::PreviewKeyDownEvent
    $target.RaiseEvent($event)
    Pump
}
function CenterOf($element) {
    $element.TranslatePoint([Windows.Point]::new($element.ActualWidth/2,$element.ActualHeight/2),$p)
}
function CheckFileAlignment($list,[switch]$Compact){
    $blocks=@(Visual $p ([Windows.Controls.TextBlock])|Where-Object IsVisible)
    $origin=[Windows.Point]::new(0,0)
    $left=$null
    foreach($name in '超级搜索','空间分析','文件索引','全局搜索','智能回收站','此电脑','主页','桌面收纳'){
        $item=$blocks|Where-Object Text -eq $name|Select-Object -First 1
        Assert ($null -ne $item) "sidebar caption: $name"
        $x=$item.TranslatePoint($origin,$p).X
        if($null -eq $left){$left=$x}
        Assert ([math]::Abs($x-$left) -le 1) "sidebar alignment: $name at $x vs $left"
    }
    $row=$list.ItemContainerGenerator.ContainerFromIndex(0)
    $cells=@(Visual $row ([Windows.Controls.TextBlock]))
    Assert ($cells.Count -eq 5) 'file row realized'
    foreach($n in 0..3){
        $label=@('名称','修改日期','类型','大小')[$n]
        $head=$blocks|Where-Object Text -eq $label|Select-Object -First 1
        if($Compact -and $n -in 1,3){continue}
        Assert ($null -ne $head -and $head.ActualWidth -gt 0) "column header: $label"
        $delta=$head.TranslatePoint($origin,$p).X-$cells[$n+1].TranslatePoint($origin,$p).X
        Assert ([math]::Abs($delta) -le 1) "header/row alignment: $label delta=$delta"
    }
}
function Render($name){
    if(!$RenderTo){return}
    $visual=Field stage
    $img=[Windows.Media.Imaging.RenderTargetBitmap]::new(1052,692,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $img.Render($visual)
    $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($img))
    $out=[IO.File]::Create((Join-Path $RenderTo "$name.png"))
    try{$encoder.Save($out)}finally{$out.Dispose()}
}
function PdfFixture($path){
    $pdf="%PDF-1.4`n"
    $xref="xref`n0 5`n0000000000 65535 f `n"
    $n=0
    foreach($obj in @('<< /Type /Catalog /Pages 2 0 R >>','<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>',
        '<< /Type /Page /Parent 2 0 R /Resources << >> /MediaBox [0 0 100 120] >>',
        '<< /Type /Page /Parent 2 0 R /Resources << >> /MediaBox [0 0 120 100] >>')){
        $n++;$xref+=$pdf.Length.ToString("D10")+" 00000 n `n";$pdf+="$n 0 obj`n$obj`nendobj`n"
    }
    $pdf+=$xref+"trailer`n<< /Root 1 0 R /Size 5 >>`nstartxref`n"+$pdf.Length+"`n%%EOF`n"
    [IO.File]::WriteAllText($path,$pdf,[Text.Encoding]::ASCII)
}
$temp=[IO.Directory]::CreateTempSubdirectory("TideTest-")
$left=$temp.CreateSubdirectory('工作区')
$child=$left.CreateSubdirectory('资料')
$right=$temp.CreateSubdirectory('交接')
$file="$left\潮汐文件.txt"
$pdf="$left\图册.pdf"
$pic="$left\标志.png"
$movie=Join-Path $env:windir 'SystemApps\Microsoft.Windows.CloudExperienceHost_cw5n1h2txyewy\media\oobe-intro.mp4'
$p=$null
try{
    $match=$lib.GetType('TideDock.Panels.NameMatch')
    foreach($term in 'chaoxiwenjian','cxwj','cxwj.txt','潮汐 文件','潮文件','rejected'){
        $matcher=$match.GetConstructors($ins)[0].Invoke(@($term))
        try{$val=$match.GetMethod('Score',$ins).Invoke($matcher,@("潮汐文件.txt"))
            Assert (($val -ge 0) -eq ($term -ne 'rejected')) "match $term"
        }finally{$matcher.Dispose()}
    }
    'PASS filename, syllables, initials, fuzzy, tokens and negative'
    [IO.File]::WriteAllText($file,'临时文本，验证预览')
    [IO.File]::WriteAllText("$child\笔记.md",'1')
    [IO.File]::WriteAllText("$left\unfinished.crdownload",'2')
    PdfFixture $pdf
    $asset=Join-Path $PSScriptRoot '..\src\TideDock.png'
    if(Test-Path $asset){[IO.File]::Copy($asset,$pic)}
    $dirs=[Collections.Generic.Dictionary[string,string]]::new()
    $dirs.Add($left.FullName,'微信');$dirs.Add($child.FullName,'QQ')
    $rows=(Method Incoming).Invoke($null,@($dirs,$false,$token))
    Assert (@($rows|? Type -eq 'QQ').Count -eq 1 -and !($rows.Name -match 'crdownload')) 'inbox source, dedup, partial'
    $copy=Method CopyBatch
    $r=$copy.Invoke($null,@([string[]]@($file,$child.FullName),$right.FullName))
    Assert ($r.Item1 -eq 2 -and (Test-Path "$right\资料\笔记.md")) 'folder copy'
    $r=$copy.Invoke($null,@([string[]]@($left.FullName),$child.FullName))
    Assert ($r.Item2 -eq 1) 'copy into self'
    'PASS QQ + WeChat synthetic inbox, nested copies and self-copy guard'
    $p=[Activator]::CreateInstance($t,@(0,[Action]{},[Action[int]]{}))
    $p.ShowActivated=$false;$p.Left=-16000;$p.Top=-16000;$p.Show()
    $p.MediaSources=@($left.FullName)
    $tab=(Field tabs)[0];$tab.Path=$left.FullName;(Field reload).Invoke()
    Pump 330
    $a=Control ([Windows.Controls.ListBox]) '当前文件夹内容'
    Assert ($a.Items.Count -ge 4) 'first folder'
    Render 'file-single'
    CheckFileAlignment $a
    $a.Height=96;Pump
    CheckFileAlignment $a
    $a.ClearValue([Windows.FrameworkElement]::HeightProperty);Pump
    CheckFileAlignment $a
    'PASS left rail and column alignment with and without vertical scrollbar'
    $a.SelectedItem=($a.Items|? Path -eq $file)
    KeyPress $a ([Windows.Input.Key]::Space)
    Assert ($null -ne (Field closePreview)) 'text preview'
    KeyPress $p ([Windows.Input.Key]::Space)
    Assert ($null -eq (Field closePreview)) 'space release'
    if(Test-Path $pic){
        $a.SelectedItem=($a.Items|? Path -eq $pic)
        Click '预览'
        WaitFor {@(Visual $p ([Windows.Controls.Image])|? {$_.IsVisible -and $_.Source}).Count -gt 0}
        Click '关闭预览'
    }
    $a.SelectedItem=($a.Items|? Path -eq $pdf)
    Click '预览'
    WaitFor {@(Visual $p ([Windows.Controls.TextBlock])|? Text -match '第 1 / 2').Count -gt 0}
    Click '下一页'
    WaitFor {@(Visual $p ([Windows.Controls.TextBlock])|? Text -match '第 2 / 2').Count -gt 0}
    Click '关闭预览'
    'PASS native text, image and two PDF pages'
    if($CheckLocal -and (Test-Path $movie)){
        $tab.Path=Split-Path $movie;(Field reload).Invoke();Pump 150
        $a.SelectedItem=($a.Items|? Path -eq $movie)
        Assert ($a.SelectedItem -and $a.SelectedItem.Path -eq $movie) "movie selection, $($a.Items.Count) rows"
        Click '预览'
        $player=Visual $p ([Windows.Controls.MediaElement])|select -First 1
        for($i=0;$i -lt 42 -and !$player.NaturalVideoWidth;$i++){Pump 120}
        Assert ($player.IsMuted -and $player.NaturalVideoWidth -gt 0) "local silent video playback $($player.IsMuted) / $($player.NaturalVideoWidth) / $($player.Position)"
        Click '播放 / 暂停';Click '关闭预览'
        Assert (!$player.Source) 'release media'
        'PASS local video stream, muted, pause and release'
    }
    $tab.Path=$left.FullName;(Field reload).Invoke();Pump
    KeyPress $p ([Windows.Input.Key]::F6);Pump 200
    $dest=Control ([Windows.Controls.ListBox]) '右栏内容'
    $dest.Focus()|Out-Null;Pump
    $input=Control ([Windows.Controls.TextBox]) '文件夹路径'
    $input.Text=$right.FullName
    $source=[Windows.PresentationSource]::FromVisual($input)
    $event=[Windows.Input.KeyEventArgs]::new([Windows.Input.Keyboard]::PrimaryDevice,$source,0,[Windows.Input.Key]::Enter)
    $event.RoutedEvent=[Windows.Input.Keyboard]::KeyDownEvent;$input.RaiseEvent($event);Pump 200
    Assert ($dest.Items.Count -eq 2 -and $dest.Items[0].Path.StartsWith($right.FullName) -and $a.Items.Count -ge 4) 'independent columns'
    $data=[Windows.DataObject]::new('FileDrop',[string[]]@($file),$false)
    $drop=[Windows.DragEventArgs].GetConstructors($ins)[0].Invoke(@(
        $data,[Windows.DragDropKeyStates]::LeftMouseButton,[Windows.DragDropEffects]::Copy,$dest.psobject.BaseObject,[Windows.Point]::new(10,10)))
    $drop.RoutedEvent=[Windows.DragDrop]::PreviewDropEvent
    $dest.RaiseEvent($drop);Pump 330
    Assert ($drop.Effects -eq 'Copy' -and (Test-Path "$right\潮汐文件 (2).txt") -and (Test-Path $file)) 'drop copy + suffix'
    Render 'file-dual'
    CheckFileAlignment $a -Compact
    (Field fileKey).Invoke([Windows.Input.Key]::F6);Pump
    Assert (!$dest.IsVisible) 'split toggle'
    'PASS F6, independent paths, WPF drop + no overwrite and layout'
    $ws=$temp.CreateSubdirectory('layout')
    $p.ConfigureWorkspace($ws.FullName)
    1..6 | ForEach-Object { (Field fileKey).Invoke([Windows.Input.Key]::T) }
    Pump
    Assert ((Field tabs).Count -eq 7) 'seven tabs'
    Render 'file-tabs'
    $tabCenter=CenterOf (Control ([Windows.Controls.Button]) '新标签页')
    foreach($id in 1..4){
        $btn=Control ([Windows.Controls.Button]) (@('','单布局','左右布局','上下布局','四格布局')[$id])
        Assert ([Windows.Automation.AutomationProperties]::GetAutomationId($btn) -eq "FileLayout$id") "layout id $id"
        $pt=CenterOf $btn
        $title=Visual $btn ([Windows.Controls.TextBlock])|Select-Object -First 1
        $caption=CenterOf $title
        Assert ($title.TextAlignment -eq 'Center' -and [math]::Abs($pt.X-$caption.X) -le 1 -and
            [math]::Abs($pt.Y-$caption.Y) -le 1 -and [math]::Abs($pt.Y-$tabCenter.Y) -le 1) "layout caption $id"
        $hit=$p.InputHitTest($pt)
        Assert ($hit -eq $btn -or ($hit -and $btn.IsAncestorOf($hit))) "layout hit $id"
    }
    Click '上下布局'
    Assert ($dest.IsVisible -and $a.ActualWidth -gt 550) 'horizontal split'
    1..6 | ForEach-Object { (Field fileKey).Invoke([Windows.Input.Key]::W) }
    Pump
    'PASS all four layout hit targets and top/bottom switch with seven tabs'
    Click '四格布局'
    $four=Control ([Windows.Controls.ListBox]) '第4栏内容'
    Assert ($four.IsVisible -and $a.ActualWidth -lt 550) 'quad split'
    (Field stopFiles).Invoke()
    $state=gc "$ws\file-workspace.json" -Raw|ConvertFrom-Json
    Assert ($state.Mode -eq 4 -and $state.Paths[0] -eq $left.FullName -and $state.Extra[0] -eq $right.FullName) 'workspace persistence'
    Click '单布局'
    $p.ConfigureWorkspace($ws.FullName);Pump 180
    Assert ($four.IsVisible) 'workspace restore'
    Click '单布局'
    Click '管理本地索引'
    Click '返回文件'
    Click '分析选中目录或当前路径';Pump 250
    Assert (@(Visual $p ([Windows.Controls.TextBlock])|? Text -match '/\s+\d+ 项').Count -gt 0) 'treemap'
    Click '返回文件'
    $p.OpenOmni();Pump 160
    $query=Control ([Windows.Controls.TextBox]) '输入名称或拼音，例如「微信」「蓝牙」「空间分析」'
    $query.Text='蓝牙'
    WaitFor {@(Visual $p ([Windows.Controls.TextBlock])|? Text -eq '蓝牙').Count -gt 0}
    Click '返回文件'
    'PASS vertical, quad, saved paths, restore, index view, treemap and super search'
    if($CheckLocal){
        (Field fileKey).Invoke([Windows.Input.Key]::K);Pump
        $search=Control ([Windows.Controls.TextBox]) '筛选当前列表 · Ctrl+K 全局搜索'
        $search.Text='cxwj'
        for($i=0;$i -lt 50 -and $file -notin $a.Items.Path;$i++){Pump 100}
        if($file -notin $a.Items.Path){
            "search hints: "+((Visual $p ([Windows.Controls.TextBlock])|? {$_.IsVisible -and $_.Text -match '搜索中|按 Enter|即时搜索|暂不可用|未找到|正在搜索'}).Text -join '|')
        }
        Assert ($file -in $a.Items.Path) "global initials $($tab.Path) $($a.Items.Count)"
        if($DeepFixture){
            $search.Text=[IO.Path]::GetFileName($DeepFixture)
            KeyPress $search ([Windows.Input.Key]::Enter)
            $timer=[diagnostics.stopwatch]::StartNew()
            for($i=0;$i -lt 120 -and $DeepFixture -notin $a.Items.Path;$i++){Pump 125}
            $hint=(Visual $p ([Windows.Controls.TextBlock])|? {$_.IsVisible -and $_.Text -match '搜索中|按 Enter|即时搜索|暂不可用|未找到|正在搜索|跨盘查找|本地固定磁盘'}).Text -join '|'
            Assert ($DeepFixture -in $a.Items.Path) "deep search: $hint / $($a.Items.Count)"
            "Deep hit ms: "+$timer.ElapsedMilliseconds
            'PASS Enter deep search on '+[IO.Path]::GetPathRoot($DeepFixture)
        }
        $search.Text='change';$search.Text=''
        Click '智能收件箱';Pump 500
        Assert ($a.Items.Count -gt 0) 'live inbox'
        'PASS live search, query cancellation and inbox count: '+$a.Items.Count
    }
}finally{
    if($p){$p.Close();Pump 130}
    if($ws){[IO.File]::Delete("$ws\file-workspace.json");$ws.Delete()}
    foreach($item in $pdf,$pic,$file,"$child\笔记.md","$left\unfinished.crdownload","$right\资料\笔记.md","$right\潮汐文件.txt","$right\潮汐文件 (2).txt"){[IO.File]::Delete($item)}
    if(Test-Path "$right\资料"){[IO.Directory]::Delete("$right\资料")}
    $child.Delete();$left.Delete();$right.Delete();$temp.Delete()
}
