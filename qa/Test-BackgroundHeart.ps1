#requires -Version 7.6
# Run in its own pwsh -NoProfile -STA. This builds only the small test apphost,
# never installs/starts music clients and never writes to the user's library.
param([string]$Dll=(Join-Path $PSScriptRoot '..\app\Island\AI-Island.dll'),
      [string]$DockDll=(Join-Path $PSScriptRoot '..\app\TideDock.dll'),
      [string]$Artifacts=(Join-Path ([IO.Path]::GetTempPath()) ('Tide-Heart-'+[Guid]::NewGuid().ToString('N'))),
      [string]$Cases='')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationFramework,PresentationCore,UIAutomationClient,UIAutomationTypes
Add-Type -Path "$PSScriptRoot\HeartWatch.cs"
$lib=[Reflection.Assembly]::LoadFrom((Get-Item -LiteralPath $Dll).FullName)
$dock=[Reflection.Assembly]::LoadFrom((Get-Item -LiteralPath $DockDll).FullName)
$st=[Reflection.BindingFlags]'Static,Public,NonPublic'
$inst=[Reflection.BindingFlags]'Instance,Public,NonPublic'
$heart=$lib.GetType('AI_Island.Services.PlayerHeart',$true)
$media=$lib.GetType('AI_Island.Services.IslandMedia',$true)
$card=$lib.GetType('AI_Island.Services.MediaCard',$true)
$found=$lib.GetType('AI_Island.Services.PlayerActivity+Found',$true)
$library=$lib.GetType('TideMusic.LocalHearts',$true)
$background=$lib.GetType('AI_Island.Services.PlayerBackground',$true)
$recover=$dock.GetType('TideMusic.HeartWindow',$true).GetMethod('Recover',$st)
$method=$heart.GetMethod('ResolveWithLibrary',$st)
function Check($ok,$what){if(!$ok){throw "$case : $what"}}
dotnet build "$PSScriptRoot\PlayerFixture\TideTestTransport.csproj" -c Release --artifacts-path $Artifacts -v:q
if($LASTEXITCODE){throw 'fixture build failed'}
$dir=Join-Path $Artifacts 'bin\TideTestTransport\release'
$fixture=Join-Path $dir 'TideTestTransport.exe'
$all=@('QQMusic:direct','QQMusic:layered','QQMusic:park','QQMusic:metadata','KuGou:park','KwMusic:park','SodaMusic:park',
    'Spotify:metadata','AppleMusic:metadata','MiguMusic:park','TIDAL:park','Deezer:park',
    'MusicBee:direct','AIMP:direct','foobar2000:direct',
    'QQMusic:wrong','QQMusic:duplicate','QQMusic:unsupported','QQMusic:conflict','QQMusic:disabled','QQMusic:blocked',
    'QQMusic:uncertain','QQMusic:skip','QQMusic:recover')
