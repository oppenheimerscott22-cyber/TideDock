param([string]$AppPath)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
$a=[Reflection.Assembly]::LoadFrom((Get-Item "$AppPath\TideDock.dll").FullName)
$fit=$a.GetType('TideDock.Services.WindowFit',$true).GetMethod('Fit',[Reflection.BindingFlags]'Static,NonPublic')
$t=$a.GetType('TideDock.Native.Win32+RECT',$true)
function Rect($left,$top,$right,$bottom){
    $r=[Activator]::CreateInstance($t)
    $r.Left=$left;$r.Top=$top;$r.Right=$right;$r.Bottom=$bottom
    return $r
}
$count=0
foreach($screen in @((Rect -1920 -240 0 840),(Rect 0 0 3840 2160),(Rect 3840 -720 5280 1840))){
    foreach($ratio in @(0.5,0.666666667,1.0,1.25,1.5,2.0)){
        foreach($r in @((Rect 300 200 1100 800),(Rect -300 -200 1300 1000),(Rect 1500 850 2300 1450))){
            $v=$fit.Invoke($null,@($r,(Rect 0 0 1920 1080),$screen,$ratio))
            $w=$v.Right-$v.Left;$h=$v.Bottom-$v.Top
            if($v.Left -lt $screen.Left -or $v.Right -gt $screen.Right -or $v.Top -lt $screen.Top -or $v.Bottom -gt $screen.Bottom -or $h -le 0 -or [Math]::Abs(3*$w-4*$h) -gt 4){throw 'bounds or aspect'}
            $expected=[Math]::Min([double](($r.Right-$r.Left)*$ratio),[Math]::Min([double]($screen.Right-$screen.Left),($screen.Bottom-$screen.Top)*4.0/3))
            if([Math]::Abs($w-$expected) -gt 1){throw 'DPI'}
            $count++
        }
    }
}
"PASS $count cases: mixed DPI, landscape, portrait, negative origin, partial offscreen, aspect ratio"
