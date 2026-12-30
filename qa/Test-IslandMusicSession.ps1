# Optional Windows integration test: publishes a short-lived test SMTC session only.
# No media file, sound, commands to other players, or changes to system preferences.
param([string]$Dll=(Join-Path $PSScriptRoot '..\app\Island\AI-Island.dll'))
$ErrorActionPreference='Stop'
if([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA'){throw 'Use pwsh -STA'}
$root=Split-Path (Get-Item $Dll).FullName
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
foreach($dep in 'WinRT.Runtime.dll','Microsoft.Windows.SDK.NET.dll'){[void][Reflection.Assembly]::LoadFrom((Join-Path $root $dep))}
$assembly=[Reflection.Assembly]::LoadFrom((Get-Item $Dll).FullName)
$media=$assembly.GetType('AI_Island.Services.IslandMedia',$true)
$setup=$media.GetMethod('Configure',[Reflection.BindingFlags]'NonPublic,Static')
$op=[Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager]::RequestAsync()
for($i=0;$i -lt 40 -and $op.Status -eq 'Started';$i++){Start-Sleep -Milliseconds 100}
$manager=$op.GetResults()
if($manager.GetSessions().Count -ne 0){'SKIP: an actual media session is open';return}
$app=[Windows.Application]::new()
$context=[Windows.Threading.DispatcherSynchronizationContext]::new($app.Dispatcher)
[Threading.SynchronizationContext]::SetSynchronizationContext($context)
$win=[AI_Island.Views.IslandWindow]::new()
$field=$win.GetType().GetField('_song',[Reflection.BindingFlags]'NonPublic,Instance')
function Tick{
    $frame=[Windows.Threading.DispatcherFrame]::new()
    $wait=[Windows.Threading.DispatcherTimer]::new()
    $wait.Interval=[TimeSpan]::FromMilliseconds(40)
    $wait.Add_Tick({$wait.Stop();$frame.Continue=$false})
    $wait.Start()
    [Windows.Threading.Dispatcher]::PushFrame($frame)
}
function CheckState($title,$playing,[int]$waitMs){
    $start=[Environment]::TickCount64
    do{
        Tick
        $item=$field.GetValue($win)
        $elapsed=[Environment]::TickCount64-$start
        if((!$title -and !$item) -or ($item -and $item.Title -eq $title -and $item.Playing -eq $playing)){
            "PASS $title playing=$playing after $elapsed ms"
            return
        }
    }while($elapsed -lt $waitMs)
    throw "No state transition: $title playing=$playing. Sessions: $($manager.GetSessions().Count)"
}
$player=[Windows.Media.Playback.MediaPlayer]::new()
try{
    $player.CommandManager.IsEnabled=$false
    $session=$player.SystemMediaTransportControls
    $session.IsPlayEnabled=$true
    $session.IsPauseEnabled=$true
    $session.IsEnabled=$true
    $updater=$session.DisplayUpdater
    $updater.Type='Music'
    $updater.MusicProperties.Artist='潮汐桌面'
    $updater.MusicProperties.Title='无声联动测试'
    $updater.Update()
    $session.PlaybackStatus='Playing'
    $setup.Invoke($null,@($true))
    CheckState '无声联动测试' $true 5500
    $updater.MusicProperties.Title='切歌测试'
    $updater.Update()
    CheckState '切歌测试' $true 4000
    $session.PlaybackStatus='Paused'
    CheckState '切歌测试' $false 3000
    # A paused player retains its capsule; only closing the session should remove it.
    $until=[Environment]::TickCount64+4300
    do {
        Tick
        $paused=$field.GetValue($win)
        if(!$paused -or $paused.Playing -or $paused.Title -ne '切歌测试'){throw 'Paused capsule lost or replaced'}
    } while([Environment]::TickCount64 -lt $until)
    'PASS paused session retained for 4300 ms'
    $session.PlaybackStatus='Playing'
    CheckState '切歌测试' $true 4000
    $session.PlaybackStatus='Closed'
    $session.IsEnabled=$false
    CheckState '' $false 4500
}finally{
    $player.Dispose()
    $setup.Invoke($null,@($false))
    $win.Close()
    $app.Shutdown()
}
