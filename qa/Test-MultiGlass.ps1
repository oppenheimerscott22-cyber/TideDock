# Interactive Windows test. Only pass the two disposable test windows to the renderer.
param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'),[switch]$Live)
if(!$Live){'SKIP: supply -Live in an interactive desktop';return}
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,WindowsBase
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class GlassTestWindows {
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]public static extern IntPtr FindWindowW(IntPtr cls,string title);
 [DllImport("user32.dll")]public static extern uint GetWindowThreadProcessId(IntPtr h,out int id);
 [DllImport("user32.dll")]public static extern bool IsWindowVisible(IntPtr h);
 [DllImport("user32.dll")]public static extern bool IsIconic(IntPtr h);
 [DllImport("user32.dll")]public static extern IntPtr GetWindow(IntPtr h,int cmd);
 [DllImport("user32.dll")]public static extern IntPtr GetWindowLongPtrW(IntPtr h,int cmd);
 [DllImport("dwmapi.dll")]static extern int DwmGetWindowAttribute(IntPtr h,int k,out int v,int cb);
 [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(IntPtr h,int k,ref int v,int cb);
 public static bool UseDarkFrame(IntPtr h){int v=1;return DwmSetWindowAttribute(h,20,ref v,4)==0;}
 public static int Value(IntPtr h){int v;return DwmGetWindowAttribute(h,38,out v,4)==0?v:-1;}
 public static IntPtr Find(string title,int pid){
   int id;
   var h=FindWindowW(IntPtr.Zero,title);
   return h!=IntPtr.Zero && GetWindowThreadProcessId(h,out id)!=0 && id==pid?h:IntPtr.Zero;
 }
}
'@
$lib=[Reflection.Assembly]::LoadFrom((Join-Path $AppPath 'TideDock.dll'))
$type=$lib.GetType('TideDock.Native.AppFrost',$true)
$f=[Activator]::CreateInstance($type,$true)
$sync=$type.GetMethod('Reconcile',[Reflection.BindingFlags]'NonPublic,Instance')
$key='TideDock-GPU-'+[Guid]::NewGuid().ToString('N')
$body=@'
Add-Type -AssemblyName System.Windows.Forms
# The initial SW_HIDE of the child can consume the first Form.Show().
$startup=[Windows.Forms.Form]::new();$startup.ShowInTaskbar=$false;$startup.Opacity=0;$startup.Show();$startup.Dispose()
$forms=foreach($i in 1,2){
    $form=[Windows.Forms.Form]::new();$form.Text='KEY'+$i
    $form.StartPosition='Manual';$form.SetBounds(40+400*($i-1),120,380,280);$form.Show();$form
}
foreach($form in $forms){$form.Hide();$form.Show();$form.Refresh()}
$timer=[Diagnostics.Stopwatch]::StartNew()
while($timer.ElapsedMilliseconds -lt 6000){[Windows.Forms.Application]::DoEvents();[Threading.Thread]::Sleep(15)}
foreach($form in $forms){$form.Dispose()}
'@
$child=Start-Process (Get-Process -Id $PID).Path -WindowStyle Hidden -PassThru -ArgumentList '-NoProfile','-STA','-EncodedCommand',([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($body.Replace('KEY',$key))))
try {
    for($i=0;$i -lt 40;$i++){
        Start-Sleep -Milliseconds 90
        [IntPtr[]]$ids=foreach($j in 1,2){[GlassTestWindows]::Find($key+$j,$child.Id)}
        if($ids -notcontains [IntPtr]::Zero){break}
    }
    if($ids -contains [IntPtr]::Zero){throw 'No visible test forms'}
    function Read-Glass {($ids|ForEach-Object{[GlassTestWindows]::Value($_)}) -join ','}
    Start-Sleep -Milliseconds 450
    $prior=Read-Glass
    if($prior -notmatch '^[024],[024]$'){throw "No baseline: $prior"}
    $f.SetPolicy($true,[string[]]@(),[string[]]@())
    $null=$sync.Invoke($f,(,$ids))
    $on=Read-Glass
    if($on -ne '3,3'){
        $flags=[Reflection.BindingFlags]'Static,NonPublic'
        foreach($id in $ids){
            $params=[object[]]@($id,$null)
            $ok=$type.GetMethod('Bounds',$flags).Invoke($null,$params)
            $path=$type.GetMethod('Identify',$flags).Invoke($null,@($id))
            "window=$id bounds=$ok identified=$([bool]$path)"
            "visible=$([GlassTestWindows]::IsWindowVisible($id)) iconic=$([GlassTestWindows]::IsIconic($id)) owner=$([GlassTestWindows]::GetWindow($id,4)) ex=$([GlassTestWindows]::GetWindowLongPtrW($id,-20))"
        }
    }
    $null=$sync.Invoke($f,(,[IntPtr[]]@($ids[1])))
    $one=Read-Glass
    $f.SetPolicy($true,[string[]]@(),[string[]]@('pwsh.exe'))
    $null=$sync.Invoke($f,(,$ids))
    $off=Read-Glass
    "initial=$prior both=$on second=$one excluded=$off"
    if($on -ne '3,3' -or $one -ne ($prior.Split(',')[0]+',3') -or $off -ne $prior){throw 'Lease restoration mismatch'}
    $binding=[Reflection.BindingFlags]'NonPublic,Instance'
    $style=$type.GetProperty('LiquidGlass',$binding)
    $style.SetValue($f,$false)
    $f.SetPolicy($true,[string[]]@(),[string[]]@())
    $dark=[GlassTestWindows]::UseDarkFrame($ids[0])
    $null=$sync.Invoke($f,(,$ids))
    $count=$type.GetProperty('Count',$binding).GetValue($f)
    $accent=$type.GetProperty('ClassicCount',$binding).GetValue($f)
    if($count -ne 2){throw 'Classic fallback missing'}
    $style.SetValue($f,$true)
    $owned=$lib.GetType('TideDock.Native.ClassicAcrylic').GetMethod('Owned',[Reflection.BindingFlags]'NonPublic,Static')
    foreach($id in $ids){if($owned.Invoke($null,@($id))){throw 'Accent not restored'}}
    if((Read-Glass) -ne $prior){throw 'Backdrop not restored on switch'}
    "PASS dark=$dark accent=$accent system=$($count-$accent) restored=$(Read-Glass)"
}finally{$f.Dispose();$child.Dispose()}
