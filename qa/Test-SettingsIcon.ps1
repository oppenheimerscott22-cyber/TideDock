# Run with native Settings open. No UI actions: for -Cycle, minimize then
# restore the same Settings window while the scan worker is running.
param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'),[switch]$Cycle)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$lib=[Reflection.Assembly]::LoadFrom((Join-Path $AppPath 'TideDock.dll'))
$type=$lib.GetType('TideDock.Services.DockCatalog',$true)
$win=$lib.GetType('TideDock.Native.Win32',$true)
function Read-Settings($catalog){
    $rows=@($catalog.Scan([intptr[]]@(1))[1] | Where-Object { $_.Key -eq 'systemsettings' -and $_.Windows.Length -gt 0 })
    if($rows.Count -ne 1 -or $rows[0].Windows.Length -ne 1){throw 'Expected one running native Settings window'}
    $row=$rows[0]
    $identify=$lib.GetType('TideDock.Native.ShellAdapter').GetMethod('Identify',[Reflection.BindingFlags]'NonPublic,Static')
    if($identify.Invoke($null,@($row.Windows[0])) -ne 'Settings'){throw 'Native restore path lost the Settings frame'}
    if(!$row.Icon -or !$row.Icon.IsFrozen -or $row.Icon.PixelWidth -le 0){throw 'No usable Settings icon'}
    return $row
}
function Pixels($icon){
    $image=[Windows.Media.Imaging.FormatConvertedBitmap]::new($icon,[Windows.Media.PixelFormats]::Bgra32,$null,0)
    $bytes=[byte[]]::new(4*$image.PixelWidth*$image.PixelHeight)
    $image.CopyPixels($bytes,4*$image.PixelWidth,0)
    $visible=0
    for($i=3;$i -lt $bytes.Length;$i+=4){if($bytes[$i] -gt 16){$visible++}}
    if(!$visible){throw 'Transparent icon'}
    [Convert]::ToBase64String($bytes)
}
$catalog=[Activator]::CreateInstance($type)
try{
    $first=Read-Settings $catalog
    $pixels=Pixels $first.Icon
    $hwnd=$first.Windows[0]
    $initial=$win::IsIconic($hwnd)
    "PASS Settings icon $($first.Icon.PixelWidth)px minimized=$initial"
    if(!$Cycle){return}
    if($initial){throw 'Start -Cycle with Settings restored'}
    $deadline=[Environment]::TickCount64+60000
    foreach($state in $true,$false){
        while($win::IsIconic($hwnd) -ne $state){
            if([Environment]::TickCount64 -gt $deadline){throw "Timeout waiting for minimized=$state"}
            Start-Sleep -Milliseconds 200
        }
        Start-Sleep -Milliseconds 1200
        $warm=Read-Settings $catalog
        if($warm.Id -ne $first.Id -or $warm.Windows[0] -ne $hwnd -or ![object]::ReferenceEquals($first.Icon,$warm.Icon)){throw 'Live icon changed'}
        $cold=[Activator]::CreateInstance($type)
        try{
            $row=Read-Settings $cold
            if($win::IsIconic($hwnd) -ne $state -or $row.Id -ne $first.Id -or $row.Windows[0] -ne $hwnd -or (Pixels $row.Icon) -cne $pixels){throw 'Cold scan mismatch'}
        }finally{$cold.Dispose()}
        "PASS original and cold scan match minimized=$state"
    }
}finally{$catalog.Dispose()}
