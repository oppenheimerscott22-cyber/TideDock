#requires -Version 7.6
# No real music commands. All writes go to a simulated library or to our own
# synthetic WPF media controls. Real-player tests remain strictly opt-in.
param([string]$Dll=(Join-Path $PSScriptRoot '..\app\Island\AI-Island.dll'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationFramework,PresentationCore,UIAutomationClient,UIAutomationTypes
$lib=[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Dll).Path)
$st=[Reflection.BindingFlags]'Static,Public,NonPublic'
$heart=$lib.GetType('AI_Island.Services.PlayerHeart',$true)
$bar=$lib.GetType('AI_Island.Services.NetEaseBar',$true)
$card=$lib.GetType('AI_Island.Services.MediaCard',$true)
function Check($value,$name){if(!$value){throw $name}}
function Label($text){$heart.GetMethod('ActionState',$st).Invoke($null,@($text))}
function MatchSong($text){$heart.GetMethod('CaptionMatches',$st).Invoke($null,@($text,$song))}
$song=$card.GetConstructors()[0].Invoke(@('QQMusic','A - B','Artist',$true,$true,$true,$true,$null))
Check ((MatchSong 'A - B - Artist - QQ音乐') -and (MatchSong 'Artist - A - B')) 'real caption rejected'
Check (!(MatchSong 'A - B - Artist 2') -and !(MatchSong 'B - Artist')) 'partial title/artist accepted'
Check (((Label '喜欢 (Ctrl+L)') -eq $false) -and ((Label '取消喜欢') -eq $true)) 'shortcut/state'
Check (((Label '添加到「我喜欢」（Ctrl+D）') -eq $false) -and ((Label '从“我喜欢”中移除') -eq $true)) 'QQ-style action pairs'
$split=$lib.GetType('AI_Island.Services.PlayerActivity',$true).GetMethod('CaptionSong',$st)
foreach($caption in 'A - B - Artist - QQ音乐','A - B - Artist - QQ 音乐','A - B - Artist'){
    $result=$split.Invoke($null,@('QQ 音乐',$caption))
    Check ($result.Item1 -eq 'A - B' -and $result.Item2 -eq 'Artist') 'QQ caption suffix changed song identity'
}
Check ($null -eq $split.Invoke($null,@('QQ 音乐','QQ音乐'))) 'app name is not a song'
Check (((Label 'Remove from Liked Songs') -eq $true) -and ((Label 'Save to Your Library') -eq $false)) 'English'
Check (($null -eq (Label '喜欢这张专辑')) -and ($null -eq (Label '我的喜欢歌单'))) 'playlist'
'PASS: exact current track, artist collision, localized action pairs, shortcuts, reject playlist'

Add-Type -TypeDefinition @'
using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

public static class HeartSpec {
    static void Assert(bool yes,string message){if(!yes)throw new Exception(message);}
    public static void Run<T,S>() where T:class where S:struct {
        var flags=BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public;
        var heart=typeof(T).DeclaringType;
        var route=heart.GetMethod("Route",flags);
        var kind=heart.GetNestedType("Kind",BindingFlags.NonPublic);
        S State(string name,bool liked=false,int win=0)=>(S)Activator.CreateInstance(typeof(S),
            Enum.Parse(kind,name),liked,(IntPtr)win,(uint)(win==0?0:61));
        int writes=0,sends=0,probes=0,window=71;
        bool selected=false,local=false,found=true,current=true,fail=false,replace=false,skip=false;
        T Probe(){
            ++probes;
            Func<bool> send=()=>{
                sends++;
                if(fail)return false;
                selected=!selected;
                if(replace)window++;
                if(skip)current=false;
                return true;
            };
            return !found?null:(T)Activator.CreateInstance(typeof(T),(IntPtr)window,61u,selected,"test",send);
        }
        S Library(bool? change){
            if(change.HasValue){writes++;local=change.Value;}
            return State("Local",local);
        }
        S Go(S? before,CancellationToken token=default){
            var values=new object[]{before,(Func<T>)Probe,(Func<T,bool>)(_=>current),(Func<bool?,S>)Library,token};
            return ((Task<S>)route.Invoke(null,values)).GetAwaiter().GetResult();
        }
        var off=State("Player",false,71);var on=State("Player",true,71);var unknown=State("Unconfirmed");
        var empty=State("Local");var saved=State("Local",true);
        Assert(Go(null).Equals(off) && writes==0 && sends==0,"read must be inert");
        Assert(Go(off).Equals(on) && sends==1 && writes==0,"add");
        Assert(Go(off).Equals(on) && sends==1,"stale empty button must not undo an external like");
        Assert(Go(on).Equals(off) && sends==2 && writes==0,"remove");
        found=false;
        Assert(Go(on).Equals(unknown) && writes==0,"no local delete for vanished player");
        Assert(Go(null).Equals(empty) && Go(empty).Equals(saved) && writes==1,"unsupported -> local");
        found=true;
        Assert(Go(saved).Equals(empty) && sends==2 && writes==2,"local delete never unlikes account");
        Assert(Go(empty).Equals(on) && sends==3 && writes==2,"player came back after local probe");
        fail=true;
        Assert(Go(on).Equals(unknown) && sends==4 && writes==2,"failed dispatch never falls through");
        fail=false; replace=true;
        Assert(Go(on).Equals(unknown) && sends==5 && writes==2,"wrong HWND cannot confirm");
        Assert(Go(on).Equals(unknown) && sends==5 && writes==2,"replaced window cannot send");
        replace=false;window=71;skip=true;
        Assert(Go(off).Equals(unknown) && sends==6 && writes==2,"track changed after send");
        Assert(Go(on).Equals(unknown) && sends==6 && writes==2,"stale track refused");
        found=false;
        Assert(Go(empty).Equals(unknown) && writes==2,"no local mutation on stale track");
        current=true;int count=probes;
        Assert(Go(empty,new CancellationToken(true)).Equals(unknown) && count==probes && writes==2,"cancelled");
        found=true;skip=false;selected=true;
        var pending=State("Background",false,71);
        Assert(Go(pending).Equals(on) && sends==6 && writes==2,"unread background heart already filled");
        selected=false;
        Assert(Go(pending).Equals(on) && sends==7 && writes==2,"background empty must target player");
        Assert(Go(on).Equals(off) && sends==8 && writes==2,"explicit remove after background confirmation");
        found=false;
        Assert(Go(pending).Equals(saved) && sends==8 && writes==3,"no native control before dispatch");
    }
}
'@
[HeartSpec].GetMethod('Run').MakeGenericMethod(
    $lib.GetType('AI_Island.Services.PlayerHeart+Transport',$true),
    $lib.GetType('AI_Island.Services.PlayerHeart+State',$true)).Invoke($null,@())
'PASS: real router, no double toggles/writes, cold fallback, reprobe, stale windows, song change, cancellation'

# Synthetic, bottom-up landmark buffers, never a desktop/player capture.
function Detect { $bar.GetMethod('Detect',$st).Invoke($null,@($buf,$width,$rows,$scale)) }
function Mark([int]$origin,[double]$dx,[double]$dy,[bool]$red=$false){
    $i=[int]((($cy-1-[Math]::Floor($dy*$scale))*$width+$origin+[Math]::Floor($dx*$scale))*4)
    if($red){$buf[$i]=61;$buf[$i+1]=55;$buf[$i+2]=248}
    else{$buf[$i]=$buf[$i+1]=$buf[$i+2]=138}
}
function Glyph($x,[bool]$filled){
    foreach($sign in -1,1){
        Mark $x (8.5*$sign) .5; Mark $x (5*$sign) 5.5; Mark $x (2*$sign) 7.5
    }
    Mark $x 0 8.5;Mark $x -8.8 -4;Mark $x -6 -8;Mark $x -2 -8
    Mark $x 33.5 0;Mark $x 49.5 2;Mark $x 38 7.5;Mark $x 43 7.5
    Mark $x 38 -1.5;Mark $x 40 1.5;Mark $x 16 -8 $true
    if($filled){
        for($dx=-4;$dx -le 4;$dx++){
            for($dy=-3;$dy -le 4;$dy++){
                foreach($px in -1,0,1){Mark ($x+$px) $dx $dy $true}
            }
        }
    }
}
foreach($scale in [double[]](1,1.25,1.5,1.75,2,2.5)){
    $width=[int](1200*$scale);$rows=[int](68*$scale);$cy=[int](40*$scale)
    $x=[int](217*$scale);$mid=[int]($width/2)
    foreach($bg in [byte[]](18,252)){
        $buf=[byte[]]::new($width*$rows*4);[Array]::Fill[byte]($buf,$bg)
        Glyph $x $false
        Check ($null -eq (Detect)) "missing transport accepted $scale"
        foreach($sign in -1,1){
            Mark $mid (14*$sign) 0 $true;Mark $mid (11*$sign) 12 $true
            Mark $mid (11*$sign) -12 $true;Mark $mid (49*$sign) 0;Mark $mid (55*$sign) 0
        }
        $a=Detect
        Check ($a -and !$a.Item3 -and [Math]::Abs($a.Item1-$x) -le 1) "empty $scale $bg"
        Glyph $x $true
        $a=Detect
        Check ($a -and $a.Item3) "filled $scale $bg"
        Glyph ($x+115) $true
        Check ($null -eq (Detect)) "duplicate $scale $bg"
    }
}
'PASS: NetEase footer detector, 100-250% scaling, dark/light, badges, no transport, duplicate rejection'

# Exercise UI Automation against a second STA with only our synthetic buttons.
$channel=[hashtable]::Synchronized(@{})
$space=[RunspaceFactory]::CreateRunspace()
$space.ApartmentState='STA';$space.ThreadOptions='ReuseThread';$space.Open()
$space.SessionStateProxy.SetVariable('chan',$channel)
$ui=[powershell]::Create();$ui.Runspace=$space
$null=$ui.AddScript({
    $ErrorActionPreference='Stop'
    $w=[Windows.Window]::new()
    $w.WindowStyle='None';$w.ResizeMode='NoResize';$w.ShowActivated=$false;$w.ShowInTaskbar=$false
    $w.Width=530;$w.Height=380;$w.Opacity=.01;$w.Title='Tide / transport test'
    $row=[Windows.Controls.StackPanel]::new();$row.Orientation='Horizontal';$row.VerticalAlignment='Bottom'
    $transport=[Windows.Controls.Button]::new();$transport.Content='暂停'
    $like=[Windows.Controls.Primitives.ToggleButton]::new();$like.Content='喜欢'
    $alt=[Windows.Controls.Button]::new();$alt.Content='Like song'
    $alt.add_Click({$alt.Content=if($alt.Content -eq 'Like song'){'Unlike song'}else{'Like song'}})
    foreach($v in $transport,$like,$alt){$v.Width=100;$v.Height=36;[void]$row.Children.Add($v)}
    $alt.Visibility='Collapsed'
    $w.Content=$row;$w.Show();$w.UpdateLayout()
    $chan.Handle=([Windows.Interop.WindowInteropHelper]::new($w)).Handle
    $timer=[Windows.Threading.DispatcherTimer]::new();$timer.Interval=[TimeSpan]::FromMilliseconds(20)
    $timer.add_Tick({
        if($chan.Stop){$timer.Stop();$w.Close();[Windows.Threading.Dispatcher]::ExitAllFrames();return}
        if($chan.Mode -ne $chan.Done){
            $transport.Visibility=if($chan.Mode -eq 'album'){'Collapsed'}else{'Visible'}
            $like.Visibility=if($chan.Mode -eq 'invoke'){'Collapsed'}else{'Visible'}
            $alt.Visibility=if($chan.Mode -in 'invoke','two'){'Visible'}else{'Collapsed'}
            $w.UpdateLayout();$chan.Done=$chan.Mode
        }
    })
    $timer.Start();[Windows.Threading.Dispatcher]::Run()
})
$job=$ui.BeginInvoke()
function ReadButton {
    $heart.GetMethod('Accessible',$st).Invoke($null,@($channel.Handle,[uint32]$PID,'QQMusic',[Func[bool]]{$true}))
}
function Mode($value){
    $channel.Mode=$value
    for($i=0;$i -lt 50 -and $channel.Done -ne $value;$i++){Start-Sleep -Milliseconds 24}
    Check ($channel.Done -eq $value) "mode $value"
}
try {
    for($i=0;$i -lt 100 -and !$channel.Handle -and !$job.IsCompleted;$i++){Start-Sleep -Milliseconds 20}
    if(!$channel.Handle){throw "mock UIA host failed: $($ui.Streams.Error)"}
    foreach($type in 'Toggle','Invoke'){
        Mode $type
        $first=ReadButton
        Check ($first -and !$first.Selected -and $first.Channel -eq $type) "find $type button"
        Check ($first.Send.Invoke()) "send $type"
        Start-Sleep -Milliseconds 150
        $next=ReadButton
        Check ($next -and $next.Selected) "$type readback"
        Check ($next.Send.Invoke()) "$type remove"
        Start-Sleep -Milliseconds 150
        $final=ReadButton
        Check ($final -and !$final.Selected) "$type restore"
    }
    Mode two;Check ($null -eq (ReadButton)) 'ambiguous player hearts'
    Mode album;Check ($null -eq (ReadButton)) 'unrelated album heart'
    'PASS: actual UIA TogglePattern + InvokePattern add/remove on test window, ambiguity and album rejected'
}finally{
    $channel.Stop=$true
    if(!$job.AsyncWaitHandle.WaitOne(1300)){$ui.Stop()}
    $ui.Dispose();$space.Dispose()
}
