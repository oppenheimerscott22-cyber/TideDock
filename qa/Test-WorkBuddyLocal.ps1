# Read-only, opt-in comparison against both *local* quota caches; no sign-in, UI control, network or writes.
# Pass the two displayed amounts and the expected dates (including timezone).
param(
 [Parameter(Mandatory)][decimal]$CN,[Parameter(Mandatory)][decimal]$Global,
 [Parameter(Mandatory)][datetimeoffset]$CnReset,[Parameter(Mandatory)][datetimeoffset]$GlobalReset,
 [Parameter(Mandatory)][datetimeoffset]$Since,
 [string]$Dll=(Join-Path $PSScriptRoot '..\app\Island\AI-Island.dll')
)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$lib=[Reflection.Assembly]::LoadFrom((gi $Dll).FullName)
$app=[AI_Island.App]::new()
$app.ShutdownMode='OnExplicitShutdown'
$app.InitializeComponent()
$s=[Reflection.BindingFlags]'Static,NonPublic,Public'
$i=[Reflection.BindingFlags]'Instance,NonPublic,Public'
$t=$lib.GetType('AI_Island.Services.AccountResetService')
$calendar=[Activator]::CreateInstance($lib.GetType('AI_Island.Views.ResetCalendarWindow'),$true)
$homeView=[Activator]::CreateInstance($lib.GetType('AI_Island.Views.PopupPageWindow'),$true)
$captured=@{}
try{
  foreach($c in @(
    @{Name='Buddy';Id='buddy';Client='.workbuddy';Total=$CN;Reset=$CnReset},
    @{Name='BuddyAI';Id='buddy-ai';Client='.workbuddy-ai';Total=$Global;Reset=$GlobalReset})){
    $provider=$t.GetField($c.Name,$s).GetValue($null)
    $path=Join-Path $HOME ($c.Client+'\storage\skeleton\account-snapshot.json')
    $uid=(Get-Content -LiteralPath $path -Raw|ConvertFrom-Json).primary.uid
    if(!$uid){throw 'No locally identified account'}
    $id=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($c.Id+'|'+$uid.Trim())))
    if($captured.ContainsKey($id)){throw 'Provider identity collision'}
    $rows=$t.GetMethod('LoadCache',$i).Invoke($provider,@())
    $row=@($rows|Where-Object AccountKey -eq $id)
    if($row.Count -ne 1){throw 'Current account not found or duplicated'}
    $row=$row[0]
    if($row.CheckedAt -lt $Since -or $row.CheckedAt -gt [DateTimeOffset]::UtcNow.AddSeconds(5)){throw "Stale or invalid timestamp: $($c.Name)"}
    if($row.Credits -notmatch '^剩余 ([0-9.,]+) 积分$' -or [decimal]::Parse($Matches[1],[Globalization.CultureInfo]::InvariantCulture) -ne $c.Total){throw "Mismatch: $($c.Name) credits"}
    if($row.Windows.Count -ne 1 -or $row.Windows[0].BucketId -ne 'base-credits' -or $row.Windows[0].ResetsAt -ne $c.Reset){throw "Mismatch: $($c.Name) base reset"}
    if($row.Manual){throw 'A manual entry is not live evidence'}
    $t.GetProperty('Accounts',$i).SetValue($provider,$rows)
    $t.GetProperty('CurrentKey',$i).SetValue($provider,$id)
    $calendar.GetType().GetMethod('SwitchSource',$i).Invoke($calendar,@($provider))
    $tile=$calendar.FindName('AccountSlots').ItemsSource[0]
    if(!$tile.IsCurrent -or $tile.Balance -ne $row.Credits -or $tile.Quota -notmatch '基础积分'){throw "Mismatch: $($c.Name) calendar tile"}
    $captured[$id]=[pscustomobject]@{Name=$c.Name;Title=$t.GetProperty('Title',$i).GetValue($provider);Amount=$row.Credits;Time=$row.CheckedAt}
  }
  $homeView.GetType().GetMethod('PlansChanged',$i).Invoke($homeView,@())
  foreach($capture in $captured.Values){
    $found=@($homeView.FindName('PlanRows').Children|Where-Object{$_.Content.Children[0].Children[1].Text.StartsWith($capture.Title) -and $_.Content.Children[1].Text -eq $capture.Amount})
    if(!$found.Count){throw "Missing/hidden: $($capture.Name) home tile"}
    "PASS: $($capture.Name) local ID / total / reset / account tile / home card at $($capture.Time.LocalDateTime.ToString('HH:mm:ss'))"
  }
}finally{
  $homeView.Close()
  $calendar.Close()
}
