#requires -Version 7.6
# Synthetic mixed-DPI layout. Do not switch monitors, touch a real song, or persist a drag.
param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'))
$dll=Join-Path $AppPath 'Island\AI-Island.dll'
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$lib=[reflection.assembly]::LoadFrom((gi -LiteralPath $dll).FullName)
$i=[reflection.bindingflags]'NonPublic,Public,Instance'
$s=[reflection.bindingflags]'NonPublic,Public,Static'
$dock=[reflection.assembly]::LoadFrom((gi -LiteralPath (Join-Path $AppPath 'TideDock.dll')).FullName)
$screen=$lib.GetType('AI_Island.Views.IslandScreen',$true)
$rect=$screen.GetConstructors()[0]
$place=$screen.GetMethod('Host',$i)
$below=$screen.GetMethod('Below',$i)
$fraction=$screen.GetMethod('Fraction',$i)
$desk=$dock.GetType('TideDock.Native.Desk',$true).GetConstructors()[0]
$tray=$dock.GetType('TideDock.Native.TrayFlyout',$true).GetMethod('Place',$s)
function Assert($ok,$detail){if(!$ok){throw $detail}}
$land=$rect.Invoke(@(0,0,3840,2062,3840,2160,[uint32]144))
$portrait=$rect.Invoke(@(0,0,1440,2495,1440,2560,[uint32]96))
$anchor=$fraction.Invoke($land,@(2242.0,41.0))
$original=$place.Invoke($land,@($anchor,600.0,44.0))
$other=$place.Invoke($portrait,@($anchor,600.0,44.0))
Assert ($original.Left -eq 1792 -and $original.Top -eq 41 -and $original.Right -eq 2692 -and $original.Bottom -eq 107) '4K saved position'
Assert ($other.Left -eq 541 -and $other.Top -eq 49 -and $other.Right -eq 1141 -and $other.Bottom -eq 93) 'portrait restore'
$clamped=$place.Invoke($portrait,@($anchor,1380.0,44.0))
Assert ($clamped.Right -eq 1440 -and $clamped.Left -eq 60) 'wide strip bound'
Assert ($original.Equals($place.Invoke($land,@($anchor,600.0,44.0)))) 'percentages must not drift'
$checks=0
foreach($dpi in 96,120,144,168,192,216){
  $scale=$dpi/96.0
  $panel=$rect.Invoke(@(0,0,1440,2495,1440,2560,[uint32]$dpi))
  foreach($px in 0.0,720.0,1440.0){
    foreach($py in 0.0,2400.0,2559.0){
      $pref=$fraction.Invoke($panel,@($px,$py))
      $b=$place.Invoke($panel,@($pref,600.0,44.0))
      $cardbox=$below.Invoke($panel,@([int](($b.Left+$b.Right)/2),$b.Top,$b.Bottom,368.0,580.0))
      Assert ($b.Left -ge 0 -and $b.Right -le 1440 -and $b.Top -ge 0 -and $b.Bottom -le 2495) "strip $dpi $px $py"
      Assert ($cardbox.Left -ge 0 -and $cardbox.Right -le 1440 -and $cardbox.Top -ge 0 -and $cardbox.Bottom -le 2495 -and ($cardbox.Top -gt $b.Bottom -or $cardbox.Bottom -lt $b.Top)) "dropdown $dpi $px $py"
      $checks++
    }
  }
  foreach($left in 0,-1440,3840){
    $display=$desk.Invoke(@([intptr]::Zero,$left,-108,($left+1440),2452,$scale,($left -eq 0)))
    foreach($x in 0,720,1440){
      $width=[int](234*$scale); $height=[int](194*$scale)
      $barY=2452-[int](64*$scale)
      $pos=$tray.Invoke($null,@($display,($left+$x),$barY,$width,$height))
      Assert ($pos.Item1 -ge $left -and $pos.Item1+$width -le $left+1440 -and $pos.Item2+$height -eq $barY-[int](9*$scale)) "tray clamp $dpi $left $x"
      if($x -eq 720){Assert ([math]::Abs($pos.Item1+$width/2-$left-$x) -le .5) "tray centre $dpi"}
      $checks++
    }
  }
}
"PASS: 4K 150% -> portrait 100% -> 4K, wide strip recovery, $checks edge and tray cases"
$w=[AI_Island.Views.IslandWindow]::new();$t=$w.GetType()
$card=$lib.GetType('AI_Island.Services.MediaCard',$true)
$sample=$lib.GetType('AI_Island.Services.AgentSample',$true)
$w.Resources['CapsuleFace']=$lib.GetType('AI_Island.SuiteLink').GetMethod('CapsuleFace',$s).Invoke($null,@(0))
$w.Resources['LyricGap']=[Windows.Thickness]::new(0,0,25,0)
$t.GetField('_working',$i).SetValue($w,[guid[]]@([guid]::NewGuid()))
$sampleArray=[Array]::CreateInstance($sample,1);$sampleArray[0]=$sample.GetConstructors()[0].Invoke(@('Codex','GPT-5.5',[datetime]::UtcNow,15.5))
$t.GetField('_rates',$i).SetValue($w,$sampleArray)
$song=$card.GetConstructors()[0].Invoke(@('cloudmusic','海岸与潮汐　/　テスト','网易云音乐 · Démo',$true,$true,$true,$true,$null))
$w.FindName('TxtTime').Text='14:58';$w.FindName('TxtCenter').Text='12月27日  ·  星期日'
$t.GetMethod('SetMusic',$i).Invoke($w,@($song))
$v=$w.Content
$v.Measure([Windows.Size]::new($w.Width,44));$v.Arrange([Windows.Rect]::new(0,0,$w.Width,44));$v.UpdateLayout()

