using System.Runtime.InteropServices;

namespace TideDock.Panels;

public sealed partial class DesktopPanel {
    long nextInkCheck;
    readonly HashSet<Grid> searchRows=new();
    static readonly Brush graphite=B("#080B10");
    static readonly Brush lightMark=B("#A0DDF5"),darkMark=B("#17689D");
    // Measure only a coarse grid inside the visible Start rectangle. The DC
    // is discarded on each pass. Never put a screenshot behind the controls.
    const int Columns=62,Rows=58;
    [DllImport("user32.dll")]static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")]static extern int ReleaseDC(nint hwnd,nint dc);
    [DllImport("user32.dll")]static extern nint WindowFromPoint(CursorPoint pt);
    [DllImport("gdi32.dll")]static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")]static extern nint CreateCompatibleBitmap(nint dc,int w,int h);
    [DllImport("gdi32.dll")]static extern nint SelectObject(nint dc,nint obj);
    [DllImport("gdi32.dll")]static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")]static extern int SetStretchBltMode(nint dc,int mode);
    [DllImport("gdi32.dll")]static extern bool StretchBlt(nint dest,int x,int y,int w,int h,nint from,int left,int top,int width,int height,uint op);
    [DllImport("gdi32.dll")]static extern uint GetPixel(nint dc,int x,int y);

    // Keep the current color near the crossover, so small changes in the
    // wallpaper or hover tint don't make labels alternate black and white.
    internal static bool DarkInk(int tone,bool wasDark)=>tone>=(wasDark?110:126);
    void RefreshStartInk(Bounds r,long now){
        nextInkCheck=now+850;
        int width=r.R-r.L,height=r.B-r.T;
        if(width<Columns || height<Rows || SystemParameters.HighContrast ||
           layers.Count==0 || !layers[0].Live || (!IsActive && WindowFromPoint(
              new CursorPoint{X=r.L+width/2,Y=r.T+height/2})!=handle))return;
        nint screen=GetDC(0);
        if(screen==0)return;
        nint dc=0,bitmap=0,old=0;
        try{
            dc=CreateCompatibleDC(screen);
            if(dc==0)return;
            bitmap=CreateCompatibleBitmap(screen,Columns,Rows);
            if(bitmap==0)return;
            old=SelectObject(dc,bitmap);
            if(old==0 || SetStretchBltMode(dc,4)==0 ||
               !StretchBlt(dc,0,0,Columns,Rows,screen,r.L,r.T,width,height,0x00CC0020))return;
            // Other panels can contain thousands of rows. Reuse the same
            // sample but only visit their realized search/address controls.
            if(page==1)Paint(stage);
            else foreach(var field in searchRows)Paint(field);
        }finally{
            if(old!=0)SelectObject(dc,old);
            if(bitmap!=0)DeleteObject(bitmap);
            if(dc!=0)DeleteDC(dc);
            ReleaseDC(0,screen);
        }
        int Tone(int x,int y){
            uint c=GetPixel(dc,x,y);
            return (int)((54*(c&255)+183*((c>>8)&255)+19*((c>>16)&255))>>8);
        }
        void Paint(DependencyObject node){
            if(node is UIElement u && !u.IsVisible)return;
            if(node is TextBlock or TextBox){
                if(node==message)return;
                var item=(FrameworkElement)node;
                if(item.ActualWidth<=0 || item.ActualHeight<=0)return;
                double cx=item.ActualWidth/2;
                if(item is not TextBlock{TextAlignment:TextAlignment.Center})cx=Math.Min(cx,30);
                Point pt=item.PointToScreen(new Point(cx,item.ActualHeight/2));
                int col=(int)((pt.X-r.L)*Columns/width),row=(int)((pt.Y-r.T)*Rows/height);
                if(col<1 || col>=Columns-1 || row<1 || row>=Rows-1)return;
                // Read above and below the glyphs, never the glyph fill.
                int tone=(Tone(col-1,row-1)+Tone(col+1,row-1)+Tone(col-1,row+1)+Tone(col+1,row+1))/4;
                var current=item is TextBlock label?label.Foreground:((TextBox)item).Foreground;
                bool black=DarkInk(tone,current is SolidColorBrush{Color.R:<128});
                Brush brush=black?graphite:Brushes.White;
                if(item is TextBlock text)text.Foreground=brush;
                else if(item is TextBox edit){
                    edit.Foreground=edit.CaretBrush=edit.SelectionTextBrush=brush;
                    edit.SelectionBrush=black?lightMark:darkMark;
                }
                return;
            }
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)Paint(VisualTreeHelper.GetChild(node,i));
        }
    }
}
