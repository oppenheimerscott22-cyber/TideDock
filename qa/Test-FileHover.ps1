#requires -Version 7.6
# Run in a fresh pwsh -STA. Offscreen test HWNDs only. No mouse input, file
# reads from the data object, system clipboard writes, or real window switches.
param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationFramework,PresentationCore
$asm=[Reflection.Assembly]::LoadFrom((Get-Item "$AppPath\TideDock.dll").FullName)
$type=$asm.GetType('TideDock.Native.FileHover',$true)
$win=$asm.GetType('TideDock.Native.Win32',$true)
$point=[Activator]::CreateInstance($asm.GetType('TideDock.Native.Win32+POINT',$true))
$ins=[Reflection.BindingFlags]'Public,NonPublic,Instance'
$static=[Reflection.BindingFlags]'Public,NonPublic,Static'
$delay=$type.GetField('IconDelay',$static).GetRawConstantValue()
$tile=$type.GetField('TileDelay',$static).GetRawConstantValue()
function Test-Condition($ok,$description){if(!$ok){throw $description}}
function New-Source($root){
    $p=[Windows.Interop.HwndSourceParameters]::new('TideDock.QA.FileHover',16,16)
    $p.WindowStyle=[int]0x80000000
    $p.ExtendedWindowStyle=0x08000088
    $p.UsesPerPixelOpacity=$true
    $p.PositionX=$p.PositionY=-16000
    $hwnd=[Windows.Interop.HwndSource]::new($p)
    $hwnd.RootVisual=$root
    $hwnd
}
function Enter-Drag($bundle){
    $params=[object[]]@($bundle,[uint32]1,$point,[uint32]7)
    $result=$type.GetMethod('DragEnter',$ins).Invoke($hover,$params)
    Test-Condition ($result -eq 0 -and $params[3] -eq 0) 'dock must decline receiving data'
    $type.GetProperty('Active',$ins).GetValue($hover)
}
function Advance([int]$slot,[IntPtr]$hwnd,[double]$now,[int]$ms=$delay){
    $type.GetMethod('Advance',$ins).Invoke($hover,@($slot,$hwnd,$now,$ms))
}
$sample=[Windows.DataObject]::new([Windows.DataFormats]::FileDrop,[string[]]@('X:\示例.jpg','X:\example.pdf'),$false)
$text=[Windows.DataObject]::new([Windows.DataFormats]::UnicodeText,'not a file',$false)
$virtual=[Windows.DataObject]::new('FileGroupDescriptorW',[IO.MemoryStream]::new(),$false)
$one=New-Source ([Windows.Media.ContainerVisual]::new())
$two=New-Source ([Windows.Media.DrawingVisual]::new())
try{
    foreach($w in $one,$two){$null=$win.GetMethod('ShowWindow',$static).Invoke($null,@($w.Handle,[uint32]4))}
    foreach($source in $one,$two,$one){
        $hover=$type.GetConstructors($ins)[0].Invoke(@($source,$null))
        try{
            Test-Condition ($type.GetProperty('Registered',$ins).GetValue($hover)) 'OLE registration'
            Test-Condition (!(Enter-Drag $text)) 'text drag'
            Test-Condition (Enter-Drag $virtual) 'virtual file descriptor'
            $null=$hover.DragLeave()
            Test-Condition (Enter-Drag $sample) 'multi-file drag'
            Test-Condition (!(Advance 0 0 0)) 'Start'
            Test-Condition (!(Advance -2 0 400)) 'system zone'
            Test-Condition (!(Advance 3 0 800)) 'closed pin'
            Test-Condition (!(Advance 1 $one.Handle 1000)) 'instant switch'
            Test-Condition (!(Advance 1 $one.Handle (999+$delay))) 'too early'
            Test-Condition (!(Advance 2 $two.Handle (1000+$delay))) 'crossed icon'
            Test-Condition (Advance 2 $two.Handle (1000+2*$delay)) 'single reveal'
            Test-Condition (!(Advance 2 $two.Handle 3100)) 'duplicate reveal'
            $null=$hover.DragLeave()
            Test-Condition (!(Advance 2 $two.Handle 4100)) 'activated after leaving'
            Test-Condition (Enter-Drag $sample) 'new drag'
            Test-Condition (!(Advance 0 $one.Handle 5000 $tile)) 'instant tile switch'
            Test-Condition (!(Advance 0 $two.Handle (5000+$tile) $tile)) 'tile reassigned'
            Test-Condition (Advance 0 $two.Handle (5000+2*$tile) $tile) 'tile reveal'
            $params=[object[]]@($sample,[uint32]0,$point,[uint32]3)
            $result=$type.GetMethod('Drop',$ins).Invoke($hover,$params)
            Test-Condition ($result -eq 0 -and $params[3] -eq 0 -and !$type.GetProperty('Active',$ins).GetValue($hover)) 'drop on dock'
        }finally{$hover.Dispose()}
    }
    $hover=$type.GetConstructors($ins)[0].Invoke(@($one,$null))
    try{
        $null=Enter-Drag $sample
        $gone=$two.Handle
        $null=Advance 1 $gone 0
        $two.Dispose()
        Test-Condition (!(Advance 1 $gone 900)) 'window closed during hover'
    }finally{$hover.Dispose()}
}finally{
    if(!$two.IsDisposed){$two.Dispose()}
    $one.Dispose()
}
"PASS file hover: OLE registration/teardown, files, virtual files, text, rapid crossing, dwell $delay/$tile ms, one-shot, cancel, group, closed window, no dock drop"