$centers=@{}
function Visit($node){
    if($node -is [Windows.Controls.TextBlock] -and $node.Text -and $node.RenderSize.Height -gt 0){
        $p=$node.TranslatePoint([Windows.Point]::new(0,0),$v)
        $centers[$node.Text]=$p.Y+$node.RenderSize.Height/2
    }
    for($j=0;$j -lt [Windows.Media.VisualTreeHelper]::GetChildrenCount($node);$j++){Visit ([Windows.Media.VisualTreeHelper]::GetChild($node,$j))}
}
Visit $v
foreach($key in '14:58','12月27日  ·  星期日'){
  Assert ($centers.ContainsKey($key) -and [math]::Abs($centers[$key]-22) -le .75) "center line: $key"
}
# The right column centers the rate and output status as one stack. Exercise
# both modes: two distinct rows with telemetry, one centered row without.
$speed=$centers['15.5 tok/s'];$status=$centers['正在输出']
Assert ($null -ne $speed -and $null -ne $status -and $speed -ge 9 -and $status -le 35 -and ($status-$speed) -ge 15) 'missing or overlapping telemetry rows'
Assert ([math]::Abs(($speed+$status)*.5-22) -le 1.25) 'telemetry stack not centered'
$cell=@($w.FindName('AgentRail').Children | Where-Object {$_.Content.App -eq 'Codex'})[0]
$saved=$cell.Content
$line=$saved.GetType().GetMethod('<Clone>$',$i).Invoke($saved,@())
$line.GetType().GetProperty('Usage',$i).SetValue($line,'')
$cell.Content=$line
$v.UpdateLayout();$centers.Clear();Visit $v
Assert (!$centers.ContainsKey('正在输出') -and $centers.ContainsKey('15.5 tok/s') -and [math]::Abs($centers['15.5 tok/s']-22) -le .75) 'single-line rate not centered'
$cell.Content=$saved
$v.UpdateLayout();$centers.Clear();Visit $v
'PASS: two-row agent telemetry, centered single-line fallback'
foreach($key in 'CODEX','海岸与潮汐　/　テスト'){
  Assert ($centers.ContainsKey($key) -and [math]::Abs($centers[$key]-12) -le .75) "row 1: $key"
}
foreach($key in 'GPT-5.5','网易云音乐 · Démo'){
  Assert ($centers.ContainsKey($key) -and [math]::Abs($centers[$key]-32) -le .75) "row 2: $key"
}
$lyric=$t.GetMethod('LyricAnchor',$i).Invoke($w,@())
$bx=$place.Invoke($portrait,@($anchor,914.0,44.0))
$cx=$t.GetMethod('MainCenter',$i).Invoke($w,@($bx,$portrait))
$popup=$below.Invoke($portrait,@($cx,$bx.Top,$bx.Bottom,368.0,580.0))
Assert ($cx -eq 527 -and $popup.Left+184 -eq $cx -and $popup.Top -eq 103) 'main popup not on main capsule'
# A saved rail order can put the player on either side of the agent.
# Check the actual music cell, never the first child or the user's rank file.
$railView=$w.FindName('AgentRail')
$musicCells=@($railView.Children|Where-Object {$_.Content.Song -eq $song -and $_.IsHitTestVisible -and $_.Visibility -eq 'Visible'})
Assert ($musicCells.Count -eq 1) 'expected a single active music capsule'
$musicCell=$musicCells[0]
$mid=$musicCell.TranslatePoint([Windows.Point]::new($musicCell.ActualWidth/2,22),$railView).X
$expected=if($mid -lt [Windows.Controls.Canvas]::GetLeft($cell)){-8}else{306}
Assert ($lyric.Item1 -eq $expected -and [math]::Abs($lyric.Item1+457-$mid) -le 0.75 -and $lyric.Item2 -eq 94) 'track centre / chain across gap'
"PASS: time, date, agent and music rows; main centre $cx, lyric centre $(841+$lyric.Item1), chain $(841+$lyric.Item1+$lyric.Item2)"

