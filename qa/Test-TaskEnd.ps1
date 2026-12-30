param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'),[string]$FixturePath)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,System.Windows.Forms
if($FixturePath){
    $w=[Windows.Window]::new()
    $w.ShowActivated=$false;$w.ShowInTaskbar=$false
    $w.Left=-15000;$w.Top=-15000;$w.Width=150;$w.Height=80
    $w.Show()
    $h=[Windows.Interop.WindowInteropHelper]::new($w).Handle
    [IO.File]::WriteAllText($FixturePath,$h.ToString())
    [Threading.Thread]::Sleep(30000)
    exit
}
$t=[Reflection.Assembly]::LoadFrom((Resolve-Path "$AppPath\TideDock.dll").Path).GetType('TideDock.Views.TaskEndTarget',$true)
$capture=$t.GetMethod('Capture',[Reflection.BindingFlags]'Static,NonPublic')
$end=$t.GetMethod('End',[Reflection.BindingFlags]'Instance,NonPublic')
$tmp=Join-Path $env:TEMP ([guid]::NewGuid().ToString()+'.hwnd')
$child=Start-Process "$PSHOME\pwsh.exe" -ArgumentList ('-NoProfile -STA -File "{0}" -FixturePath "{1}"' -f $PSCommandPath,$tmp) -WindowStyle Hidden -PassThru
try{
    for($i=0;$i -lt 100 -and !(Test-Path $tmp);$i++){Start-Sleep -Milliseconds 100}
    $h=[IntPtr][long](Get-Content $tmp)
    $target=$capture.Invoke($null,@($h))
    if(!$target -or $target.Pid -ne $child.Id -or $child.HasExited){throw 'Fixture mismatch'}
    $stale=[Activator]::CreateInstance($t,@($h,$child.Id,[long]0,$target.Name))
    if($end.Invoke($stale,$null) -or $child.HasExited){throw 'Stale identity accepted'}
    Start-Sleep -Seconds 6
    $menu=[Windows.Forms.ContextMenuStrip]::new()
    $t.GetMethod('AddActions',[Reflection.BindingFlags]'Static,NonPublic').Invoke($null,@($menu,[IntPtr[]]@($h,$h)))
    if($menu.Items.Count -ne 1 -or $menu.Items[0].Text -notlike '强制结束任务*'){throw 'Menu mismatch'}
    $menu.Items[0].Text
    if($child.HasExited -or !$end.Invoke($target,$null) -or !$child.WaitForExit(3000)){throw 'End failed'}
    if($end.Invoke($target,$null)){throw 'Stale target accepted'}
    'PASS: dedupe, stale identity, isolated end, repeated end'
}finally{
    if(!$child.HasExited){$child.Kill()}
    if(Test-Path -LiteralPath $tmp){Remove-Item -LiteralPath $tmp}
}
