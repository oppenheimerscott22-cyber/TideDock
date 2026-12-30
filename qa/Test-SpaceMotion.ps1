param([Parameter(Mandatory)][string]$AppPath,[switch]$RequireCompositor,[switch]$Gestures)
# Isolated animation probe. Uses no OS mouse injection or personal paths.
$ErrorActionPreference='Stop'
Add-Type -TypeDefinition @'
using System;
using System.Reflection;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Diagnostics;
public sealed class SpaceTiming {
    [DllImport("dwmapi")] static extern int DwmFlush();
    public System.Threading.Tasks.Task<double> Probe()=>System.Threading.Tasks.Task.Run(()=>{
        if(DwmFlush()!=0)return 0d;
        var watch=Stopwatch.StartNew();int n=0;
        while(watch.ElapsedMilliseconds<2400&&DwmFlush()==0)if(++n>2000)return 0d;
        return n*1000/watch.Elapsed.TotalMilliseconds;
    });
    [DllImport("user32")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr mode);
    [DllImport("user32")] public static extern bool GetWindowRect(IntPtr h,[Out] int[] bounds);
    public Stopwatch Clock=new Stopwatch();
    public List<double> Times=new List<double>();
    public Action<bool,int> Scroll;
    public Action End;
    public int Sign=-1;
    public int Steps=0;
    double next;
    public void Tick(object sender,EventArgs e){
        double now=Clock.Elapsed.TotalMilliseconds;
        if(now>500)Times.Add(now);
        if(now>=3000){End();return;}
        if(now<next)return;
        Scroll(false,Sign*120);Steps++;
        next=now+185;
    }
}
'@
$old=[SpaceTiming]::SetThreadDpiAwarenessContext(-4)
Add-Type -AssemblyName WindowsBase,PresentationFramework,PresentationCore,System.Windows.Forms
[Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
$asm=[Reflection.Assembly]::LoadFrom((Join-Path $AppPath 'TideDock.dll'))
$flags=[Reflection.BindingFlags]'Public,NonPublic,Instance'
$fixture=Join-Path ([IO.Path]::GetTempPath()) ('TideMotion-'+[guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $fixture
$owner=$null
function Pump([int]$ms){
    $frame=[Windows.Threading.DispatcherFrame]::new()
    $timer=[Windows.Threading.DispatcherTimer]::new()
    $timer.Interval=[TimeSpan]::FromMilliseconds($ms)
    $timer.add_Tick({$frame.Continue=$false})
    $timer.Start()
    try{[Windows.Threading.Dispatcher]::PushFrame($frame)}finally{$timer.Stop()}
}
try{
    $type=$asm.GetType('TideDock.Space.SpaceHost',$true)
    $layout=$asm.GetType('TideDock.Space.SpaceLayout',$true)
    $storage=$asm.GetType('TideDock.Space.SpaceStore',$true)
    $model=[Activator]::CreateInstance($layout)
    $model.Follow=$false
    $look=$asm.GetType('TideDock.Space.SpaceFinish',$true)
    $model.Finish=$look.GetConstructors()[0].Invoke(@(.8,.60))
    foreach($name in '工作','学习','图片','文档','视频','音乐','下载','工具'){
        $null=$model.Add('File',$name,$fixture)
    }
    $store=$storage.GetConstructors()[0].Invoke(@([string]$fixture))
    $store.Save($model)
    $ctor=$type.GetConstructors()[0]
    $nowType=$ctor.GetParameters()[1].ParameterType
    $snapshot=[Activator]::CreateInstance($nowType.GetGenericArguments()[0])
    $now=[Management.Automation.LanguagePrimitives]::ConvertTo([scriptblock]{return $snapshot},$nowType)
    $owner=$ctor.Invoke(@([string]$fixture,$now,[Action[string]]{},[Action[bool]]{},[Action[string]]{}))
    $null=$type.GetMethod('ShowRing',$flags).Invoke($owner,$null)
    Pump 750
    $ring=$type.GetField('Ring',$flags).GetValue($owner)
    if(!$ring.IsVisible){throw 'Missing orbit'}
    $rt=$ring.GetType()
    $handle=[Windows.Interop.WindowInteropHelper]::new($ring).Handle
    $r=[int[]]::new(4)
    if(![SpaceTiming]::GetWindowRect($handle,$r)){throw 'Missing HWND'}
    $width=$r[2]-$r[0];$height=$r[3]-$r[1]
    $dia=$rt.GetProperty('Diameter',$flags).GetValue($ring)
    if([math]::Abs($width*2-$dia) -gt 12 -or [math]::Abs($height-$dia) -gt 12){throw "Wrong half-ring geometry $width x $height for $dia"}
    $first=$rt.GetProperty('FirstFolder',$flags).GetValue($ring)
    $p=[SpaceTiming]::new()
    $p.Scroll=$rt.GetMethod('Scroll',$flags).CreateDelegate([Action[bool,int]],$ring)
    $frame=[Windows.Threading.DispatcherFrame]::new()
    $p.End=[Action]{$frame.Continue=$false}
    $handler=[EventHandler]$p.Tick
    $safety=[Windows.Threading.DispatcherTimer]::new()
    $safety.Interval=[TimeSpan]::FromSeconds(6)
    $safety.add_Tick({$frame.Continue=$false})
    $probe=$p.Probe()
    $p.Clock.Start()
    [Windows.Media.CompositionTarget]::add_Rendering($handler)
    try{
        $safety.Start()
        [Windows.Threading.Dispatcher]::PushFrame($frame)
    }finally{
        $safety.Stop()
        [Windows.Media.CompositionTarget]::remove_Rendering($handler)
    }
    Pump 390
    if($p.Steps -lt 6 -or $rt.GetProperty('FirstFolder',$flags).GetValue($ring) -ne (($first+$p.Steps)%8)){throw 'Not all gestures applied'}
    if($rt.GetField('animating',$flags).GetValue($ring)){throw 'Animation did not retire'}
    $ts=$p.Times
    if($ts.Count -lt 3){throw 'No timing data'}
    $hz=[math]::Round(1000*($ts.Count-1)/($ts[-1]-$ts[0]),1)
    $gaps=for($i=1;$i -lt $ts.Count;$i++){$ts[$i]-$ts[$i-1]}
    $p95=[math]::Round(($gaps|Sort-Object)[[math]::Floor(.95*($gaps.Count-1))],1)
    "PASS (WPF render callbacks, not presented frames): $width x $height px, ring $dia px; $($p.Steps) scroll steps; $hz callbacks/s, p95 $p95 ms; idle after gesture"
    $turns=$rt.GetProperty('CompositorTurns',$flags).GetValue($ring)
    $hr=$rt.GetProperty('CompositorError',$flags).GetValue($ring)
    "Native turns: $turns / $($p.Steps) (HRESULT $hr); DWM flush cadence: $([math]::Round($probe.Result,1)) Hz (not measured FPS)"
    if($RequireCompositor -and $turns -ne $p.Steps){throw "WPF fallback hr=$hr"}
    if($Gestures){
        function Field([string]$key){$rt.GetField($key,$flags).GetValue($ring)}
        function Prop([string]$key){$rt.GetProperty($key,$flags).GetValue($ring)}
        function Act([string]$key,[object[]]$a){$rt.GetMethod($key,$flags).Invoke($ring,$a)}
        function Check($value,[string]$text){if(!$value){throw $text}}
        $d=Field 'display'
        $mx=[int](($d.X+$d.Right)/2);$my=[int](($d.Top+$d.Bottom)/2)
        $pull=$d.Px(16)
        foreach($side in 'Left','Top','Right','Bottom'){
            $x=$mx;$y=$my;$dx=0;$dy=0
            switch($side){
                Left{$x=$d.X;$dx=1}
                Top{$y=$d.Top;$dy=1}
                Right{$x=$d.Right-1;$dx=-1}
                Bottom{$y=$d.Bottom-1;$dy=-1}
            }
            Act 'Place' @($d,$x,$y,$false);Pump 285
            Check ((Prop 'Attached') -eq $side) "snap $side"
            $ax=$x+34*$dx;$ay=$y+34*$dy
            # Start on the + region. Lost or captured input uses the same screen coordinates.
            Act 'BeginGrab' @($ax,$ay,-1,$true,$true)
            Act 'TrackGrab' @(($ax+5*$dx),($ay+5*$dy));Pump 25
            Check ((Prop 'Attached') -eq $side) "hysteresis $side at $x,$y => $(Prop 'Attached') on $(Field 'display') ($d); pressed $(Field 'pressedX'),$(Field 'pressedY')"
            $bx=$ax+$pull*$dx;$by=$ay+$pull*$dy
            Act 'TrackGrab' @($bx,$by);Pump 40
            Check ((Prop 'Attached') -eq 'Free') "short pull $side"
            Check ((Field 'centerX') -eq ($x+$pull*$dx) -and (Field 'centerY') -eq ($y+$pull*$dy)) "grab displaced $side"
            Check ((Prop 'Diameter') -eq $dia) "shrank while pulling from $side"
            Check ((Field 'disc').GetType().GetProperty('Handle',$flags).GetValue((Field 'disc')) -ne 0) 'missing backdrop during drag'
            Act 'Hover' @(1);Act 'Unfold' @(2);Act 'Scroll' @($false,-120);Pump 245
            Check ((Prop 'Moving') -and !(Prop 'OpenFolder') -and (Field 'next') -eq -1 -and !(Field 'sectors').IsHitTestVisible) "drag interrupted $side"
            Act 'FinishGrab' @($bx,$by,$true)
            Check ((Field 'landing') -and $null -eq $type.GetField('Hub',$flags).GetValue($owner)) "plus or landing $side"
            Pump 280
            Act 'Hover' @(2);Pump 100
            Check (!(Prop 'Moving') -and !(Prop 'OpenFolder') -and (Field 'next') -eq -1 -and (Field 'sectors').IsHitTestVisible) "post-release hover $side"
            Check ((Prop 'Attached') -eq 'Free' -and $null -eq (Field 'stage').Clip) "retire clip $side"
            Act 'ResumeHover' @(($bx+20),$by);Act 'Hover' @(2)
            Check ((Field 'highlighted') -eq 2) "highlight $side"
            Act 'Unfold' @(2);Pump 245
            Check ((Prop 'OpenFolder') -and (Prop 'GlassReady') -and (Field 'fan').Opacity -eq 1) "fan entrance $side"
            Act 'Withdraw' $null;Pump 32
            Check ((Field 'withdrawing') -and (Prop 'OpenFolder')) "exit interrupted $side"
            Act 'ReviveFan' $null;Pump 140
            Check (!(Field 'withdrawing') -and (Prop 'OpenFolder')) "return to fan $side"
            Act 'Withdraw' $null;Pump 180
            Check (!(Prop 'OpenFolder') -and !(Field 'fadeOut').IsEnabled) "exit timer $side"
        }
        Act 'Place' @($d,$mx,$my,$false);Pump 250
        Act 'BeginGrab' @($mx,$my,-1,$false,$true)
        Act 'TrackGrab' @(($mx+130),$my);Act 'CancelGrab' $null;Pump 125
        Check (!(Prop 'Moving') -and (Field 'centerX') -eq $mx -and !(Field 'queued') -and !(Field 'releaseWatch').IsEnabled) 'cancel'
        "PASS: 4 sides, $pull px pull-out, same diameter, + grab, drag lock, delayed re-arm, landing, hover, reverse fan and cancel"
        $entry=$asm.GetType('TideDock.Space.SpaceEntry',$true).GetConstructors()[0]
        $style=$asm.GetType('TideDock.Space.SpaceLook',$true)
        $model=$type.GetProperty('Model',$flags).GetValue($owner)
        $default=$model.Look
        foreach($capacity in 8,10,12,14){
            $draft=[Activator]::CreateInstance($style)
            $draft.ItemsPerFan=$capacity
            $draft.IconSize=switch($capacity){8{18} 10{26} 12{32} 14{36}}
            $draft.TextScale=120
            $model.Look=$draft
            Act 'Unfold' @(0);Pump 235
            $list=$rt.GetField('rows',$flags).GetValue($ring)
            $list.Clear()
            foreach($i in 1..17){
                $list.Add($entry.Invoke(@([string]$fixture,"应用程序$i.lnk",$false,$false,'应用',[int]$i)))
            }
            Act 'PaintFiles' $null;Pump 70
            $cells=(Field 'contents').Children
            Check ($cells.Count -eq $capacity+4) "wrong cell count $capacity"
            $control=$cells[0].Child.Children[0]
            Check ($control.Height -eq $draft.IconSize) "icon height $capacity"
            $boxes=@()
            foreach($cell in $cells){
                $box=[Windows.Rect]::new([Windows.Controls.Canvas]::GetLeft($cell),[Windows.Controls.Canvas]::GetTop($cell),$cell.Width,$cell.Height)
                foreach($other in $boxes){Check (!$box.IntersectsWith($other)) "overlap in $capacity slots"}
                $boxes+=$box
            }
            Act 'Scroll' @($true,-120)
            Check ((Prop 'FilePage') -eq 1 -and $cells.Count -eq 4+[Math]::Min($capacity,17-$capacity)) "page 2 at $capacity"
            Act 'Fold' $null
        }
        $model.Look=$default
        'PASS: 8/10/12/14 icons per page, 18/26/32/36 icon sizes, 120% text, paging and hit areas'
    }
}finally{
    if($owner){$owner.Dispose();Pump 80}
    [void][SpaceTiming]::SetThreadDpiAwarenessContext($old)
    $base=[IO.Path]::GetFullPath($fixture)
    if([IO.Path]::GetDirectoryName($base) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
        [IO.Path]::GetFileName($base) -match '^TideMotion-[a-f0-9]{32}$' -and !(Get-Item -LiteralPath $base).LinkType){
        $data=Join-Path $base 'TideSpace'
        if((Test-Path -LiteralPath $data) -and !(Get-Item -LiteralPath $data).LinkType){
            foreach($leaf in 'workspace.json','workspace.json.bak'){
                $file=Join-Path $data $leaf
                if(Test-Path -LiteralPath $file){Remove-Item -LiteralPath $file}
            }
            [IO.Directory]::Delete($data)
        }
        [IO.Directory]::Delete($base)
    }
}
