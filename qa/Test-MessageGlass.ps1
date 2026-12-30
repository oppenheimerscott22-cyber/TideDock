# Synthetic WPF visual tree. No screen capture, notifications, audio or OS theme changes.
param([string]$Dll=(Join-Path $PSScriptRoot '..\app\Island\AI-Island.dll'),[string]$RenderTo)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$lib=[Reflection.Assembly]::LoadFrom((Get-Item -LiteralPath $Dll).FullName)
$inst=[Reflection.BindingFlags]'NonPublic,Instance'
$stat=[Reflection.BindingFlags]'NonPublic,Static'
$popup=$lib.GetType('AI_Island.Views.MsgPopupWindow',$true)
$bubble=$lib.GetType('AI_Island.Services.Bubble',$true).GetConstructors()[0]
$media=$lib.GetType('AI_Island.Services.MediaCard',$true).GetConstructors()[0]
$owner=$popup.GetField('island',$stat)
$isle=[AI_Island.Views.IslandWindow]::new()
$ink=$isle.GetType().GetMethod('UpdateInkFromBackground',$inst)
$long='这是一条合成消息。'*7
function Assert($ok,$why){if(!$ok){throw "$kind / $tone : $why"}}
function Same($a,$b,$why){Assert ($null -ne $a -and [object]::ReferenceEquals($a,$b)) $why}
function HostView($name){$isle.FindName($name)}
function View($name){$win.FindName($name)}
function Sharp($node,$id){
    Assert ($node.UseLayoutRounding -and $node.SnapsToDevicePixels -and
        [Windows.Media.TextOptions]::GetTextFormattingMode($node) -eq 'Display' -and
        [Windows.Media.TextOptions]::GetTextRenderingMode($node) -eq 'Grayscale' -and
        [Windows.Media.TextOptions]::GetTextHintingMode($node) -eq 'Fixed') "text metrics $id"
    for($p=$node;$p;$p=[Windows.Media.VisualTreeHelper]::GetParent($p)){
        if($p -is [Windows.UIElement]){Assert (!$p.Effect -and !$p.CacheMode) "blurred ancestor of $id"}
    }
}
function Signal($kind,$text,[double]$progress=-1){
    $song=$null
    if($kind -eq 'media'){$song=$media.Invoke(@('播放器','曲目','艺人',$true,$true,$true,$true,$null))}
    $alert=$kind -in 'balance','reset'
    $glyph=if($alert){[char]0xE7BA}else{[char]0xE715}
    $bubble.Invoke(@($kind,"提醒 · $kind",$text,[string]$glyph,$null,$kind,5000,$progress,$song,$alert))
}
function Arrange([int]$width){
    $win.Content.Measure([Windows.Size]::new($width,124))
    $win.Content.Arrange([Windows.Rect]::new(0,0,$width,124))
    $win.Content.UpdateLayout()
    $win.Dispatcher.Invoke([Action]{},[Windows.Threading.DispatcherPriority]::ApplicationIdle)
    $win.Content.UpdateLayout()
}
function Pixel($visual,$x,$y,$label){
    $r=[Windows.Media.Imaging.RenderTargetBitmap]::new(396,124,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $r.Render($visual)
    if($RenderTo -and $kind -in 'im','media','balance'){
        $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new()
        $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($r))
        $stream=[IO.File]::Create((Join-Path $RenderTo "$label-$kind-$tone.png"))
        try{$encoder.Save($stream)}finally{$stream.Dispose()}
    }
    $bytes=[byte[]]::new(4)
    $r.CopyPixels([Windows.Int32Rect]::new($x,$y,1,1),$bytes,4,0)
    return [BitConverter]::ToUInt32($bytes,0)
}
$owner.SetValue($null,$isle)
try{
    $baseline=@{}
    $kinds='im','toast','flash','progress','agent','balance','update','preview','media','reset'
    foreach($kind in $kinds){
        $win=$popup.GetConstructors($inst)[0].Invoke(@((Signal $kind $long)))
        try{
            $sampleBrush=$popup.GetField('detailSample',$inst).GetValue($win)
            $tip=(View TxtBody).ToolTip
            $null=$tip.ApplyTemplate()
            $hint=$tip.Template.FindName('TipText',$tip)
            foreach($tone in 0,16777215){
                $pixel=[byte]($tone -band 255)
                $source=[Windows.Media.Imaging.BitmapSource]::Create(1,1,96,96,[Windows.Media.PixelFormats]::Bgr32,$null,[byte[]]@($pixel,$pixel,$pixel,255),4)
                (HostView BlurImage).Source=$source
                $ink.Invoke($isle,@($tone))
                Arrange 396
                Same (View Backdrop).Source $source 'stale frame'
                Same (View Backdrop).Effect (HostView BlurImage).Effect 'blur'
                Same (View Sheen).Background (HostView GlassSheen).Background 'sheen'
                Same (View Rim).BorderBrush (HostView GlassRim).BorderBrush 'rim'
                Same (View ReadVeil).Fill (HostView ReadVeil).Fill 'adaptive tint'
                Assert ($null -eq (HostView TextRow).Effect) 'top capsule halo'
                Assert ($null -eq (View Details).Effect -and $null -eq (View Card).Effect) 'halo on details'
                foreach($id in 'TxtTime','TxtCenter','TxtRight'){
                    $text=HostView $id
                    Assert ([Windows.Media.TextOptions]::GetTextFormattingMode($text) -eq 'Display' -and
                      [Windows.Media.TextOptions]::GetTextRenderingMode($text) -eq 'Grayscale' -and
                      [Windows.Media.TextOptions]::GetTextHintingMode($text) -eq 'Fixed') "top ink $id"
                }
                Same $win.Foreground (HostView TxtTime).Foreground 'window ink'
                Assert ((View Backdrop).Opacity -eq (HostView BlurImage).Opacity -and (View Sheen).Opacity -eq (HostView GlassSheen).Opacity) 'layer opacity'
                Assert ((View Card).Background.Color.A -eq 0 -and (View GlassClip).Rect.Width -eq 372) 'unexpected solid background or wrong clip'
                Assert ($null -eq (View Dismiss)) 'obsolete close button'
                foreach($id in 'TxtTitle','TxtBody','TxtTime','Track','Artist','Play'){
                    Same (View $id).Foreground $win.Foreground "ink $id"
                    Sharp (View $id) $id
                }
                if($kind -in 'balance','reset'){
                    $expected=if($tone){'#FF9F3300'}else{'#FFFFA486'}
                    Assert ((View Symbol).Foreground.Color.ToString() -eq $expected) 'warning lost'
                }
                Same $sampleBrush.Visual (View Glass) 'tip uses text or a different material'
                foreach($id in 'TxtBody','Prev','Play','Next'){
                    $t=(View $id).ToolTip
                    Same $t.Background $sampleBrush "tooltip material $id"
                    Same $t.Foreground $win.Foreground "tooltip ink $id"
                }
                Assert ($hint.Text -ceq $long -and $hint.TextWrapping -eq 'Wrap') 'message detail'
                Sharp $hint 'detail tip'
                $sample=Pixel $win.Content 198 21 'card'
                $tip.Measure([Windows.Size]::new(396,124))
                $tip.Arrange([Windows.Rect]::new(0,0,$tip.DesiredSize.Width,$tip.DesiredSize.Height))
                $tip.UpdateLayout()
                $hintSample=Pixel $tip 198 12 'detail'
                Assert (($hintSample -shr 24) -gt 150 -and [Math]::Abs([int]($hintSample -band 255)-[int]($sample -band 255)) -lt 25) 'rendered tooltip glass missing or off-tone'
                if(!$baseline.ContainsKey($tone)){$baseline[$tone]=$sample}
                Assert ($sample -eq $baseline[$tone] -and ($sample -shr 24) -gt 150) 'rendered materials differ or are missing'
            }
            $multi="第一行`n第二行`n这里也要看得到"
            $rebind=Signal 'toast' $multi
            $rebind.Title='这是一个很长很长的消息来源或者群聊名称，缩窄后仍能看完整'
            $popup.GetMethod('Bind',$inst).Invoke($win,@($rebind))
            Arrange 330
            Assert ((View TxtBody).ToolTip.Content -ceq $multi -and (View TxtTitle).ToolTip.Content -ceq $rebind.Title) 'short multiline or truncated sender has no detail'
            $popup.GetMethod('Bind',$inst).Invoke($win,@((Signal 'progress' '完成进度' .68)))
            Arrange 330
            Assert ((View ProgressScale).ScaleX -eq .68 -and (View Rail).Visibility -eq 'Visible' -and
                $null -eq (View TxtBody).ToolTip -and $null -eq (View TxtTitle).ToolTip -and (View GlassClip).Rect.Width -eq 306) 'stale tooltip or broken progress/resize'
            Same (View Symbol).Foreground $win.Foreground 'stale alert glyph color'
        }finally{$win.Close()}
    }
    Assert (($baseline[0] -band 255) -lt 120 -and ($baseline[16777215] -band 255) -gt 170) 'glass backdrop did not change'
    "PASS: $($kinds.Count) notice routes x light/dark, identical glass samples, live ink, long text + controls, progress & resize"
}finally{$owner.SetValue($null,$null);$isle.Close()}
