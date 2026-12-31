#requires -Version 7.6
# Check update decisions locally. -Fixture only updates an isolated marker file.
param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'),[switch]$Fixture,[switch]$Online,[switch]$DomesticAsset)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationFramework,System.Windows.Forms
$asm=[Reflection.Assembly]::LoadFrom((Get-Item "$AppPath\TideDock.dll").FullName)
$t=$asm.GetType('TideDock.Services.ReleaseFeed',$true)
$n=[Reflection.BindingFlags]'Static,NonPublic'
$parse=$t.GetMethod('Parse',$n)
$offer=$t.GetMethod('Offer',$n)
$verify=$t.GetMethod('Verify',$n)
$current=$t.GetField('Current',$n).GetValue($null)
$sourceVersion=(Get-Content "$PSScriptRoot\..\VERSION" -Raw).Trim()
function Check($ok,$why){if(!$ok){throw $why}}
function ExpectInvalid([ScriptBlock]$run){
    $rejected=$false
    try{& $run | Out-Null}catch{$rejected=$_.Exception.GetBaseException() -is [IO.InvalidDataException]}
    Check $rejected 'Invalid release or digest was accepted'
}
Check ($current.ToString() -eq $sourceVersion) 'Version drift'
foreach($binary in 'TideDock.exe','TideDock.Panels.dll','Island\AI-Island.exe','Settings\TideDock.Settings.exe'){
    Check ((Get-Item "$AppPath\$binary").VersionInfo.FileVersion -eq "$current.0") "Version mismatch: $binary"
}
$next=[version]'12.34.56'
$repo='https://github.com/oppenheimerscott22-cyber/TideDock'
$file="TideDesktop-Setup-$next-win-x64.exe"
$blob=[byte[]]::new(1048588)
$hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($blob))
$asset=@{name=$file;digest="sha256:$hash";size=$blob.Length;state='uploaded';browser_download_url="$repo/releases/download/v$next/$file"}
$release=@{tag_name="v$next";draft=$false;prerelease=$false;body='修复测试，保留原有参数';assets=@($asset)}
function Read-Release([version]$local=$current){
    $json=ConvertTo-Json $release -Depth 8 -Compress
    $parse.Invoke($null,@($json.PSObject.BaseObject,$local))
}
Check ($null -eq (Read-Release $next)) 'Same version'
Check ($null -eq (Read-Release ([version]'12.34.57'))) 'Rollback'
foreach($key in 'draft','prerelease'){$release[$key]=$true;Check ($null -eq (Read-Release)) $key;$release[$key]=$false}
Check ($offer.Invoke($null,@([version]'1.0.10',[version]'1.0.9','1.0.2',$false))) 'Numeric ordering'
Check (!$offer.Invoke($null,@($next,$current,$next.ToString(),$false))) 'Ignore exact release'
Check ($offer.Invoke($null,@($next,$current,$next.ToString(),$true))) 'Manual check'
Check ($offer.Invoke($null,@([version]'12.34.57',$current,$next.ToString(),$false))) 'Ignore must not block later releases'
$valid=Read-Release
$url=$valid.GetType().GetProperty('Url',[Reflection.BindingFlags]'Instance,NonPublic').GetValue($valid)
Check ($valid.Notes.Contains('保留原有参数') -and $url.AbsoluteUri -eq $asset.browser_download_url) 'Wrong notes or URL'
foreach($case in @(@('name','setup.exe'),@('browser_download_url','https://example.org/app.exe'),@('size',0),@('digest','sha256:bad'),@('state','pending'))){
    $orig=$asset[$case[0]];$asset[$case[0]]=$case[1]
    ExpectInvalid {Read-Release}
    $asset[$case[0]]=$orig
}
$release.assets=@($asset,$asset);ExpectInvalid {Read-Release};$release.assets=@($asset)
$release.tag_name='v12.34.56-beta';ExpectInvalid {Read-Release};$release.tag_name="v$next"
foreach($uri in 'https://evil.invalid/x','https://release-assets.githubusercontent.com.invalid/a','http://release-assets.githubusercontent.com/file','file:///test'){
    Check (!$t.GetMethod('TrustedRedirect',$n).Invoke($null,@([uri]$uri))) 'Unexpected redirect'
}
$hop=$t.GetMethod('AllowedHop',$n)
$cdn=[uri]'https://asset.cnb.cool/assets/t/file?signature=test'
Check ($hop.Invoke($null,@($cdn,$true))) 'CNB signed asset'
Check (!$hop.Invoke($null,@($cdn,$false))) 'CNB on GitHub route'
foreach($uri in 'http://asset.cnb.cool/assets/t/x','https://asset.cnb.cool.invalid/assets/t/x','https://asset.cnb.cool:444/assets/x','https://user@asset.cnb.cool/assets/x','https://asset.cnb.cool/assets/x#fragment','https://asset.cnb.cool/other','https://release-assets.githubusercontent.com/assets/x','/assets/x'){
    Check (!$hop.Invoke($null,@([uri]$uri,$true))) 'Unexpected CNB redirect'
}
function ValidateBlob(){
    $stream=[IO.MemoryStream]::new($blob)
    try{$null=$verify.Invoke($null,@($stream,$valid,[Threading.CancellationToken]::None)).GetAwaiter().GetResult()}finally{$stream.Dispose()}
}
ValidateBlob
$blob[51]=1
ExpectInvalid {ValidateBlob}
'PASS: '+$current+' versions, stable ordering, ignore/restore, notes, URL/digest checks, corrupt file rejected'
if($Online){
    $live=$t.GetMethod('Check',$n).Invoke($null,@([Threading.CancellationToken]::None)).GetAwaiter().GetResult()
    if($live){"New stable: $($live.Number)"}else{'PASS: no newer stable release'}
}
if($DomesticAsset){
    # Exercise the real redirect and verifier without GitHub fallback or installation.
    $json=(Invoke-WebRequest 'https://cnb.cool/oppen-lab/TideDock/-/git/raw/tide-updates/latest.json' -TimeoutSec 25).Content
    if($json -is [byte[]]){$json=[Text.Encoding]::UTF8.GetString($json)}
    $cn=$t.GetMethod('Signed',$n).Invoke($null,@([string]$json,[version]'0.0.0'))
    $cn.GetType().GetProperty('Domestic',[Reflection.BindingFlags]'NonPublic,Instance').SetValue($cn,$true)
    $cts=[Threading.CancellationTokenSource]::new(420000)
    $tmp=[io.FileStream]::new([io.path]::Combine([io.path]::GetTempPath(),[io.path]::GetRandomFileName()),'CreateNew','ReadWrite','None',131072,[IO.FileOptions]::DeleteOnClose)
    $resp=$null
    try{
        $resp=$t.GetMethod('GetAsset',$n).Invoke($null,@($cn,$cts.Token)).GetAwaiter().GetResult()
        $hostName=$resp.RequestMessage.RequestUri.IdnHost
        Check ($hostName -in 'cnb.cool','asset.cnb.cool') 'Unexpected download origin'
        $stream=$resp.Content.ReadAsStream($cts.Token)
        $buf=[byte[]]::new(131072)
        while(($count=$stream.ReadAsync($buf,0,$buf.Length,$cts.Token).GetAwaiter().GetResult()) -gt 0){
            if($tmp.Length+$count -gt $cn.Size){throw 'Overlong response'}
            $tmp.Write($buf,0,$count)
        }
        $tmp.Position=0
        $null=$verify.Invoke($null,@($tmp,$cn,$cts.Token)).GetAwaiter().GetResult()
        "PASS CNB $($cn.Number) $hostName $($tmp.Length) bytes SHA256 $($cn.Digest)"
    }finally{if($resp){$resp.Dispose()};$tmp.Dispose();$cts.Dispose()}
}
if(!$Fixture){return}

