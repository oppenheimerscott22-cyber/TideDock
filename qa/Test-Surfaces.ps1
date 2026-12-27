param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,WindowsBase
$a=[Reflection.Assembly]::LoadFrom((Join-Path $AppPath 'TideDock.dll'))
$t=$a.GetType('TideDock.Native.AppFrost',$true)
$choose=$t.GetMethod('Choose',[Reflection.BindingFlags]'Static,NonPublic')
function Assert-Route([string]$name,[long]$style,[long]$ex,[int]$old,[bool]$office,[string]$expect){
    $actual=$choose.Invoke($null,@($name,$style,$ex,$old,$office)).ToString()
    if($actual -ne $expect){throw "$name $actual != $expect"}
}
Assert-Route Chrome_WidgetWin_1 0x14C70000 0x240100 2 $false Native
Assert-Route Chrome_WidgetWin_1 0x34C70000 0x100 1 $false Surface
Assert-Route Chrome_WidgetWin_1 0x14C70000 0x100 0 $false Native
Assert-Route Qt51514QWindowIcon 0xB6C70000 0x100 3 $false Existing
Assert-Route FLUTTER_RUNNER_WIN32_WINDOW 0x34CF0000 0x100 0 $false Native
Assert-Route OrpheusBrowserHost 0x34C70000 0x40110 0 $false Native
Assert-Route Frameless 0x90000000 0x40000 0 $false Native
Assert-Route Layered 0x90000000 0xC0000 0 $false Surface
Assert-Route Layered 0x90000000 0xC0020 0 $false None
Assert-Route Qt6QWindowIcon 0x14C70000 0x100 0 $true Title
Assert-Route '#32770' 0x14C70000 0x100 0 $false None
Assert-Route Popup 0x90000000 0 0 $false None
Assert-Route Tool 0x14C70000 0x80 0 $false None
'PASS: 13 material routes, including custom clients, opt-outs and protected documents'
