# pwsh -NoProfile -STA. Tests a private marker directory and an in-memory host pipe.
# Never launches a provider, reads a user's Windows credentials, or calls a balance API.
param([string]$Dll=(Join-Path $PSScriptRoot '..\app\Island\AI-Island.dll'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$lib=[Reflection.Assembly]::LoadFrom((Get-Item -LiteralPath $Dll).FullName)
$app=[AI_Island.App]::new()
$app.ShutdownMode='OnExplicitShutdown'
$app.InitializeComponent()
$stat=[Reflection.BindingFlags]'Static,NonPublic,Public'
$inst=[Reflection.BindingFlags]'Instance,NonPublic,Public'
$guide=$lib.GetType('TideAccounts.AccountGuide',$true)
$suite=$lib.GetType('AI_Island.SuiteLink',$true)
$service=$lib.GetType('AI_Island.Services.AccountResetService',$true)
$popup=$lib.GetType('AI_Island.Views.MsgPopupWindow',$true)
function Assert-Guide($ok,[string]$why){if(!$ok){throw $why}}
$dir=[IO.Path]::Combine($PSScriptRoot,('guide-test-'+[guid]::NewGuid().ToString('N')))
$marker=Join-Path $dir 'accounts-welcome-v1'
$offer=$guide.GetMethod('ShouldOffer',$stat)
try{
    Assert-Guide ($offer.Invoke($null,@($dir,$false))) 'missing fresh-profile prompt'
    Assert-Guide (!$offer.Invoke($null,@($dir,$true))) 'already enabled profile was prompted'
    [void][IO.Directory]::CreateDirectory($dir)
    foreach($file in 'balance-options.json','plan-profiles.json'){
        $local=[IO.Path]::Combine($dir,$file)
        try{
            [IO.File]::WriteAllText($local,'{}')
            Assert-Guide (!$offer.Invoke($null,@($dir,$false))) 'configured user was prompted'
        }finally{[IO.File]::Delete($local)}
    }
    $guide.GetMethod('Seen',$stat).Invoke($null,@($dir))
    Assert-Guide ((Get-Item -LiteralPath $marker).Length -eq 0) 'unexpected data in marker'
    Assert-Guide (!$offer.Invoke($null,@($dir,$false))) 'repeated login prompt'
    $guide.GetMethod('Seen',$stat).Invoke($null,@($dir))
    'PASS: fresh/active/seen, idempotent per-user welcome marker'
}finally{
    if(Test-Path -LiteralPath $marker){[IO.File]::Delete($marker)}
    if(Test-Path -LiteralPath $dir){[IO.Directory]::Delete($dir,$false)}
}
$pipe=[IO.StringWriter]::new()
$suite.GetField('pipe',$stat).SetValue($null,$pipe)
$suite.GetField('Managed',$stat).SetValue($null,$true)
$notice=$popup.GetMethod('LoginNotice',$stat).Invoke($null,@())
Assert-Guide ($notice.Title -match '登录并连接' -and $notice.Key -eq 'accounts-welcome-v1') 'unexpected prompt'
$notice.Open.Invoke()
Assert-Guide ($pipe.ToString().Trim() -ceq 'openAccounts') 'bubble route'
[void]$pipe.GetStringBuilder().Clear()
$clients=$guide.GetField('Clients',$stat).GetValue($null)
$providers=$service.GetField('Providers',$stat).GetValue($null)
Assert-Guide (($clients.Id -join ',') -eq 'codex,buddy,buddy-ai,agy,claude') 'wrong client list'
$ids=$providers|ForEach-Object { $service.GetProperty('Id',$inst).GetValue($_) }
foreach($c in $clients){Assert-Guide ($ids -contains $c.Id) 'missing corresponding plan service'}
$suite.GetMethod('ReportConnections',$stat).Invoke($null,@())
$suite.GetMethod('ReportConnections',$stat).Invoke($null,@())
Assert-Guide ($pipe.ToString().Trim() -ceq 'planStates:00000') 'should only send a deduplicated, anonymous status frame'
$service.GetProperty('IsRefreshing',$inst).SetValue($service.GetField('BuddyAI',$stat).GetValue($null),$true)
[void]$pipe.GetStringBuilder().Clear()
$suite.GetMethod('ReportConnections',$stat).Invoke($null,@())
Assert-Guide ($pipe.ToString().Trim() -ceq 'planStates:00100') 'international and domestic status collision'
'PASS: bubble click, five clients, non-identifying plan status, duplicate suppression'
$vault=$lib.GetType('TideAccounts.Vault',$true)
$keys=$vault.GetField('Catalog',$stat).GetValue($null).Keys
$manual=@($keys|Where-Object {$vault.GetMethod('Manual',$stat).Invoke($null,@($_.PSObject.BaseObject))})
Assert-Guide (($manual -join ',') -eq 'OpenAI,Claude,Gemini' -and ($keys.Count-$manual.Count) -eq 6) 'wrong billing mode'
Assert-Guide (($clients|Where-Object Id -eq 'buddy').AppId -ne ($clients|Where-Object Id -eq 'buddy-ai').AppId) 'both clients launch the same product'
Assert-Guide (@($clients|Where-Object{$_.AppId -and $_.AppId -notmatch '^[A-Za-z0-9._!]+$'}).Count -eq 0) 'invalid registered client id'
'PASS: separate desktop launch targets, six API connections and three manual balances'
$homePage=[Activator]::CreateInstance($lib.GetType('AI_Island.Views.PopupPageWindow'),$true)
try{
    $homePage.GetType().GetMethod('LayoutBooks',$inst).Invoke($homePage,@())
    $entry=$homePage.FindName('AccountEntry')
    Assert-Guide ($entry.Content -eq '登录并连接' -and $entry.Visibility -eq 'Visible') 'no connection entry in empty state'
    [void]$homePage.FindName('ExtraBalances').Children.Add([Windows.Controls.Border]::new())
    $homePage.GetType().GetMethod('LayoutBooks',$inst).Invoke($homePage,@())
    Assert-Guide ($entry.Content -eq '账户中心') 'no account management after connection'
    'PASS: WPF home entry, empty and configured states'
}finally{$homePage.Close();$pipe.Dispose()}
