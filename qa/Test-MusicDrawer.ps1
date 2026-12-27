#requires -Version 7.6
# Isolated WPF host. -Live reads current player capability only, never invokes a
# button in another app. No system media commands or changes to the real library.
param([string]$Dll=(Join-Path $PSScriptRoot '..\app\Island\AI-Island.dll'),
      [switch]$Live,[string]$RenderTo)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework,UIAutomationTypes,UIAutomationClient
$lib=[Reflection.Assembly]::LoadFrom((gi -LiteralPath $Dll).FullName)
$inst=[Reflection.BindingFlags]'NonPublic,Public,Instance'
$stat=[Reflection.BindingFlags]'NonPublic,Public,Static'
$heart=$lib.GetType('AI_Island.Services.PlayerHeart',$true)
$player=$lib.GetType('AI_Island.Services.PlayerActivity',$true)
$media=$lib.GetType('AI_Island.Services.IslandMedia',$true)
$card=$lib.GetType('AI_Island.Services.MediaCard',$true)
$local=$lib.GetType('TideMusic.LocalHearts',$true)
$pendant=$lib.GetType('AI_Island.Views.LyricPendant',$true)
function Check($ok,$why){if(!$ok){throw $why}}
function Music($name,$playing=$true,$prev=$true,$next=$true,$title='示例曲',$artist='Demo'){
    $card.GetConstructors()[0].Invoke(@($name,$title,$artist,$playing,$prev,$true,$next,$null))
}
function WaitUI([int]$ms){
    $frame=[Windows.Threading.DispatcherFrame]::new()
    $timer=[Windows.Threading.DispatcherTimer]::new()
    $timer.Interval=[timespan]::FromMilliseconds($ms)
    $timer.add_Tick({$timer.Stop();$frame.Continue=$false})
    $timer.Start();[Windows.Threading.Dispatcher]::PushFrame($frame)
}
function Render($v,$name,$width,$height){
    if(!$RenderTo){return}
    $bmp=[Windows.Media.Imaging.RenderTargetBitmap]::new(($width*2),($height*2),192,192,[Windows.Media.PixelFormats]::Pbgra32)
    $bmp.Render($v)
    $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp))
    $stream=[IO.File]::Create((Join-Path $RenderTo ($name+'.png')))
    try{$encoder.Save($stream)}finally{$stream.Dispose()}
}
$tmp=Join-Path ([IO.Path]::GetTempPath()) ('tide-hearts-'+[guid]::NewGuid().ToString('N')+'.json')
$store=$local.GetConstructors($inst)[0].Invoke(@([string]$tmp))
$key=$heart.GetMethod('Identify',$stat).Invoke($null,@((Music 'QQMusic' $true $true $true 'Тест・テスト' 'Démo')))
try{
    foreach($choice in $true,$true,$false){
        $local.GetMethod('Save',$inst).Invoke($store,@($key,$choice))
        $rows=$local.GetMethod('Read',$inst).Invoke($store,@())
        Check ($rows.Count -eq [int]$choice -and (!$choice -or $rows[0].Equals($key))) 'Local store / unicode / idempotence'
    }
    [IO.File]::WriteAllText($tmp,'{bad')
    try{$local.GetMethod('Save',$inst).Invoke($store,@($key,$true))}catch{}
    Check ((gc -Raw -LiteralPath $tmp) -eq '{bad') 'Damaged library overwritten'
}finally{if(Test-Path -LiteralPath $tmp){Remove-Item -LiteralPath $tmp}}
Check (!$heart.GetMethod('Identify',$stat).Invoke($null,@((Music 'cloudmusic' $true $true $true '网易云音乐' '本机音乐')))) 'Generic favourite key'
'PASS: isolated local hearts persist, deduplicate, remove, protect malformed library and reject unknown songs'
[Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
$owner=[AI_Island.Views.IslandWindow]::new()
$w=$pendant.GetConstructors($inst)[0].Invoke(@($owner))
function Part($name){$w.FindName($name)}
function Draw($track){$pendant.GetMethod('SetTools',$inst).Invoke($w,@($track));$v.UpdateLayout()}
try{
    $pendant.GetMethod('Caption',$inst).Invoke($w,@('潮汐桌面  ·  桌面歌词','示例字幕'))
    $pendant.GetField('mount',$inst).SetValue($w,[Windows.Point]::new(363,53))
    $pendant.GetField('centre',$inst).SetValue($w,363.0)
    $motion=$pendant.GetField('motion',$inst).GetValue($w)
    $motion.GetType().GetMethod('Start',$inst).Invoke($motion,@($false))
    $v=$w.Content
    $v.Measure([Windows.Size]::new(726,306));$v.Arrange([Windows.Rect]::new(0,0,726,306))
    $pendant.GetMethod('Paint',$inst).Invoke($w,@());$v.UpdateLayout()
    $original=Part Plate
    $platePos=(Part Lines).TranslatePoint([Windows.Point]::new(0,0),$v)
    foreach($name in 'cloudmusic','QQMusic','Spotify','AppleMusic','KuGou','KwMusic','SodaMusic','foobar2000','MusicBee','AIMP'){
        $song=Music $name
        Check ($media.GetMethod('Label',$stat).Invoke($null,@($name)) -ne '媒体播放') 'Bad mapping'
        Draw $song
        Check ((Part Plate).ActualHeight -eq 136 -and (Part GlassClip).Rect.Height -eq 136) 'Glass not resized'
        Check ((Part Lines).TranslatePoint([Windows.Point]::new(0,0),$v) -eq $platePos) 'Lyric moved'
        foreach($id in 'Previous','Toggle','Next','Like'){
            $button=Part $id
            $pos=$button.TranslatePoint([Windows.Point]::new(0,0),$original)
            Check ($pos.Y -ge 78 -and $pos.Y+$button.ActualHeight -lt 136 -and $pos.X -gt 0 -and $pos.X+$button.ActualWidth -lt 410) "Clipped $id at $pos"
        }
        Check ((Part Toggle).IsEnabled -and [Windows.Automation.AutomationProperties]::GetName((Part Toggle)) -eq '暂停') 'Not pause'
        Draw (Music $name $false $false $false)
        Check ([Windows.Automation.AutomationProperties]::GetName((Part Toggle)) -eq '播放' -and !(Part Previous).IsEnabled -and !(Part Next).IsEnabled) 'Disabled control capability'
        Draw $null
        Check ((Part Plate).ActualHeight -eq 78 -and (Part Tools).Visibility -eq 'Collapsed' -and (Part GlassClip).Rect.Height -eq 78) 'Drawer did not close'
    }
    Draw (Music 'offline')
    WaitUI 420
    $v.UpdateLayout()
    Check ((Part LikeText).Text -eq '本地喜欢' -and (Part Like).IsEnabled) "Expected local fallback: $((Part LikeText).Text)"
    Check ([object]::ReferenceEquals($original,(Part Plate)) -and (Part Tools).IsHitTestVisible) 'Second card'
    Render $v music-tools 726 306
    'PASS: 10 source mappings, single 78 -> 136 -> 78 plate, stable text, four hit areas, play/pause, availability, local label'
    $r=$lib.GetType('AI_Island.Views.RecordFace',$true)
    $f=$r.GetConstructors($inst)[0].Invoke(@())
    $box=[Windows.Controls.Viewbox]::new();$box.Child=$f
    foreach($on in $false,$true){
        $r.GetMethod('Set',$inst).Invoke($f,@((Music 'offline' $on)))
        $box.Measure([Windows.Size]::new(160,160));$box.Arrange([Windows.Rect]::new(0,0,160,160));$box.UpdateLayout()
        Render $box "pressing-$on" 160 160
    }
}finally{$w.Close()}
if($Live){
    try{
        $found=$player.GetMethod('Probe',$stat).Invoke($null,@([uint32]0))
        if(!$found){'SKIP: no active desktop music source';return}
        $item=Music $found.App $found.Playing $true $true $found.Title $found.Artist
        $media.GetField('last',$stat).SetValue($null,$item)
        $media.GetField('localPlayer',$stat).SetValue($null,$found)
        $work=$heart.GetMethod('Resolve',$stat).Invoke($null,@($item,$null))
        $until=[datetime]::Now.AddSeconds(4)
        while(!$work.IsCompleted -and [datetime]::Now -lt $until){WaitUI 40}
        Check $work.IsCompleted 'Lookup hung'
        $cap=$work.GetAwaiter().GetResult()
        "READ ONLY: $($found.App) heart path=$($cap.Where), transport HWND=$([bool]$found.Main)"
    }finally{$player.GetMethod('Clear',$stat).Invoke($null,@())}
}
