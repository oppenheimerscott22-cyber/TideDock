param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,WindowsBase
$a=[Reflection.Assembly]::LoadFrom((Join-Path $AppPath 'TideDock.dll'))
$t=$a.GetType('TideDock.Native.AppFrost')
$lease=[Activator]::CreateInstance($t,$true)
$check=$t.GetMethod('Applies',[reflection.bindingflags]'NonPublic,Instance')
$settings=[Activator]::CreateInstance($a.GetType('TideDock.App+Settings'))
if($settings.GlobalFrost){throw 'global should default off'}
$docs=@('C:\Editor\wps.exe','D:\Kingsoft\WPS Office\12.1\office6\helper.exe','C:\office6\view.exe','C:\office\et.exe','C:\office\wpp.exe','C:\office\WPSPDF.exe','C:\office\Winword.exe','C:\Program Files\Microsoft Office\root\Office16\view.exe')
$selected='C:\Tools\Selected.exe';$excluded='C:\Tools\Block.exe';$plain='C:\Tools\Other.exe'
foreach($all in @($false,$true)){
 $lease.SetPolicy($all,[string[]]($docs+@($selected,$excluded)),[string[]]@('BLOCK.EXE'))
 foreach($file in ($docs+@($excluded))){if($check.Invoke($lease,@($file))){throw $file}}
 if(!$check.Invoke($lease,@($selected)) -or $check.Invoke($lease,@($plain)) -ne $all){throw 'policy'}
}
foreach($proc in Get-Process wps -ea 0){if(!$t.GetMethod('ProtectedDialog',[reflection.bindingflags]'NonPublic,Static').Invoke($null,@([uint32]$proc.Id))){throw "unprotected WPS"}}
$material=$t.GetProperty('LiquidGlass',[Reflection.BindingFlags]'Instance,NonPublic')
foreach($enabled in $false,$true){
 $material.SetValue($lease,$enabled)
 if($check.Invoke($lease,@('C:\Windows\Notepad.exe')) -ne $enabled){throw 'classic Notepad exception'}
 foreach($file in $docs){if($check.Invoke($lease,@($file))){throw $file}}
}
$lease.Dispose()
'PASS global off by default, manual and global exclusions, WPS and Office protection'
