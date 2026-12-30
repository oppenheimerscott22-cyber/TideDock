#requires -Version 7.6
param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'))
# Read-only layout, model-signal and hit-testing calculations; no changes to Explorer.
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,UIAutomationTypes,UIAutomationClient
$root=$PSScriptRoot
$a=[Reflection.Assembly]::LoadFrom((Join-Path $AppPath 'TideDock.dll'))
$flags=[Reflection.BindingFlags]'NonPublic,Public,Static'
$preview=$a.GetType('TideDock.Views.DockPreview',$true).GetMethod('Layout',$flags)
$fit=$a.GetType('TideDock.Views.TideBar',$true).GetMethod('Fit',$flags)
$edge=$a.GetType('TideDock.Views.TideBar',$true).GetMethod('LensAt',$flags)
$map=$a.GetType('TideDock.Services.DockLayout',$true)
$script:tests=0
function Check([bool]$v,[string]$note){
    if(!$v){throw "Failed: $note"}
    $script:tests++
}
foreach($width in 640,1080,1440,1920,2560,3840){
 foreach($dpi in 96,120,144,192,288){
    $s=[double]$dpi/96
    foreach($count in 2,5,12,25,40,80){
        $zone=[math]::Clamp([double](.35*$width/$s),72.0,284.0)
        $v=$fit.Invoke($null,@([double]($width/$s),[double]$zone,[int]$count))
        Check ($v.Item4*$s -le $width+.001 -and $v.Item3 -le 32 -and $v.Item3 -ge 24 -and $v.Item1 -le $count) 'overflow width'
        if($width/$s-48-$zone -ge 55*($count+1)){Check ($v.Item2 -eq 55 -and $v.Item3 -eq 32) 'expand before shrinking'}
        if($v.Item3 -lt 32){Check ([Math]::Abs($v.Item4+16-$width/$s) -lt .01) 'only shrink when full'}
        foreach($left in @(-$width,0)){
            foreach($center in @(($left+5),($left+[int]($width/2)),($left+$width-4))){
                $p=$preview.Invoke($null,@([int]$count,[int]$center,[int]1200,[int]$left,[int]($left+$width),[int]0,$s))
                Check ($p.X -ge $left -and $p.X+$p.Total -le $left+$width -and $p.Y -ge 0 -and $p.Count -le $count) 'preview outside monitor'
            }
        }
    }
 }
}
foreach($d in 0..115){
 $u=$edge.Invoke($null,@([double]$d,1.0));$v=$edge.Invoke($null,@([double](-$d),1.0))
 Check ($u.Item1 -eq $v.Item1 -and $u.Item1 -le 1.2 -and $u.Item2 -eq -$v.Item2 -and $u.Item3 -eq $v.Item3) 'focus symmetry'
}
$progress=$map.GetMethod('Progress',$flags)
foreach($row in @(@('下载 15.5%',0.155),@('Downloading 45%',0.45),@('正在复制 100%',1.0),@('下载 201%',$null),@('CPU 88%',$null),@('无进度',$null))){
    $result=$progress.Invoke($null,@([string]$row[0],$false))
    Check ($result -eq $row[1]) 'invalid progress'
}
foreach($app in @(@('OpenAI.Codex_123!App','codex'),@('WorkBuddyAI-app','workbuddyai'),@('WorkBuddy','workbuddy'),@('Antigravity','antigravity'),@('微信','wechat'),@('Claude Code','claude'),@('WindowsTerminal','terminal'))){
 Check ($map.GetMethod('Canon',$flags).Invoke($null,@([string]$app[0])) -eq $app[1]) 'app binding'
}
"PASS $script:tests checks"
