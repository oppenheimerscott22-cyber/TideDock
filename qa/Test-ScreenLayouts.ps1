#requires -Version 7.6
# -ReadDesktop enumerates the Shell folder view in read-only mode. No actual screen switching.
param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'),[switch]$ReadDesktop)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationCore,PresentationFramework,WindowsBase,System.Windows.Forms
$asm=[Reflection.Assembly]::LoadFrom((gi "$AppPath\TideDock.dll").FullName)
$st=[Reflection.BindingFlags]'NonPublic,Public,Static'
$ins=[Reflection.BindingFlags]'NonPublic,Public,Instance'
$de=$asm.GetType('TideDock.Native.Desk',$true)
$sp=$asm.GetType('TideDock.Services.ScreenProfile',$true)
$ss=$asm.GetType('TideDock.Services.LayoutSnapshot',$true)
$view=$asm.GetType('TideDock.Native.DesktopIconView',$true)
$pt=$asm.GetType('TideDock.Services.IconPoint',$true)
function Check($ok,$why){if(!$ok){throw $why}}
function Token([string]$k){$sp.GetMethod('Token',$st).Invoke($null,@($k))}
function Slot([string]$key,[int]$x=0,[int]$dpi=144,[bool]$primary=$true){
    $sp.GetMethod('Slot',$st).Invoke($null,@($key,$x,0,1920,1080,$dpi,$primary))
}
function Signature([string[]]$items){
    $arg=[object[]]::new(1);$arg[0]=$items
    $sp.GetMethod('Signature',$st).Invoke($null,$arg)
}
function Point([int]$x,[int]$y){$pt.GetConstructors()[0].Invoke(@($x,$y))}
$A=Slot 'one'
$B=Slot 'two' -1920 96 $false
$AB=Signature @($A,$B)
Check ($AB -eq (Signature @($B,$A))) 'Enumeration order changed layout'
foreach($different in @((Slot 'another' -1920 96 $false),(Slot 'two' 1920 96 $false),(Slot 'two' -1920 144 $false),(Slot 'two' -1920 96 $true))){
    Check ($AB -ne (Signature @($A,$different))) 'Monitor identity/position/DPI/primary collision'
}
$keys=@()
foreach($i in 1..8){$keys+=Signature @(1..$i|%{Slot "m$_" (1920*($_-1)) 144 ($_ -eq 1)})}
Check (($keys|sort-object -Unique).Count -eq 8) 'Display count collision'
$slots=[Collections.Generic.Dictionary[IntPtr,string]]::new()
$slots.Add([IntPtr]1,$A);$slots.Add([IntPtr]2,$B)
$fake=[Array]::CreateInstance($de,2)
$fake[0]=$de.GetConstructors()[0].Invoke(@([IntPtr]1,0,0,1920,1080,1.5,$true))
$fake[1]=$de.GetConstructors()[0].Invoke(@([IntPtr]2,-1920,0,0,1080,1.0,$false))
$screen=$sp.GetConstructors()[0].Invoke(@($AB,$fake,$slots))
$row=[Activator]::CreateInstance($ss)
$row.Signature=$AB;$row.Displays=2
$first=Token 'app1';$second=Token 'app2';$third=Token 'app3'
$left=[Collections.Generic.List[string]]::new()
$right=[Collections.Generic.List[string]]::new()
$sort=$ss.GetMethod('SortAndRemember',$st)
$active=[string[]]@($first,$second,$third)
foreach($order in @($left,$right)){$null=$sort.Invoke($null,@($order,$active))}
$row.Orders.Add($A,$left);$row.Orders.Add($B,$right)
Check ($ss.GetMethod('Move',$st).Invoke($null,@($left,$first,$third))) 'Drag failed'
Check ($right[0] -eq $first -and $left[0] -eq $second -and $left[2] -eq $first) 'Cross-dock interference'
$unloaded=$sort.Invoke($null,@($left,[string[]]@($third,$first)))
Check ($unloaded.Length -eq 2 -and $unloaded[0] -eq $third) 'Closed app phantom'
Check ($sort.Invoke($null,@($left,$active))[0] -eq $second) 'Reopened app misplaced'
$now=([Activator]::CreateInstance($ss)).Icons
$x=Point 20 40;$y=Point 2060 110;$other=Point 2540 105
$now.Add($first,$x);$now.Add($second,$y)
$row.Icons.Add($first,$y);$row.Icons.Add($second,$x)
function Targets{ $view.GetMethod('Targets',$st).Invoke($null,@($now,$row.Icons,$screen,80,90)) }
Check ((Targets).Count -eq 2) 'Safe swap skipped'
$now.Add($third,$other);$row.Icons[$second]=$other
Check ((Targets).Count -eq 0) 'New icon displaced or chain collision'
$row.Icons[$second]=Point 8000 2100
Check ((Targets).Count -eq 0) 'Off-screen move'
$row.Icons[$second]=$x
$dir=[IO.Directory]::CreateTempSubdirectory('TideLayoutTest-').FullName
$file=[IO.Path]::Combine($dir,'synthetic.json')
try{
    $save=$ss.GetMethod('Save',$ins)
    $save.Invoke($row,@($file))
    $save.Invoke($row,@($file))
    Check (Test-Path -LiteralPath "$file.bak") 'Missing recovery copy'
    $saved=$ss.GetMethod('Read',$st).Invoke($null,@($file,$screen))
    Check ($saved.Orders[$A][0] -eq $second -and $saved.Orders[$B][0] -eq $first -and $saved.Icons[$first].X -eq 2060) 'Round-trip'
    Check ((Get-Content $file -Raw) -notmatch 'app1|app2|app3') 'Unhashed paths'
    $otherProfile=$sp.GetConstructors()[0].Invoke(@((Token 'wrong'),$fake,$slots))
    $rejected=$false
    try{$null=$ss.GetMethod('Read',$st).Invoke($null,@($file,$otherProfile))}catch{$rejected=$_.Exception.GetBaseException() -is [IO.InvalidDataException]}
    Check $rejected 'Cross-profile restore was accepted'
}finally{
    foreach($path in $file,"$file.bak"){if(Test-Path -LiteralPath $path){Remove-Item -LiteralPath $path}}
    [IO.Directory]::Delete($dir,$false)
}
'PASS: 1-8 screens, DPI/geometry, per-monitor order, close/reopen, collisions, backups, profile round trip'
if(!$ReadDesktop){return}
$desks=$de.GetMethod('List',$st).Invoke($null,@())
$args0=[object[]]::new(1);$args0[0]=$desks
$profile=$sp.GetMethod('Identify',$st).Invoke($null,$args0)
$null=[Runtime.InteropServices.NativeLibrary]::Load((gi "$AppPath\TideLayout.dll").FullName)
$r=$view.GetMethod('Run',$st).Invoke($null,@($profile,$null,[Func[bool]]{return $true}))
$points=$view.GetField('Points',$ins).GetValue($r)
Check ($view.GetField('Changed',$ins).GetValue($r) -eq 0) 'A read attempted to move an icon'
$identities=@($desks|?{$sp.GetMethod('Identity',$st).Invoke($null,@($_.PSObject.BaseObject)) -ne 'virtual'})
"READ ONLY: $($profile.Slots.Count) displays; $($identities.Count) hardware IDs; $($points.Count) icons; auto-arrange="+$view.GetField('Automatic',$ins).GetValue($r)
