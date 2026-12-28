# Geometry regression tests. Uses no real tray window or pointer input.
param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$a=[reflection.assembly]::LoadFrom((Join-Path $AppPath 'TideDock.dll'))
$glass=$a.GetType('TideDock.Views.TrayGlass')
$flags=[reflection.bindingflags]'Static,NonPublic'
$method=$glass.GetMethod('Aligned',$flags)
$repair=$glass.GetMethod('RepairExtents',$flags)
$mask=$glass.GetMethod('IconRegion',$flags)
$copy=$glass.GetMethod('InputRegion',$flags)
$hit=$glass.GetMethod('CellAt',$flags)
$crop=$glass.GetMethod('IconCore',$flags)
$zoom=$a.GetType('TideDock.Views.TrayLens').GetMethod('ZoomBounds',$flags)
$smooth=$a.GetType('TideDock.Views.TrayLens').GetMethod('SmoothBounds',$flags)
$step=$a.GetType('TideDock.Native.DockMotionClock').GetMethod('Step',$flags)
$base=$crop.Invoke($null,@([Windows.Rect]::new(17,17,40,40),1.0))
foreach($hz in 60,90,120,144,165,240,300){
    $value=0.0;$width=16.0
    $dt=1000.0/$hz
    for($j=1;$j -le [math]::Ceiling(210/$dt);$j++){
        $value+=(1-$value)*$step.Invoke($null,@($dt))
        $bounds=$smooth.Invoke($null,@($base,40.0,$value,20))
        if($bounds.Width -le $width -or $bounds.Bottom -lt $base.Bottom-0.00001 -or $bounds.Top -gt $base.Top){throw "Subpixel motion stalled at $hz Hz"}
        if([math]::Abs($value-(1-[math]::Exp(-0.024*$dt*$j))) -gt 0.000001){throw "Timing differs at $hz Hz"}
        $width=$bounds.Width
    }
}
if($step.Invoke($null,@(1200.0)) -gt 0.3){throw 'Idle wake skipped the hover transition'}
'PASS: subpixel tray zoom and frame-rate-independent dock easing, 60 to 300 Hz'
$focus=$a.GetType('TideDock.Views.TideBar').GetMethod('DrawFocus',$flags)
Add-Type -Name Mask -Namespace TideDockQA -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("gdi32.dll")]public static extern bool PtInRegion(System.IntPtr r,int x,int y);
[System.Runtime.InteropServices.DllImport("gdi32.dll")]public static extern bool DeleteObject(System.IntPtr h);
[System.Runtime.InteropServices.DllImport("gdi32.dll")]public static extern System.IntPtr CreateRectRgn(int l,int t,int r,int b);
[System.Runtime.InteropServices.DllImport("gdi32.dll")]public static extern int CombineRgn(System.IntPtr d,System.IntPtr a,System.IntPtr b,int mode);
[System.Runtime.InteropServices.DllImport("gdi32.dll")]public static extern bool EqualRgn(System.IntPtr a,System.IntPtr b);
public static bool OnlyHotspot(System.IntPtr icons,System.IntPtr active,int x,int y){
    var delta=CreateRectRgn(0,0,0,0);
    var expected=x<0 || PtInRegion(icons,x,y)?CreateRectRgn(0,0,0,0):CreateRectRgn(x,y,x+1,y+1);
    try{return CombineRgn(delta,icons,active,3)!=0 && EqualRgn(delta,expected);}
    finally{DeleteObject(expected);DeleteObject(delta);}
}
'@
$masks=0;$frames=0;$layouts=0
foreach($dpi in 1.0,1.25,1.5,1.75,2.0,2.5,3.0,4.0){
  foreach($count in 15,17,18){
    $width=[int](234*$dpi);$height=[int]((34+40*[math]::Ceiling($count/5))*$dpi)
    [Windows.Rect[]]$grid=foreach($j in 0..($count-1)){
      [Windows.Rect]::new((17+($j%5)*40)*$dpi,(17+[Math]::Floor($j/5)*40)*$dpi,40*$dpi,40*$dpi)
    }
    $expected=$grid.Clone()
    $grid[8]=[Windows.Rect]::new(137*$dpi,57*$dpi,($width-137*$dpi),($height-57*$dpi))
    if($method.Invoke($null,@($grid,$width,$height,$dpi))){throw 'oversized native rectangle accepted raw'}
    if($repair.Invoke($null,@($grid,$width,$height,$dpi)) -ne 1 -or ($expected -join ';') -ne ($grid -join ';')){throw 'did not recover measured button 9'}
    foreach($bad in @([Windows.Rect]::Empty,[Windows.Rect]::new(137*$dpi,57*$dpi,40*$dpi,29*$dpi),
        [Windows.Rect]::new(130*$dpi,57*$dpi,97*$dpi,137*$dpi),$grid[7])){
      $grid[8]=$bad
      if($repair.Invoke($null,@($grid,$width,$height,$dpi)) -ne 0 -or $grid[8] -ne $bad){throw 'repair guessed a clipped/missing/shifted button'}
    }
  }
}
'PASS: 15/17/18 icon overflow bounds, expanded ninth tile, empty, clipped, shifted and duplicate controls'
foreach($dpi in 1.0,1.25,1.5,1.75,2.0,2.5,3.0,4.0){
 # Rasterize just the actual focus visual, without sampling any user windows.
 $visual=[Windows.Media.DrawingVisual]::new()
 $dc=$visual.RenderOpen()
 try{$focus.Invoke($null,@($dc,32.0,32.0,40.0,1.0,(40.0/55)))}finally{$dc.Close()}
 $n=[int](64*$dpi)
 $bitmap=[Windows.Media.Imaging.RenderTargetBitmap]::new($n,$n,96*$dpi,96*$dpi,[Windows.Media.PixelFormats]::Pbgra32)
 $bitmap.Render($visual)
 $pixels=[byte[]]::new(4*$n*$n)
 $bitmap.CopyPixels($pixels,4*$n,0)
 $lit=0
 for($i=0;$i -lt $pixels.Length;$i+=4){
   $alpha=$pixels[$i+3]
   if(!$alpha){continue}
   $lit++
   if($pixels[$i] -lt $alpha-1 -or $pixels[$i+1] -lt $alpha-1 -or $pixels[$i+2] -lt $alpha-1){throw 'dark focus pixels'}
   if([math]::Abs(($i/4)%$n-$n/2) -lt 11*$dpi -and
      [math]::Abs([math]::Floor($i/4/$n)-$n/2) -lt 11*$dpi){throw 'focus filled behind icon'}
 }
 if(!$lit){throw 'focus outline missing'}
 foreach($count in 1,4,7,18,19,20,21){
   $side=[int](40*$dpi)
   $edge=[int](17*$dpi)
   $w=[int]([math]::Min(5,$count)*$side+2*$edge)
   $h=[int]([math]::Ceiling($count/5)*$side+2*$edge)
   $cells=[Windows.Rect[]]@(for($j=0;$j -lt $count;$j++){
     [Windows.Rect]::new($edge+$side*($j%5),$edge+$side*[math]::Floor($j/5),$side,$side)
   })
   if(!$method.Invoke($null,@($cells,$w,$h,$dpi))){throw "valid grid rejected $dpi $count"}
   $layouts++
   $icons=$mask.Invoke($null,@($cells,$dpi))
   try{
     if(!$icons -or [TideDockQA.Mask]::PtInRegion($icons,6,6)){throw 'tray background leak'}
     if(!$hit.Invoke($null,@($cells,0,0)).IsEmpty){throw 'margin accepted as button'}
     foreach($c in $cells){
       $y=[int]($c.Y+$side/2)
       $cx=[int]($c.X+$side/2)
       $core=$crop.Invoke($null,@($c,$dpi))
       if($core.Left -ne $cx-8*$dpi -or $core.Right -ne $cx+8*$dpi -or
          $core.Top -ne $y-8*$dpi -or $core.Bottom -ne $y+8*$dpi){throw 'DWM sampled the native button surround'}
       if(![TideDockQA.Mask]::PtInRegion($icons,$cx,$y)){throw 'icon clipped'}
       if([TideDockQA.Mask]::PtInRegion($icons,$cx,$core.Bottom) -or
          [TideDockQA.Mask]::PtInRegion($icons,($core.Left-1),$y)){throw 'native plate exposed'}
       foreach($x in @([int]$c.Left,$cx,[int]($c.Right-1),-1)){
         if($x -ge 0 -and !$hit.Invoke($null,@($cells,$x,$y)).Equals($c)){throw 'wrong button at cell boundary'}
         $region=$copy.Invoke($null,@($icons,$x,$y))
         try{
           if(!$region -or ![TideDockQA.Mask]::OnlyHotspot($icons,$region,$x,$y)){throw 'hover exposed native fill or left a trail'}
           if($x -ge 0 -and ![TideDockQA.Mask]::PtInRegion($region,$x,$y)){throw 'missing native hit'}
           $masks++
         }finally{if($region){$null=[TideDockQA.Mask]::DeleteObject($region)}}
       }
     }
     foreach($pct in 5,20,35){
       foreach($progress in 0.0,0.1,0.3,0.5,0.8,1.0){
         $dst=$zoom.Invoke($null,@($core,[double]$side,$progress,$pct))
         if($dst.Bottom -lt $core.Bottom -or $dst.Top -gt $core.Top -or
            $dst.Left -gt $core.Left -or $dst.Right -lt $core.Right){throw 'original shows below lifted icon'}
         if($dst.Bottom-$dst.Top -ne $dst.Right-$dst.Left -or
            [Math]::Abs($dst.Right-$dst.Left-16*$dpi*(1+$progress*$pct/100)) -gt 0.501){throw 'wrong zoom'}
         if($progress -eq 1 -and $dst.Top -ge $core.Top){throw 'icon not lifted'}
         $frames++
       }
     }
   }finally{if($icons){$null=[TideDockQA.Mask]::DeleteObject($icons)}}
   if($method.Invoke($null,@($cells,$w,($h+12),$dpi))){throw 'unsettled layout accepted'}
   if($count -gt 1){
     $cells[0]=$cells[1]
     if($method.Invoke($null,@($cells,$w,$h,$dpi))){throw 'overlap accepted'}
   }
 }
}
"PASS tray: $layouts layouts at 8 scales, $masks native masks, $frames lens frames, transparent focus pixels, motion and overlap rejection"