# Reproduce the incorrect WM_DPICHANGED write-back observed after a 150 -> 100 switch.
$recenter=$t.GetMethod('CenterOnPrimaryScreen',$i)
$extent=$t.GetField('_layoutWidth',$i)
foreach($logical in 600.0,914.0,1228.0){
    $extent.SetValue($w,$logical)
    foreach($ratio in (2/3),1.5,0.5,2.0,1.25){
        $w.Width=[math]::Round($logical*$ratio);$w.Height=[math]::Round(44*$ratio)
        $recenter.Invoke($w,@())
        Assert ($w.Width -eq $logical -and $w.Height -eq 44) "DPI write-back stuck at $($w.Width)x$($w.Height)"
    }
}
$rail=$t.GetMethod('RailSize',$s)
$count=0
foreach($pixels in 900,1080,1200,1440,1920,2160,2560,3840){
    foreach($dpi in 96,120,144,168,192,216,240){
        foreach($record in $true,$false){
            $available=$pixels*96.0/$dpi
            $plan=$rail.Invoke($null,@($available,$record))
            $limit=$plan.Item1;$core=$plan.Item2;$capacity=$plan.Item3
            foreach($tasks in 0,1,2,3,4,5,9){
                $n=[math]::Min($tasks,$capacity);$first=$core/2+14
                $pitch=[math]::Min($first,[math]::Floor(($limit-$core+$first)/[math]::Max(1,$n)))
                $width=$core+[math]::Max(0.0,$n*$pitch-$first)
                Assert ($width -le $available -and $pitch -ge 188 -and $capacity -ge 1) "rail: width=$pixels, dpi=$dpi, record=$record, tasks=$tasks"
                $count++
            }
        }
    }
}
"PASS: 15 stale size recoveries and $count rail plans (100%-250%, idle to nine tasks, with/without record)"

