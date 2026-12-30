#requires -Version 7.6
# No visible window, live apps, user order writes, network or focus changes.
param([string]$Dll=(Join-Path $PSScriptRoot '..\app\Island\AI-Island.dll'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
$a=[Reflection.Assembly]::LoadFrom((Get-Item $Dll).FullName)
$i=[Reflection.BindingFlags]'NonPublic,Public,Instance'
$s=[Reflection.BindingFlags]'NonPublic,Public,Static'
$w=[AI_Island.Views.IslandWindow]::new()
$t=$w.GetType()
$sample=$a.GetType('AI_Island.Services.AgentSample',$true)
function Field($name){,$t.GetField($name,$i).GetValue($w)}
function Call($name,[object[]]$values=@()){$t.GetMethod($name,$i).Invoke($w,$values)}
function Assert($test,$why){if(!$test){throw $why}}
function Seed([int]$n,[int]$seq=0){
    $rows=[Array]::CreateInstance($sample,$n)
    for($j=0;$j -lt $n;$j++){
        $rows[$j]=$sample.GetConstructors()[0].Invoke(@(('QA{0:00}' -f $j),"model-$seq",[DateTime]::UtcNow,[double](12+$j+$seq)))
    }
    $t.GetField('_other',$i).SetValue($w,$rows)
    Call 'RefreshFlow'
    $v=$w.Content
    $v.Measure([Windows.Size]::new($w.Width,44))
    $v.Arrange([Windows.Rect]::new(0,0,$w.Width,44))
    $v.UpdateLayout()
}
function Key($c){$c.Content.App}
function Dot($c){$t.GetMethod('IsDot',$s).Invoke($null,@($c))}
function CheckSlots {
    $clip=$w.FindName('Card').Child.Clip
    $end=0
    foreach($c in (Field '_cells')){
        $x=[Windows.Controls.Canvas]::GetLeft($c)
        Assert ($x -ge $end+11.9 -and $c.Width -gt 0 -and $c.IsHitTestVisible) "slot bounds $x after $end"
        Assert (!$clip.FillContains([Windows.Point]::new($x-6,22))) "seam $x"
        Assert ($clip.FillContains([Windows.Point]::new($x+$c.Width/2,22))) "hole $x"
        Assert ((Dot $c) -eq ($c.Width -le 36.1)) 'wrong template'
        $end=$x+$c.Width
    }
    Assert ($end -le $w.Width+.1) 'overflow'
}
$fit=$t.GetMethod('FitRail',$s)
foreach($width in 360,432,504,585,636,720,900,1024,1190,1440,1920,2560,3840){
    foreach($record in $false,$true){
        foreach($n in 1..45){
            $p=$fit.Invoke($null,@([double]$width,$record,[int]$n))
            $total=$p.Main+$p.Pitch*$p.Wide+$p.Dots*$p.DotPitch
            Assert ($total -le $width+.01 -and $p.Main -ge 90 -and $p.Pitch -ge 188 -and $p.Wide -ge 1 -and ($p.Wide -eq $n -or $p.DotPitch -ge 34)) "plan $width $n $p"
        }
    }
}
'PASS 1170 plans: portrait, wide, record on/off, 1..45 apps'
(Field '_ranks').Clear()
$work=$a.GetType('AI_Island.Views.IslandScreen').GetMethod('Primary',$s).Invoke($null,@())
$workWidth=$work.GetType().GetProperty('Width',$i).GetValue($work)
$max=$t.GetMethod('RailSize',$s).Invoke($null,@([double]$workWidth,$true)).Item3
Seed $max
CheckSlots
$before=@((Field '_cells')|ForEach-Object Content|ForEach-Object App)
Seed ($max+2)
CheckSlots
$cells=Field '_cells'
Assert ($cells.Count -eq $max+2 -and (Dot $cells[$max]) -and (Dot $cells[$max+1])) 'two arrivals should be two dots'
Assert (!(Dot $cells[0])) 'first disappeared'
$right=$cells[$max+1];$left=$cells[0]
Call 'ActivateDot' @($right.Tag)
Assert ((Dot $left) -and !(Dot $right)) 'right -> left swap'
CheckSlots
$t.GetField('_reflow',$i).SetValue($w,$true)
foreach($j in 0..40){
    $t.GetField('_morph',$i).SetValue($w,[double]($j/40))
    Call 'DrawSplit' @(1.0)
    $mask=$w.FindName('Card').Child.Clip
    Assert (!$mask.Bounds.IsEmpty -and $mask.Bounds.Left -ge -.01 -and $mask.Bounds.Right -le $w.Width+.01) "mask bounds $j"
    if($j -in 0,20,40){
        $seam=[Windows.Controls.Canvas]::GetLeft($cells[1])-6
        Assert ($mask.FillContains([Windows.Point]::new($seam,22)) -eq ($j -eq 20)) "neck phase $j"
    }
}
'PASS 41 liquid frames: separated, joined, separated'
Seed ($max+2) 22
Assert ((Dot $left) -and !(Dot $right) -and $right.Content.Summary -eq 'model-22') 'rate refresh changed selection'
Call 'ActivateDot' @($left.Tag)
Assert (!(Dot $left) -and (Dot $right)) 'left -> right swap'
CheckSlots
'PASS individual dots, both swap directions, hit testing and stable identity on model changes'
$origin=[Windows.Point]::new([Windows.Controls.Canvas]::GetLeft($right)+15,22)
Call 'PullCell' @($right,$origin,[double]0)
Assert ((Field '_cells')[0] -eq $right) 'dot left drag'
Call 'DropCell' @($false)
Assert ((Field '_cells')[$max+1] -eq $right) 'cancel drag must revert'
$origin=[Windows.Point]::new([Windows.Controls.Canvas]::GetLeft($left)+55,22)
Call 'PullCell' @($left,$origin,[double]($w.Width+40))
Assert ((Field '_cells')[$max+1] -eq $left) 'full right drag'
Call 'DropCell' @($false)
CheckSlots
Seed ([int][math]::Ceiling($workWidth/34)+2)
CheckSlots
$last=(Field '_cells')[-1]
Assert ((Key $last) -eq ':rail-more:') 'no overflow pager'
$dot=(Field '_cells')[-2]
Call 'ActivateDot' @($last.Tag)
Assert ((Field '_cells')[-2] -ne $dot) 'pager stuck'
CheckSlots
Seed 1
CheckSlots
Seed 0
Assert ((Field '_lobes').Count -eq 0 -and $w.FindName('AgentRail').Children.Count -eq 0 -and $w.FindName('Card').Width -eq 360) 'stale split'
'PASS bidirectional drag, capture cancel, extreme overflow and idle cleanup'

# Pin a late file arrival, even with a prior manual order and a full rail.
Seed ($max+3)
$ranks=Field '_ranks'
foreach($slot in (Field '_order')){$ranks.Add($slot)}
$ranks.Add('文件暂存')
$originalOrder=((Field '_order') -join '|')
$staged=(Field '_shelf').GetType().GetField('Staged',$i).GetValue((Field '_shelf'))
$staged.Add('X:\Test\draft.md')
Seed ($max+3)
$cells=Field '_cells'
$shelfCell=$cells[0]
Assert ((Key $shelfCell) -eq '文件暂存' -and !(Dot $shelfCell)) 'shelf lost to saved rank or overflow'
Assert ([math]::Abs([Windows.Controls.Canvas]::GetLeft($shelfCell)-(Field '_mainDraw')-12) -lt 1) 'not adjacent to main'
if($max -gt 1){
    Call ActivateDot @($cells[-1].Tag)
    Assert ($cells[0] -eq $shelfCell -and !(Dot $shelfCell)) 'dot swap displaced shelf'
}
$last=$cells[-1]
$origin=[Windows.Point]::new([Windows.Controls.Canvas]::GetLeft($last)+6,22)
Call PullCell @($last,$origin,[double]0)
Assert ($cells[0] -eq $shelfCell -and $cells[1] -eq $last) 'drag crossed reserved slot'
Call DropCell @($false)
Call PullCell @($shelfCell,[Windows.Point]::new(12,22),[double]($w.Width+40))
Assert ($null -eq (Field '_drag')) 'horizontal shelf drag tried to reorder'
$staged.Clear()
Seed ($max+3)
Assert (((Field '_order') -join '|') -eq $originalOrder -and $ranks[-1] -eq '文件暂存') 'saved app order changed'
'PASS pinned full-size shelf next to main, no displacement by ranks, overflow, dot activation or reordering'