$work=[IO.Directory]::CreateTempSubdirectory('TideUpdateQA-').FullName
$root=Join-Path $work 'sandbox with spaces'
$null=New-Item -ItemType Directory -Path "$root\data","$root\app"
$marker="$root\app\version-check.txt"
$settings="$root\data\settings.json"
'previous build'|Set-Content -LiteralPath $marker
'{"custom":42}'|Set-Content -LiteralPath $settings
$before=(Get-FileHash $settings).Hash
$setup=Join-Path $work $file
$mutex=[Threading.Mutex]::new($false,'Local\TideDock.UpdateFixture.2026')
try{
    $compiler=Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Inno Setup 6\ISCC.exe'
    & $compiler /Q "/O$work" "$PSScriptRoot\UpdateFixture.iss"
    if($LASTEXITCODE){throw 'Fixture compilation'}
    $asset.size=(Get-Item $setup).Length
    $asset.digest='sha256:'+(Get-FileHash $setup).Hash
    $ctor=$asm.GetType('TideDock.Services.DesktopRelease').GetConstructors()[0]
    $fixtureRelease=$ctor.Invoke(@($next,'Test',[long]$asset.size,$asset.digest.Substring(7)))
    $op=$t.GetMethod('Handoff',$n).Invoke($null,@($fixtureRelease,$setup.PSObject.BaseObject,$root.PSObject.BaseObject,[Threading.CancellationToken]::None))
    Check ($op.Wait(14000) -and $op.Result) 'Installer readiness handoff'
    Check ((Get-Content $marker) -eq 'previous build') 'Updated while the app was running'
    $mutex.Dispose()
    for($i=0;$i -lt 100;$i++){
        Start-Sleep -Milliseconds 100
        if((Test-Path $marker) -and (Get-Content $marker -ea 0) -eq $sourceVersion){break}
    }
    Check ((Get-Content $marker) -eq $sourceVersion) 'In-place replacement'
    Check ((Get-FileHash $settings).Hash -eq $before) 'Settings modified'
    'PASS: installer handoff, mutex release, path with spaces, in-place marker replacement, data unchanged'
}finally{
    $mutex.Dispose()
    foreach($path in $marker,$settings,$setup){
        for($j=0;$j -lt 20 -and (Test-Path -LiteralPath $path);$j++){
            try{Remove-Item -LiteralPath $path -Force}catch{Start-Sleep -Milliseconds 150}
        }
    }
    foreach($folder in "$root\data","$root\app",$root,$work){
        if([IO.Directory]::Exists($folder) -and ![IO.Directory]::GetFileSystemEntries($folder).Length){[IO.Directory]::Delete($folder,$false)}
    }
}