$cardBox=$w.FindName('Card')
$draw=$t.GetMethod('DrawSplit',$i)
foreach($color in [Windows.Media.Brushes]::Black,[Windows.Media.Brushes]::White){
    $w.FindName('GlassSheen').Background=$color
    foreach($span in 0.0,314.0){
        $t.GetField('_span',$i).SetValue($w,$span)
        $draw.Invoke($w,@(1.0))
        $v.Measure([Windows.Size]::new(600+$span,44));$v.Arrange([Windows.Rect]::new(0,0,600+$span,44));$v.UpdateLayout()
        $clip=$cardBox.Child.Clip
        foreach($corner in 0.0,285.0,298.0,599.0){
            foreach($y in 0.0,43.5){
                Assert (!$clip.FillContains([Windows.Point]::new($corner,$y))) "opaque corner: $corner $y"
            }
        }
        $bmp=[Windows.Media.Imaging.RenderTargetBitmap]::new([int](600+$span),44,96,96,[Windows.Media.PixelFormats]::Pbgra32)
        $bmp.Render($v)
        $stride=$bmp.PixelWidth*4; $raw=[byte[]]::new($stride*44)
        $bmp.CopyPixels($raw,$stride,0)
        foreach($px in 0,285,298,($bmp.PixelWidth-1)){
            foreach($y in 0,43){Assert ($raw[$y*$stride+4*$px+3] -eq 0) "shadow in corner: $px $y"}
        }
        Assert ($raw[$stride*22+4*143+3] -gt 0) 'missing glass'
    }
}
"PASS: light/dark split-capsule pixels and inner corners"
$cut=$dock.GetType('TideDock.Views.TrayGlyphs',$true).GetMethod('Cut',$s)
foreach($size in 16,20,24,28,32,40){
    foreach($background in 44,227){
        $pitch=$size+2;$raw=[byte[]]::new($pitch*$pitch*4)
        for($y=0;$y -lt $pitch;$y++){
            for($x=0;$x -lt $pitch;$x++){
                $value=if(($x -eq 4 -or $x -eq 5) -and $y -gt 2 -and $y -lt 14){0}elseif($x -eq 10 -and $y -gt 2 -and $y -lt 14){255}else{$background+($x+$y)%4}
                $index=4*($y*$pitch+$x)
                $raw[$index]=$raw[$index+1]=$raw[$index+2]=$value
            }
        }
        $params=[object[]]@($raw,$pitch,1,1,$size,0)
        $render=$cut.Invoke($null,$params)
        Assert ($params[5] -eq 33 -and $render[3] -eq 0 -and $render[4*($size*3+3)+3] -eq 255 -and $render[4*($size*3+9)+3] -eq 255) "tray matte $size/$background"
    }
}
"PASS: 12 tray mattes: white & black detail preserved, acrylic transparent"

$settle=$dock.GetType('TideDock.Views.TrayGlass',$true).GetMethod('SettleGrid',$s)
$locate=$dock.GetType('TideDock.Views.TrayGlyphs',$true).GetMethod('FindRows',$s)
$frames=0
foreach($scale in 1.0,1.25,1.5,1.75,2.0,2.5){
    $w=[int](234*$scale);$h=[int](194*$scale)
    foreach($shift in 2,7,14){
        $shifted=[int]($shift*$scale)
        $cells=[Windows.Rect[]]@(for($j=0;$j -lt 18;$j++){
            [Windows.Rect]::new((17+($j%5)*40)*$scale,(17+[math]::Floor($j/5)*40)*$scale+$shifted,40*$scale,40*$scale)
        })
        $extra=$settle.Invoke($null,@($cells,$w,$h,$scale))
        Assert ([math]::Abs($extra-$shifted) -le 1) "grid translation $scale/$shifted"
        $n=[int](16*$scale)
        foreach($actual in 0,[int]($extra/2),$extra){
            $raw=[byte[]]::new($w*$h*4)
            $p=[int]($cells[0].Left+($cells[0].Width-$n)/2)
            $q=[int]($cells[0].Top+($cells[0].Height-$n)/2)
            for($j=0;$j -lt $n;$j++){$raw[4*(($q+$actual+$j)*$w+$p+5)]=238}
            $found=$locate.Invoke($null,@($raw,$w,$cells,$scale,$extra))
            Assert ($found -eq $actual) "visual delta $actual measured $found"
            $frames++
        }
        $cells[0].Height=9
        Assert ($settle.Invoke($null,@($cells,$w,$h,$scale)) -eq 0) 'accepted clipped row'
    }
}
"PASS: $frames moving icon positions, incomplete rows rejected"
