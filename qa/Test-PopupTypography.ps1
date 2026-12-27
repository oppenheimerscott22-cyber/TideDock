# Run in a fresh pwsh -NoProfile -STA process. Apply the compiled App.xaml styles
# without running App.OnStartup, showing a window or starting the data collectors.
param([string]$Dll=(Join-Path $PSScriptRoot '..\app\Island\AI-Island.dll'),[switch]$ReportOnly,[string]$RenderTo)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$lib=[Reflection.Assembly]::LoadFrom((Get-Item -LiteralPath $Dll).FullName)
$app=[AI_Island.App]::new()
$app.ShutdownMode='OnExplicitShutdown'
$app.InitializeComponent()
$instance=[Reflection.BindingFlags]'Instance,NonPublic'
$static=[Reflection.BindingFlags]'Static,NonPublic'
function TextNodes([Windows.DependencyObject]$element){
    if($element -is [Windows.Controls.TextBlock] -or $element -is [Windows.Controls.TextBox]){$element}
    for($i=0;$i -lt [Windows.Media.VisualTreeHelper]::GetChildrenCount($element);$i++){
        TextNodes ([Windows.Media.VisualTreeHelper]::GetChild($element,$i))
    }
}
function Inspect-Ink($node){
    $flags=@()
    $metrics=[Windows.Media.TextOptions]::GetTextFormattingMode($node)
    $pixels=[Windows.Media.TextOptions]::GetTextRenderingMode($node)
    $hinting=[Windows.Media.TextOptions]::GetTextHintingMode($node)
    if($metrics -ne 'Display' -or $pixels -ne 'Grayscale' -or $hinting -ne 'Fixed'){$flags+="$metrics/$pixels/$hinting"}
    if(!$node.UseLayoutRounding -or !$node.SnapsToDevicePixels){$flags+='subpixel-layout'}
    for($p=$node;$p;$p=[Windows.Media.VisualTreeHelper]::GetParent($p)){
        if($p -is [Windows.Controls.Viewbox]){$flags+='scaled'}
        if($p -is [Windows.UIElement] -and ($p.Effect -or $p.CacheMode)){$flags+='rasterized'}
    }
    if($flags){$flags -join ','}
}
function Check-Ink($surface,$items){
    if(!$items.Count){throw "$surface empty"}
    $problems=@(foreach($item in $items){Inspect-Ink $item})
    $summary=($problems|Group-Object|ForEach-Object{"$($_.Name) x$($_.Count)"}) -join '; '
    "$surface : $($items.Count) labels/inputs, $($problems.Count) exceptions $summary"
    if($problems.Count -and !$ReportOnly){throw "$surface $summary"}
}
function Layout($window){
    $window.Content.Measure([Windows.Size]::new($window.Width,$window.Height))
    $window.Content.Arrange([Windows.Rect]::new(0,0,$window.Width,$window.Height))
    $window.Content.UpdateLayout()
}
function Check-Glass($win,$name){
    $type=$lib.GetType('AI_Island.Views.PopupGlass',$true)
    $shared=$lib.GetType('AI_Island.Views.IslandGlass',$true)
    $glass=$win.Resources[$type]
    if(!$glass){throw "Missing glass: $name"}
    $card=if($win.Content -is [Windows.Controls.Border]){$win.Content}else{$win.FindName('Card')}
    $layers=$card.Child.Children
    $material=$layers[0].Children
    if($card.Effect -or $card.Background.Color.A -or $material[0].Effect.Radius -ne 16 -or
       $material[0].Opacity -ne .92 -or $material[1].Opacity -ne .55 -or $layers[1].BorderThickness.Bottom -ne 0 -or
       $layers[1].BorderBrush -ne $shared.GetProperty('Rim').GetValue($null) -or
       $material[1].Background -ne $shared.GetProperty('Sheen').GetValue($null)){throw "Wrong material: $name"}
    $main=$win.Resources['InkText']
    $dim=$win.Resources['InkDim']

    $ink=$type.GetMethod('Paint',$instance)
    [GC]::Collect();[GC]::WaitForPendingFinalizers()
    $size=$type.GetField('Columns',$static).GetRawConstantValue()*$type.GetField('Rows',$static).GetRawConstantValue()
    foreach($level in 0,255,0){
        [byte[]]$data=[byte[]]::new(4*$size)
        [Array]::Fill[byte]($data,$level)
        $ink.Invoke($glass,(,$data))
        Layout $win
        $expected=if(!$level){'#FFFFFFFF'}else{'#FF0A0D15'}
        $veil=if(!$level){'#58050911'}else{'#5CFFFFFF'}

        if($main.Color.ToString() -ne $expected -or (![object]::ReferenceEquals($win.Foreground,$main)) -or
           (![object]::ReferenceEquals($win.Resources['InkDim'],$dim)) -or ($dim.Color.R -gt 128) -ne (!$level) -or
           $material[2].Background.Color.ToString() -ne $veil){throw "Stale palette $name $level : main=$main (win=$($win.Foreground)) dim=$dim veil=$($material[2].Background) / expected=$expected $veil"}
        $w=[int]$win.Width;$h=[int]$win.Height
        $r=[Windows.Media.Imaging.RenderTargetBitmap]::new($w,$h,96,96,[Windows.Media.PixelFormats]::Pbgra32)
        $r.Render($win.Content)
        $sample=[byte[]]::new(4)
        $r.CopyPixels([Windows.Int32Rect]::new(5,[int]($h/2),1,1),$sample,4,0)
        if($sample[3] -lt 150 -or ($sample[0] -gt 135) -ne ($level -eq 255)){throw "Missing rendered glass $name $level ($sample)"}
        if($RenderTo -and $name -in 'PerfPanelWindow','TokenWindow','Sample'){
            $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new()
            $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($r))
            $stream=[IO.File]::Create((Join-Path $RenderTo "$name-$level.png"))
            try{$encoder.Save($stream)}finally{$stream.Dispose()}
        }
    }
    "$name : PASS shared rim, sheen, 16px blur, dark / light / dark and in-place ink"
}
foreach($name in 'PopupPageWindow','ScheduleWindow','CourseWindow','PerfPanelWindow','ResetCalendarWindow','TokenWindow'){
    $type=$lib.GetType("AI_Island.Views.$name",$true)
    $win=$type.GetConstructors($instance)[0].Invoke(@())
    try{
        Layout $win
        Check-Ink $name @(TextNodes $win.Content)
        if(!$ReportOnly){Check-Glass $win $name}
        if($name -eq 'TokenWindow' -and !$ReportOnly){
            $hero=$win.FindName('Hero')
            foreach($width in 760,940){
                $win.Width=$width
                foreach($sample in 'US$12,260.17','US$123,456,789.00','12B'){
                    $hero.Text=$sample
                    Layout $win
                    $type.GetMethod('FitHero',$instance).Invoke($win,@())
                    Layout $win
                    $slot=$win.FindName('HeroSlot')
                    if($hero.ActualWidth -gt $slot.ActualWidth+.5 -or $hero.ActualHeight -gt $slot.ActualHeight+.5 -or
                       $hero.FontSize -lt 16 -or $hero.FontSize -gt 49){throw "Amount clipped: $width $sample"}
                }
            }
        }
    }finally{$win.Close()}
}
$menu=[Windows.Window]::new()
try{
    $menu.Width=300;$menu.Height=150
    $items=[Windows.Controls.StackPanel]::new()
    $menu.Content=[Windows.Controls.Border]::new()
    $menu.Content.Child=$items;$menu.Content.CornerRadius=18;$menu.Content.Padding=14
    $lib.GetType('AI_Island.Views.GlassDrag').GetMethod('Attach',$static).Invoke($null,@($menu,$null))
    $label=[Windows.Controls.TextBlock]::new();$label.Text='Agent · 详情'
    $edit=[Windows.Controls.TextBox]::new();$edit.Text='0.125'
    $button=[Windows.Controls.Button]::new();$button.Style=$app.FindResource('MacButtonStyle');$button.Content='全部提供方'
    foreach($el in $label,$edit,$button){$null=$items.Children.Add($el)}
    Layout $menu
    Check-Ink 'Agent / picker / price' @(TextNodes $menu.Content)
    if(!$ReportOnly){Check-Glass $menu 'Sample'}
    $tip=[Windows.Controls.ToolTip]::new();$tip.Content='刷新本机数据'
    $null=$tip.ApplyTemplate()
    Check-Ink 'Tooltip' @($tip)
}finally{$menu.Close()}
