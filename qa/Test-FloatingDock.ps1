#requires -Version 7.6
# pwsh -NoProfile -STA -File .\qa\Test-FloatingDock.ps1 [-Live]
# Read-only shell checks and private, never-shown Win32 test windows.
param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'),[switch]$Live)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$lib=[Reflection.Assembly]::LoadFrom((Join-Path $AppPath 'TideDock.dll'))
if($lib.GetType('TideDock.Native.BottomMargin')){throw 'Old full-row AppBar still present'}
$desk=$lib.GetType('TideDock.Native.Desk',$true)
$stat=[Reflection.BindingFlags]'Static,Public,NonPublic'
# Desktop placement: a cell may extend beyond the work area, but the icon
# and its actual label must be wholly visible and clear of the current dock.
$fits=$lib.GetType('TideDock.Native.DesktopIconView',$true).GetMethod('Fits',$stat)
$rect=$lib.GetType('TideDock.Native.Win32+RECT',$true)
$point=$lib.GetType('TideDock.Native.Win32+POINT',$true)
function Box($x,$y,$right,$bottom){
    $r=[Activator]::CreateInstance($rect)
    $r.Left=$x;$r.Top=$y;$r.Right=$right;$r.Bottom=$bottom
    $r
}
function CheckCell($want,$item,$side,$x,$y,$step){
    $p=[Activator]::CreateInstance($point);$p.X=$x;$p.Y=$y
    if($fits.Invoke($null,@($item,$side,$p,$step)) -ne $want){throw "Unexpected icon fit at $x,$y step $step"}
}
$left=Box 0 2496 232 2560
$right=Box 1208 2496 1440 2560
$item=Box 0 2381 75 2453
CheckCell $true $item $left 36 2501 99
CheckCell $true (Box 1350 2381 1425 2453) $right 1380 2559 99
CheckCell $false (Box 1200 2381 1275 2453) $right 1230 2501 99
CheckCell $false (Box 0 2381 75 2470) $left 36 2501 99
CheckCell $false (Box 0 2480 75 2552) $left 36 2501 99
CheckCell $false $item $left 145 2501 99
CheckCell $false $item $left 36 2495 99
CheckCell $false $item $left 36 2501 0
CheckCell $true (Box -1920 1890 -1808 1998) (Box -1920 2064 -1400 2160) -1880 2100 149
'PASS both sides, partial cells, long labels, unrelated drops, negative-origin screen'
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class DockProbe {
    [StructLayout(LayoutKind.Sequential)] public struct R {public int x,y,right,bottom;}
    [StructLayout(LayoutKind.Sequential)] struct Info {public int size;public R screen,work;public int flags;}
    [StructLayout(LayoutKind.Sequential)] struct Point {public int x,y;}
    delegate bool Each(nint h,nint p);
    [DllImport("user32")] static extern bool EnumWindows(Each cb,nint p);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint h,out uint pid);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetWindowTextW(nint h,StringBuilder s,int n);
    [DllImport("user32")] public static extern bool DestroyWindow(nint h);
    [DllImport("user32")] public static extern bool IsWindowVisible(nint h);
    [DllImport("user32")] static extern bool GetWindowRect(nint h,out R r);
    [DllImport("user32")] static extern nint WindowFromPoint(Point p);
    [DllImport("user32")] static extern bool GetMonitorInfoW(nint m,ref Info info);
    [DllImport("user32")] static extern nint MonitorFromWindow(nint h,uint flags);
    [DllImport("user32")] public static extern nint SetThreadDpiAwarenessContext(nint dpi);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern nint CreateWindowExW(
        uint ex,string cls,string name,uint style,int x,int y,int w,int h,nint parent,nint menu,nint module,nint arg);
    public static nint Make(nint monitor,bool framed) {
        var m=new Info{size=Marshal.SizeOf<Info>()};
        if(!GetMonitorInfoW(monitor,ref m))throw new Exception("monitor lost");
        var b=m.screen;
        // Both fill the monitor. Only the regular framed, maximized window
        // should keep the floating capsule visible.
        return CreateWindowExW(0x08000000,"STATIC","",framed?0x01CF0000u:0x80000000u,
            b.x,b.y,b.right-b.x,b.bottom-b.y,0,0,0,0);
    }
    static bool DockAt(int x,int y,uint dock){
        GetWindowThreadProcessId(WindowFromPoint(new Point{x=x,y=y}),out uint id);
        return id==dock;
    }
    public static void Check(uint dock) {
        int seen=0;string problem=null;
        EnumWindows((h,p)=>{
            GetWindowThreadProcessId(h,out uint pid);
            if(pid!=dock)return true;
            var label=new StringBuilder(120);GetWindowTextW(h,label,label.Capacity);
            if(label.ToString()=="TideDock.Reservation"){problem="AppBar HWND found";return false;}
            if(label.ToString()!="潮汐坞 · 独立任务栏" || !IsWindowVisible(h))return true;
            var info=new Info{size=Marshal.SizeOf<Info>()};
            if(!GetMonitorInfoW(MonitorFromWindow(h,0),ref info) || !GetWindowRect(h,out R box)){
                problem="no monitor or rect";return false;
            }
            seen++;
            int mid=(box.y+box.bottom)/2,left=box.x-info.screen.x,right=info.screen.right-box.right;
            int gap=info.screen.bottom-info.work.bottom;
            Console.WriteLine($"capsule={box.right-box.x}x{box.bottom-box.y}, free sides={left}/{right}px, bottom inset={gap}px");
            if(gap!=0)problem="physical bottom not reclaimed (check for another AppBar)";
            else if((left>5 && DockAt(box.x-4,mid,pid)) || (right>5 && DockAt(box.right+4,mid,pid)))problem="side still captured";
            else if(DockAt(box.x+2,box.y+2,pid) || DockAt(box.right-3,box.bottom-3,pid))problem="corner still captured";
            else if(!DockAt((box.x+box.right)/2,mid,pid))problem="capsule not hittable";
            return problem==null;
        },0);
        if(problem!=null)throw new Exception(problem);
        if(seen==0)throw new Exception("No visible bar; leave fullscreen to run -Live");
    }
}
'@
$old=[DockProbe]::SetThreadDpiAwarenessContext(-4)
try{
    foreach($d in $desk.GetMethod('List',$stat).Invoke($null,@())){
        foreach($framed in $true,$false){
            $h=[DockProbe]::Make($d.Monitor,$framed)
            if(!$h){throw 'Probe creation failed'}
            try{
                if([DockProbe]::IsWindowVisible($h)){throw 'Probe must be hidden'}
                if($desk.GetMethod('MaximizedDesktop',$stat).Invoke($null,@($h)) -ne $framed){throw 'Maximize classification'}
                if($d.Covered($h) -eq $framed){throw 'Fullscreen classification'}
            }finally{[void][DockProbe]::DestroyWindow($h)}
        }
    }
    'PASS maximized vs fullscreen, no reservation type'
    if($Live){
        $running=@(Get-Process TideDock|Where-Object Path -eq (Get-Item "$AppPath\TideDock.exe").FullName)
        if($running.Count -ne 1){throw 'Expected a single matching TideDock instance'}
        [DockProbe]::Check($running[0].Id)
        'PASS full height, hit inside, sides and transparent corners clear'
    }
}finally{[void][DockProbe]::SetThreadDpiAwarenessContext($old)}
