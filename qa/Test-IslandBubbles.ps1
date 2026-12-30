# Run with pwsh -STA: no audio, real messages, clicks, or system theme changes.
param([string]$Dll=(Join-Path $PSScriptRoot '..\app\Island\AI-Island.dll'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$lib=[Reflection.Assembly]::LoadFrom((Get-Item $Dll).FullName)
$static=[Reflection.BindingFlags]'NonPublic,Static'
$instance=[Reflection.BindingFlags]'NonPublic,Instance'
$queue=$lib.GetType('AI_Island.Services.BubbleQueue',$true)
$bubble=$lib.GetType('AI_Island.Services.Bubble',$true)
$music=$lib.GetType('AI_Island.Services.MediaCard',$true)
$popup=$lib.GetType('AI_Island.Views.MsgPopupWindow',$true)
$notices=$lib.GetType('AI_Island.Services.MusicNotices',$true)
$source=$notices.GetMethod('Matches',$static)
if(!$source.Invoke($null,@('','C:\Music\cloudmusic.exe','每日推荐')) -or
   !$source.Invoke($null,@('网易云音乐','','')) -or
   $source.Invoke($null,@('网易云音乐助手','another.exe','每日推荐'))){throw 'App routing'}
$classes=$notices.GetMethod('PopupClass',$static)
foreach($c in 'DesktopLyrics','MiniPlayer','OrpheusBrowserHost','tooltips_class32'){
    if($classes.Invoke($null,@($c))){throw "Unexpected popup: $c"}
}
if(!$classes.Invoke($null,@('SystemHintWindow'))){throw 'Missing player popup class'}
$format=$notices.GetMethod('Format',$static)
$filter=$notices.GetMethod('Accept',$static)
$daily=$format.Invoke($null,@([string[]]@('网易云音乐','每日推荐','精选已更新','立即查看'),$false))
$corner=$format.Invoke($null,@([string[]]@('每 日 推 荐','精选已更新'),$true))
$release=$format.Invoke($null,@([string[]]@('新歌上线','测试'),$true))
if($daily.Title -ne '网易云音乐 · 每日推荐' -or $daily.Kind -ne 'toast' -or !$daily.Open -or $daily.Body -ne '精选已更新' -or
   $release.Title -ne '网易云音乐 · 新歌动态' -or $format.Invoke($null,@([string[]]@('播放','上一首'),$true))){throw 'Music notification routing'}
if(!$filter.Invoke($null,@($daily,0L)) -or $filter.Invoke($null,@($corner,800L)) -or !$filter.Invoke($null,@($release,810L)) -or
   !$filter.Invoke($null,@($daily,14000L))){throw 'Player popup and Windows toast deduplication'}
'PASS NetEase: recommendation, new release, player action, native + local dedupe, no lyrics / tray hovers'
# No visible host: an update waits without interrupting full-screen work.
# Replacing it and then ignoring it must not leave a stale reminder.
$releaseNotice=$popup.GetMethod('ReleaseNotice',$static)
$pending=$popup.GetField('pendingRelease',$static)
foreach($value in '1.0.2|测试说明','1.0.3|另一版说明',''){
    $releaseNotice.Invoke($null,@($value))
    if($pending.GetValue($null) -cne $value){throw 'Update notification defer/replace/withdraw'}
}
'PASS island: release reminder deferred, replaced and withdrawn while hidden'
$q=[Activator]::CreateInstance($queue)
function EventCard($n,$key='',$track=$null){
    $bubble.GetConstructors()[0].Invoke(@('preview','应用',"消息 $n",'!',$null,$key,5000,[double]-1,$track,$false))
}
function Add($item){$queue.GetMethod('Add',$instance).Invoke($q,@($item,$false))}
function Receive([long]$at){$queue.GetMethod('Next',$instance).Invoke($q,@($at))}
$now=[Environment]::TickCount64
$last=6000
foreach($n in 0,1,2,5,10){
    $ms=$queue.GetMethod('Dwell',$static).Invoke($null,@(5500,$n))
    if($ms -ge $last -or $ms -lt 1200){throw "Cadence: $ms"}
    $last=$ms
}
$note=$bubble.GetConstructors()[0].Invoke(@('toast','应用','新消息','!',$null,'',5000,[double]-1,$null,$false))
$accept=$queue.GetMethod('Accept',$instance)
if(!$accept.Invoke($q,@($note,$now)) -or $accept.Invoke($q,@($note,[long]($now+200))) -or !$accept.Invoke($q,@($note,[long]($now+4000)))){throw 'Dedupe'}
Add (EventCard 1);Add (EventCard 2 'song');Add (EventCard 3);Add (EventCard 4 'song')
foreach($n in 1,4,3){if((Receive $now).Body -ne "消息 $n"){throw 'FIFO / coalescing'}}
foreach($n in 1..60){Add (EventCard $n)}
if($queue.GetProperty('Count',$instance).GetValue($q) -ne 32 -or (Receive $now).Body -ne '消息 29' -or (Receive ($now+120000))){throw 'Queue bounds'}
foreach($scale in 1,1.25,1.5,2){
    $w=[int](396*$scale);$h=[int](124*$scale)
    foreach($x in -1440,-900,-20){
        foreach($y in -100,100,2040){
            $p=$popup.GetMethod('Place',$static).Invoke($null,@($x,$y,($y+44),-1440,0,-100,2160,$w,$h))
            if($p.Item1 -lt -1440 -or $p.Item1+$w -gt 0 -or $p.Item2 -lt -100 -or $p.Item2+$h -gt 2160 -or $p.Item3 -ne ($y -eq 2040)){throw 'Off-screen bubble'}
        }
    }
}
foreach($n in 1..32){Add ($bubble.GetConstructors()[0].Invoke(@('balance','额度',"告警 $n",'!',$null,'',5000,[double]-1,$null,$true)))}
Add (EventCard 33)
if((Receive $now).Body -ne '告警 1'){throw 'ordinary notice evicted priority notice'}
$queue.GetMethod('Clear',$instance).Invoke($q,@())
foreach($n in 1..2){
    $im=$bubble.GetConstructors()[0].Invoke(@('im','聊天','好','!',$null,'',5000,[double]-1,$null,$false))
    if(!$accept.Invoke($q,@($im,[long]($now+$n)))){throw 'distinct chat messages merged after IM arbitration'}
}
'PASS priority queue saturation and distinct same-text IM events'
$win=[AI_Island.Views.IslandWindow]::new()
$type=$win.GetType()
$song=$music.GetConstructors()[0].Invoke(@('Spotify','测试曲目','测试歌手',$true,$true,$true,$true,$null))
function Song($item){$type.GetMethod('SetMusic',$instance).Invoke($win,@($item))}
function Cells{$win.FindName('AgentRail').Children | Where-Object Visibility -eq Visible | ForEach-Object Content}
Song $song
if(@(Cells).Count -ne 1 -or (Cells).Summary -ne '测试曲目'){throw 'Music capsule missing'}
$type.GetField('_working',$instance).SetValue($win,[Guid[]]@([Guid]::NewGuid()))
$type.GetMethod('RefreshFlow',$instance).Invoke($win,@())
if(@(Cells).Count -lt 2 -or (Cells).App -notcontains 'Codex' -or (Cells).App -notcontains '媒体'){throw 'Agent collision'}
Song $null
if(@(Cells).Count -ne 1 -or (Cells).App -ne 'Codex'){throw 'Stale music'}
$p=$popup.GetConstructors($instance)[0].Invoke(@((EventCard 0 'media' $song)))
try{
    if($p.ShowActivated -or $p.ShowInTaskbar -or $p.FindName('Track').Text -ne '测试曲目' -or !$p.FindName('Play').IsEnabled){throw 'Playback UI'}
    $popup.GetMethod('Bind',$instance).Invoke($p,@((EventCard 7)))
    if($p.FindName('NowPlaying').Visibility -ne 'Collapsed' -or $p.FindName('TxtBody').Text -ne '消息 7'){throw 'Message UI'}
    $popup.GetMethod('Animate',$instance).Invoke($p,@())
}finally{$p.Close()}
'PASS island: queue timing, repeats, overflow, expiry, 36 positions, music + agent split, playback controls, animation'
