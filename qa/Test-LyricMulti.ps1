#requires -Version 7.6
# In-process WPF fixtures only. No media commands and no changes to real players.
param([string]$Dll=(Join-Path $PSScriptRoot '..\app\Island\AI-Island.dll'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
$lib=[Reflection.Assembly]::LoadFrom((Get-Item $Dll).FullName)
$flags=[Reflection.BindingFlags]'Static,Public,NonPublic'
$media=$lib.GetType('AI_Island.Services.IslandMedia',$true)
$prefer=$media.GetMethod('PreferLocal',$flags)
function Assert($ok,$why){if(!$ok){throw $why}}
foreach($video in 'QQLive','com.bilibili.bilibiliPC','douyin','msedge'){
    Assert ($prefer.Invoke($null,@($true,$true,$video,$true))) 'Music lost to video'
    Assert (!$prefer.Invoke($null,@($false,$true,$video,$true))) 'Disabled lyric feature stole the video'
    Assert (!$prefer.Invoke($null,@($true,$false,$video,$true))) 'Paused local player stole the video'
}
foreach($player in 'cloudmusic','QQMusic','KuGou','KwMusic'){
    Assert (!$prefer.Invoke($null,@($true,$true,$player,$true))) 'Music session displaced by local meter'
}
'PASS: playing music vs video, other music, disabled and paused policies'
# Compile an isolated copy of the lease code whose player predicate admits
# only this QA process. All geometry, properties, slot management and Win32
# calls are the actual implementation. The shipped DLL must reject this PID.
$src=Get-Content (Join-Path $PSScriptRoot '..\Island\Services\LyricLease.cs') -Raw
$start=$src.IndexOf('    static bool Player(')
$end=$src.IndexOf('    internal static bool Ours(',$start)
Assert ($start -gt 0 -and $end -gt $start) 'Fixture boundary'
$code=$src.Substring(0,$start)+'    static bool Player(nint h,uint pid)=>pid==Environment.ProcessId && GetWindowThreadProcessId(h,out uint real)!=0 && real==pid;'+$src.Substring($end)
$code=$code.Replace('TideLyrics','QaLyrics').Replace('AI_Island.Services','QaLyrics.Services').Replace('TideDesktop.Lyrics.','QA.Lyrics.')
$t=@(Add-Type -TypeDefinition $code -PassThru)|Where-Object Name -eq LyricLease
function Call($op,[object[]]$parameters){$t.GetMethod($op,$flags).Invoke($null,$parameters)}
$windows=@();$ids=@();$proc=[uint32]$pid
try{
    foreach($i in 0..3){
        $w=[Windows.Window]::new()
        $w.WindowStyle='None';$w.ResizeMode='NoResize';$w.ShowActivated=$false
        $w.ShowInTaskbar=$false;$w.Opacity=0;$w.IsHitTestVisible=$false
        $w.Left=60+$i*23;$w.Top=160+$i*26;$w.Width=500;$w.Height=70
        $w.Title='Desktop Lyrics';$windows+=$w;$w.Show();$w.UpdateLayout()
        $h=[Windows.Interop.WindowInteropHelper]::new($w).Handle;$ids+=$h
        Assert (!$lib.GetType('TideLyrics.LyricLease').GetMethod('Take',$flags).Invoke($null,@($h,$proc))) 'Production admitted unsupported app'
        Assert (Call Take @($h,$proc)) "lease $i"
        foreach($id in $ids){Assert (Call Held @([intptr]$id)) 'Previous player restored early'}
    }
    $homes=@(foreach($id in $ids){Call GetPropW @([intptr]$id,'QA.Lyrics.Origin.v2')})
    Assert (@($homes|Sort-Object -Unique).Count -eq 4) 'Shared origin'
    Call Detach @()
    foreach($id in $ids){Assert (Call Held @([intptr]$id)) 'Changing selection exposed lyrics'}
    $windows[1].Top=120
    Assert (!(Call Held @([intptr]$ids[1]))) 'Fixture did not move'
    Assert (Call Hold @([intptr]$ids[1],$proc)) 'Repair failed'
    Assert ((Call GetPropW @([intptr]$ids[1],'QA.Lyrics.Origin.v2')) -eq $homes[1]) 'Repair replaced home'
    $windows[0].Close();Call Forget @([intptr]$ids[0])
    foreach($i in 1..3){Assert (Call Held @([intptr]$ids[$i])) 'Closing one exposed another'}
    Call Release @($false)
    foreach($i in 1..3){
        Assert (!(Call Ours @([intptr]$ids[$i]))) 'Ownership leaked after shutdown'
        $origin=Call ReadPoint @([intptr]$homes[$i])
        $rect=@([intptr]$ids[$i],$null)
        Assert ($t.GetMethod('GetWindowRect',$flags).Invoke($null,$rect) -and $rect[1].Left -eq $origin.Item1 -and $rect[1].Top -eq $origin.Item2) 'Wrong restore coordinates'
    }
    'PASS: four hidden QA strips, independent homes, switch, repair, single close, restore all; production PID rejection'
}finally{
    Call Release @($false)
    foreach($win in $windows){if($win.IsVisible){$win.Close()}}
}
