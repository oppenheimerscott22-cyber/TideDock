#requires -Version 7.6
# Real FileSystemWatcher + WPF data templates, isolated synthetic inputs. Never open an app.
param([string]$Dll=(Join-Path $PSScriptRoot '..\app\Island\AI-Island.dll'),[string]$RenderTo,
    [ValidateSet('session.v3.jsonl','session.v1.jsonl','session.v12.ndjson','session.jsonl')][string]$Journal='session.v3.jsonl')
$ErrorActionPreference='Stop'
if([threading.thread]::CurrentThread.ApartmentState -ne 'STA'){throw 'Run with pwsh -STA'}
Add-Type -AssemblyName PresentationFramework
$a=[Reflection.Assembly]::LoadFrom((Get-Item -LiteralPath $Dll).FullName)
$inst=[Reflection.BindingFlags]'Instance,NonPublic,Public'
$stat=[Reflection.BindingFlags]'Static,NonPublic,Public'
$t=$a.GetType('AI_Island.Services.AgentActivityFeed',$true)
$sample=$a.GetType('AI_Island.Services.AgentSample',$true)
$wtype=$a.GetType('AI_Island.Views.IslandWindow',$true)
$dir=[IO.Directory]::CreateTempSubdirectory('Tide-Activity-').FullName
$cancel=[Threading.CancellationTokenSource]::new()
Add-Type @'
using System;
using System.Runtime.InteropServices;
public sealed class CaptureFeed<T> {
    public volatile T[] Last = Array.Empty<T>();
    public Action<T[]> Sink => v => Last = v;
}
public static class TestFrame {
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate nuint Pack([Out]byte[] dst,nuint size,byte[] src,nuint length,int level);
    public static byte[] Frame(string path,byte[] source){
        IntPtr mod=NativeLibrary.Load(path);
        try{
            var fn=Marshal.GetDelegateForFunctionPointer<Pack>(NativeLibrary.GetExport(mod,"ZSTD_compress"));
            var data=new byte[source.Length*2+1024];
            var n=fn(data,(nuint)data.Length,source,(nuint)source.Length,1);
            if(n>(nuint)data.Length)throw new Exception("Test frame too large");
            Array.Resize(ref data,(int)n);return data;
        }finally{NativeLibrary.Free(mod);}
    }
}
'@
function Check($ok,$msg){if(!$ok){throw "FAIL: $msg"}}
function Append($f,$j,$s){
    $j.timestamp=$start.AddSeconds($s).ToString('o')
    [IO.File]::AppendAllText($f,($j|ConvertTo-Json -Compress -Depth 10)+[Environment]::NewLine)
}
function WaitFeed($n){
    for($i=0;$i -lt 80;$i++){if($probe.Last.Count -eq $n){return}; Start-Sleep -Milliseconds 80}
    throw "Timeout waiting for $n clients, got $($probe.Last.App -join ',')"
}
function ActiveRows {
    $wtype.GetField('_other',$inst).SetValue($win,$probe.Last)
    [void]$wtype.GetMethod('RefreshFlow',$inst).Invoke($win,@())
    $win.FindName('AgentRail').Children | Where-Object IsHitTestVisible | ForEach-Object Content
}
function EncodeEvents($lines){
    $data=[Text.Encoding]::UTF8.GetBytes(($lines -join [char]10)+[char]10)
    if(Test-Path -LiteralPath $decoder){return ,([TestFrame]::Frame($decoder,$data))}
    return ,$data
}
try{
    $guid=[guid]::NewGuid().ToString()
    $cn="$dir\.workbuddy\projects\local\$guid.jsonl"
    $ai="$dir\.workbuddy-ai\projects\local\$guid.jsonl"
    $dsh="$dir\.dsh\sessions\project\session-$guid\$Journal"
    $decoder=Join-Path (Split-Path (Get-Item -LiteralPath $Dll).FullName) 'tools\libzstd.dll'
    if(Test-Path -LiteralPath $decoder){$dsh+='.zstd'}
    foreach($f in $cn,$ai,$dsh){[void][IO.Directory]::CreateDirectory((Split-Path $f))}
    $probe=[Activator]::CreateInstance([CaptureFeed[int]].GetGenericTypeDefinition().MakeGenericType($sample))
    $feed=$t.GetConstructors($inst)[0].Invoke(@("$dir"))
    $job=$t.GetMethod('Watch',$inst).Invoke($feed,@($probe.Sink,$cancel.Token))
    $app=[AI_Island.App]::new()
    $app.InitializeComponent()
    $win=[AI_Island.Views.IslandWindow]::new()
    $start=[DateTime]::UtcNow.AddSeconds(-18)
    foreach($f in $cn,$ai){Append $f @{type='message';role='user'} 0}
    Append $cn @{type='function_call';providerData=@{model='deepseek-v4.1-flash';requestModelName='auto';messageId='same';usage=@{outputTokens=130}}} 10
    Append $ai @{type='function_call';providerData=@{model='deepseek-v4.1-flash-sg';requestModelName='auto';messageId='same';rawUsage=@{completion_tokens=250}}} 10
    WaitFeed 2
    $cells=@(ActiveRows)
    Check ($probe.Last.Count -eq 2) 'same session UUID must remain two clients'
    if($cells.Count -ge 2){
        $local=$cells|Where-Object App -eq 'WorkBuddy 国内版'
        $intl=$cells|Where-Object App -eq 'WorkBuddy 国际版'
        Check ($local.Summary -eq 'deepseek-v4.1-flash' -and $local.Rate -eq '13 tok/s') 'CN model/rate'
        Check ($intl.Summary -eq 'deepseek-v4.1-flash-sg' -and $intl.Rate -eq '25 tok/s') 'AI model/rate'
        Check ($intl.CapsuleSummary -ne $local.CapsuleSummary) 'compact suffix visible'
    }
    $route=$wtype.GetMethod('AgentRoute',$stat)
    $cnRoute=$route.Invoke($null,@('WorkBuddy 国内版'))
    $aiRoute=$route.Invoke($null,@('WorkBuddy 国际版'))
    Check (($cnRoute.Item1 -join ',') -eq 'WorkBuddy-app,WorkBuddy' -and $cnRoute.Item2 -eq 'WorkBuddy.WorkBuddy') 'domestic routing'
    Check (($aiRoute.Item1 -join ',') -eq 'WorkBuddyAI-app,WorkBuddyAI' -and $aiRoute.Item2 -eq 'WorkBuddy.WorkBuddyAI') 'international routing'
    $ms=([datetimeoffset]$start).ToUnixTimeMilliseconds()
    $raw=EncodeEvents @(
       ('{"type":"turn/start","time":'+$ms+',"data":{}}'),
       ('{"type":"request/context","time":'+$ms+',"data":{"model":"deepseek-flash"}}'),
       ('{"type":"step/start","time":'+$ms+',"data":{}}')
    )
    [IO.File]::WriteAllBytes($dsh,$raw)
    WaitFeed 3
    $before=$probe.Last|Where-Object App -eq 'DSH'
    Check ($before.Model -eq 'deepseek-flash' -and $before.Speed -lt 0) 'DSH onset without a fake speed'
    $raw=EncodeEvents @(
       ('{"type":"assistant/message","time":'+($ms+10000)+',"data":{"message":{"id":"a","source":{"model":"deepseek-flash"}},"usage":{"outputTokens":320,"reasoningTokens":80}}}')
    )
    $cut=[int]($raw.Length/2)
    $file=[io.file]::Open($dsh,'Append','Write','ReadWrite')
    try{
        $file.Write($raw,0,$cut);$file.Flush()
        Start-Sleep -Milliseconds 320
        Check (($probe.Last|Where-Object App -eq 'DSH').Speed -lt 0) 'defer incomplete frame'
        $file.Write($raw,$cut,$raw.Length-$cut)
    }finally{$file.Dispose()}
    for($i=0;$i -lt 60 -and ($probe.Last|Where-Object App -eq 'DSH').Speed -lt 0;$i++){Start-Sleep -Milliseconds 80}
    Check (($probe.Last|Where-Object App -eq 'DSH').Speed -eq 32) 'DSH actual output, not reasoning twice'
    $cells=@(ActiveRows)
    "Simultaneous rail: "+(($cells|%{"$($_.App) $($_.Summary) $($_.Rate)"}) -join ' | ')
    if($cells.Count -ge 3){Check (($cells|Where-Object App -eq 'DSH').Rate -eq '32 tok/s') 'DSH WPF rate'}
    if($RenderTo){
        $card=$win.FindName('Card');$width=[int]$card.Width
        $win.Content.Measure([Windows.Size]::new($width,44))
        $win.Content.Arrange([Windows.Rect]::new(0,0,$width,44))
        $win.Content.UpdateLayout()
        $bm=[Windows.Media.Imaging.RenderTargetBitmap]::new(2*$width,88,192,192,[Windows.Media.PixelFormats]::Pbgra32)
        $bm.Render($card)
        $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new()
        $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bm))
        $output=[IO.File]::Create($RenderTo)
        try{$encoder.Save($output)}finally{$output.Dispose()}
    }
    Append $cn @{type='acp-terminal-state'} 11
    WaitFeed 2
    Check ($probe.Last.App -notcontains 'WorkBuddy 国内版' -and ($probe.Last|Where-Object App -eq 'WorkBuddy 国际版').Speed -eq 25) 'only domestic ends'
    $done=EncodeEvents @(('{"type":"turn/end","time":'+($ms+13000)+',"data":{}}'))
    [io.file]::AppendAllBytes($dsh,$done)
    WaitFeed 1
    Check ($probe.Last[0].App -eq 'WorkBuddy 国际版') 'only DSH ends'
    Append $ai @{type='abort'} 15
    WaitFeed 0
    Check (@(ActiveRows).Count -eq 0) 'all capsules withdrawn'
    "PASS: active edition split, exact window/app IDs, DSH $([io.path]::GetExtension($dsh)), partial write, independent finish"
}finally{
    $cancel.Cancel()
    if($job){[void]$job.Wait(2500)}
    $cancel.Dispose()
    $target=Get-Item -LiteralPath $dir -Force
    if($target.FullName -eq $dir -and $target.Parent.FullName -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and $target.Name.StartsWith('Tide-Activity-') -and !$target.LinkType){
        Remove-Item -LiteralPath $target.FullName -Recurse -Force
    }
}
