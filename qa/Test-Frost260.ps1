param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,WindowsBase
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class FrostQA{
 [DllImport("dwmapi.dll")]static extern int DwmGetWindowAttribute(IntPtr h,int key,out int value,int sz);
 [DllImport("user32.dll")]public static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")]public static extern bool SetForegroundWindow(IntPtr h);
 [DllImport("user32.dll")]public static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]public static extern IntPtr FindWindowW(IntPtr cls,string title);
 public static IntPtr Target(int expected){
  int pid;var h=FindWindowW(IntPtr.Zero,"潮汐坞 · 独立背景检测");
  return h!=IntPtr.Zero && GetWindowThreadProcessId(h,out pid)!=0 && pid==expected?h:IntPtr.Zero;
 }
 [DllImport("user32.dll")]public static extern bool PostMessageW(IntPtr h,int m,IntPtr w,IntPtr l);
 public static int Value(IntPtr h){int v;return DwmGetWindowAttribute(h,38,out v,4)==0?v:-1;}
}
'@
$a=[Reflection.Assembly]::LoadFrom((Join-Path $AppPath 'TideDock.dll'))
$t=$a.GetType("TideDock.Native.AppFrost")
$lease=[Activator]::CreateInstance($t,$true)
$body='Add-Type -AssemblyName System.Windows.Forms;$f=[Windows.Forms.Form]::new();$f.Text="潮汐坞 · 独立背景检测";$f.StartPosition="CenterScreen";$f.Show();$f.Hide();$f.Show();$f.Activate();$w=[Diagnostics.Stopwatch]::StartNew();while($f.Visible -and $w.ElapsedMilliseconds -lt 7500){[Windows.Forms.Application]::DoEvents();[Threading.Thread]::Sleep(8)};$f.Dispose()'
$child=Start-Process -FilePath (Get-Process -Id $pid).Path -ArgumentList '-NoProfile','-STA','-EncodedCommand',([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($body))) -WindowStyle Hidden -PassThru
try{
 for($j=0;$j -lt 45;$j++){
  Start-Sleep -Milliseconds 90;$child.Refresh()
  $h=[FrostQA]::Target($child.Id);if($j -eq 12 -and $h -ne 0){[void][FrostQA]::SetForegroundWindow($h)};if($h -ne 0 -and [FrostQA]::GetForegroundWindow() -eq $h){break}
 }
 if($j -ge 45){throw "no active test window, h=$h proc=$($child.Id)"}

 Start-Sleep -Milliseconds 340
 $old=[FrostQA]::Value($h)
 $lease.Tick($h,[long]100)
 if([FrostQA]::Value($h) -ne $old){throw 'unexpected change'}
 $lease.Configure([string[]]@($child.Path))
 $lease.Tick($h,[long]500)
 $on=[FrostQA]::Value($h)
 $lease.Tick([IntPtr]::Zero,[long]700)
 $after=[FrostQA]::Value($h)
 "DWM test: initial=$old active=$on restored=$after"
 if($on -ne 3 -or $old -ne $after){throw 'material test'}
}finally{$lease.Dispose();if(!$child.HasExited){if([FrostQA]::Target($child.Id) -ne 0){[void][FrostQA]::PostMessageW([FrostQA]::Target($child.Id),16,0,0)}};$child.Dispose()}