if($Cases){$all=$all|Where-Object{$_ -in $Cases.Split(',')};if(!$all){throw 'No such test case'}}
function ResolveHeart($request){
    # The real dispatcher, except for its library, which is always a temporary file.
    $bound=$media.GetMethod('BoundPlayer',$st).Invoke($null,@($song))
    Check ($bound.Pid -eq $process.Id -and $bound.Main -eq $h -and !$process.HasExited) 'target not bound to the fixture'
    $value=$method.Invoke($null,@($song,$request,$store)).GetAwaiter().GetResult()
    Check ($watch.Unchanged) "window or tag not restored: $value"
    $value
}
$sum=0;$diff=0
foreach($case in $all){
    $app,$mode=$case.Split(':')
    $label=$media.GetMethod('Label',$st).Invoke($null,@($app)).Replace(' ','')
    Check ($heart.GetMethod('ProcessFor',$st).Invoke($null,@($app)) -ceq $app) 'unexpected application mapping'
    $key=[Guid]::NewGuid().ToString('N')
    $scratch=Join-Path $dir $key
    $fake=Join-Path $dir "$app.exe"
    # The runtime uses exact executable names. Run only a byte-identical copy
    # of the test host in its own build folder. Also pin its PID and HWND.
    $created=!(Test-Path -LiteralPath $fake)
    if($created){Copy-Item -LiteralPath $fixture -Destination $fake}
    Check ((Get-FileHash -LiteralPath $fake).Hash -eq (Get-FileHash -LiteralPath $fixture).Hash) 'unexpected executable'
    $watch=$null
    $process=Start-Process -FilePath $fake -WorkingDirectory $dir -WindowStyle Hidden -ArgumentList @($app,$mode,$label,$key) -PassThru
    try{
        for($i=0;$i -lt 100 -and !(Test-Path -LiteralPath "$scratch.ready") -and !$process.HasExited;$i++){Start-Sleep -Milliseconds 50}
        Check (!$process.HasExited -and (Test-Path -LiteralPath "$scratch.ready") -and $process.Path -eq $fake) 'fixture startup'
        Start-Sleep -Milliseconds 135
        $h=[IntPtr][long](Get-Content -LiteralPath "$scratch.ready" -Raw)
        $watch=[HeartWatch]::new($h,[uint32]$process.Id)
        Check ($watch.Hooks -eq 4 -and $watch.Unchanged) "observer not ready: $($watch.Initial)"
        $song=$card.GetConstructors()[0].Invoke(@($app,'TideFixture - Ж / 夏','Écho',$false,$true,$true,$true,$null))
        $player=$found.GetConstructors()[0].Invoke(@($app,[uint32]$process.Id,$h,$song.Title,$song.Artist,$false))
        $media.GetField('last',$st).SetValue($null,$song)
        $media.GetField('localPlayer',$st).SetValue($null,$player)
        $store=$library.GetConstructors($inst)[0].Invoke(@("$scratch.local"))
        $first=ResolveHeart $null
        Check (!$first.Liked -and $first.Where -in 'Player','Background') "first probe: $first $($watch.Initial)"
        Check ($watch.HoverCommands -eq 0 -and $watch.HoverMoves -eq 0 -and (Get-Content "$scratch.state" -Raw) -eq '0:False') 'hover had side effects'
        Check (!(Test-Path -LiteralPath "$scratch.local")) 'read wrote local data'
        $watch.Hover=$false
        if($mode -eq 'recover'){
            foreach($direct in $true,$false){
                $guard=$background.GetMethod('Open',$st).Invoke($null,@($h,[uint32]$process.Id,$app,$direct))
                Check ($null -ne $guard) "cannot take test lease (inPlace=$direct) $($watch.Initial)"
                try{$recover.Invoke($null,@([int]$PID)); Check $watch.Unchanged 'supervisor recovery'}
                finally{$guard.Dispose()}
            }
            $outcome='parent recovery'
        }else{
            $added=ResolveHeart $first
            $local=$mode -in 'wrong','duplicate','unsupported','disabled','conflict','blocked'
            if($mode -in 'uncertain','skip'){
                Check ($added.Where -eq 'Unconfirmed' -and (Get-Content "$scratch.state" -Raw) -like '1:*') "retry or missing write: $added"
                Check (!(Test-Path -LiteralPath "$scratch.local")) 'uncertain also wrote local'
                $outcome='unconfirmed, no second write'
            }else{
                $via=if($local){'Local'}else{'Player'}
                Check ($added.Where -eq $via -and $added.Liked) "add: $added [initial=$first, fixture=$(Get-Content "$scratch.state" -Raw), $($watch.Initial) masked=$($watch.Masked) restored=$($watch.RestoredSamples)]"
                Check ((Test-Path -LiteralPath "$scratch.local") -eq $local) 'dual write'
                if($local){Check ((Get-Content -Raw "$scratch.local"|ConvertFrom-Json).Title -eq $song.Title) 'wrong local track'}
                else{Check ((Get-Content -Raw "$scratch.state") -eq '1:True') 'missing provider add'}
                $removed=ResolveHeart $added
                Check ($removed.Where -eq $via -and !$removed.Liked) "remove: $removed"
                if($local){
                    Check ((Get-Content "$scratch.state" -Raw) -eq '0:False' -and (Get-Content -Raw "$scratch.local") -eq '[]') 'local fallback changed provider'
                }else{
                    Check ((Get-Content "$scratch.state" -Raw) -eq '2:False' -and !(Test-Path -LiteralPath "$scratch.local")) 'not restored'
                }
                $outcome="$via add/remove"
            }
        }
        Start-Sleep -Milliseconds 110
        $watch.Dispose()
        Check ($watch.Visible -eq 0 -and $watch.Foreground -eq 0 -and $watch.FocusEvents -eq 0) "visible=$($watch.Visible) foreground=$($watch.Foreground) focus=$($watch.FocusEvents)"
        Check ($watch.Unchanged -and !(Test-Path -LiteralPath "$scratch.unexpected")) 'moved or wrong control'
        if($mode -in 'direct','layered'){Check ($first.Where -eq 'Player' -and $watch.RestoredSamples -eq 0) 'minimized toolbar was unnecessarily restored'}
        if($mode -in 'park','metadata'){Check ($watch.RestoredSamples -gt 0 -and $watch.Masked -gt 0) 'parked route not exercised'}
        $sum+=$watch.Samples;$diff+=$watch.OutsideFocus
        "PASS $case : $outcome; samples=$($watch.Samples) restored=$($watch.RestoredSamples) visible=$($watch.Visible) fg=$($watch.Foreground) focus=$($watch.FocusEvents) other=$($watch.OutsideFocus)"
    }finally{
        if($watch){$watch.Dispose()}
        [IO.File]::WriteAllText("$scratch.exit",'')
        $exited=$process.WaitForExit(2200);$process.Dispose()
        if($exited -and $created -and (Get-FileHash -LiteralPath $fake).Hash -eq (Get-FileHash -LiteralPath $fixture).Hash){
            Remove-Item -LiteralPath $fake
        }
        if($exited){
            foreach($suffix in '.ready','.state','.unexpected','.local','.exit'){
                if(Test-Path -LiteralPath ($scratch+$suffix)){Remove-Item -LiteralPath ($scratch+$suffix)}
            }
        }
    }
}
"PASS $(@($all).Count) isolated cases; $sum samples; unrelated foreground/focus deltas=$diff"
