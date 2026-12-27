using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TideDock.Native;
using static TideDock.Native.Win32;

namespace TideDock.Views;

// Only the verified Explorer overflow window is rendered. Neither the desktop
// nor the underlying windows are sampled. No images or icon names go to disk.
internal sealed class TrayGlyphs {
    [DllImport("user32.dll")]static extern bool PrintWindow(nint h,nint dc,uint flags);
    [DllImport("gdi32.dll")]static extern nint CreateRectRgn(int l,int t,int r,int b);
    [DllImport("gdi32.dll")]static extern int CombineRgn(nint dst,nint a,nint b,int mode);
    [DllImport("gdi32.dll")]static extern bool SetRectRgn(nint region,int l,int t,int r,int b);
    [DllImport("gdi32.dll")]static extern bool DeleteObject(nint h);
    readonly record struct Tile(Rect Cell,RECT Core,BitmapSource Image,byte[] Alpha);
    readonly Tile[] tiles;
    TrayGlyphs(Tile[] entries)=>tiles=entries;
    internal ImageSource? Find(Rect cell){
        foreach(var t in tiles)if(t.Cell==cell)return t.Image;
        return null;
    }
    internal TrayGlyphs? Rebase(Rect[] cells,double scale){
        if(cells.Length!=tiles.Length)return null;
        var next=new Tile[cells.Length];
        for(int i=0;i<next.Length;i++){
            var c=TrayGlass.IconCore(cells[i],scale);
            var old=tiles[i].Core;
            if(Math.Abs(c.Top-old.Top)>2 || Math.Abs(c.Left-old.Left)>2 ||
               c.Right-c.Left!=old.Right-old.Left)return null;
            next[i]=tiles[i] with {Cell=cells[i],Core=c};
        }
        return new TrayGlyphs(next);
    }
    // Derive the matte from each icon's own 1-pixel rim. A black glyph, white
    // glyph or intentionally coloured square is not a colour-key candidate.
    internal static byte[] Cut(byte[] pixels,int stride,int x,int y,int n,out int filled){
        int[] rim=new int[n*4];
        for(int i=0;i<n;i++){
            rim[4*i]=((y-1)*stride+x+i)*4;
            rim[4*i+1]=((y+n)*stride+x+i)*4;
            rim[4*i+2]=((y+i)*stride+x-1)*4;
            rim[4*i+3]=((y+i)*stride+x+n)*4;
        }
        int Median(int c){
            var sorted=Array.ConvertAll(rim,k=>pixels[k+c]);
            Array.Sort(sorted);return sorted[sorted.Length/2];
        }
        int b=Median(0),g=Median(1),r=Median(2);
        byte[] data=new byte[n*n*4];filled=0;
        for(int j=0;j<n;j++)for(int i=0;i<n;i++){
            int src=((y+j)*stride+x+i)*4,dst=(j*n+i)*4;
            int db=pixels[src]-b,dg=pixels[src+1]-g,dr=pixels[src+2]-r;
            int diff=Math.Max(Math.Abs(db),Math.Max(Math.Abs(dg),Math.Abs(dr)));
            if(diff<=7)continue;
            int a=Math.Min(255,(diff-7)*15);
            data[dst]=(byte)Math.Clamp(db+(b*a+127)/255,0,a);
            data[dst+1]=(byte)Math.Clamp(dg+(g*a+127)/255,0,a);
            data[dst+2]=(byte)Math.Clamp(dr+(r*a+127)/255,0,a);
            data[dst+3]=(byte)a;
            filled++;
        }
        return data;
    }
    static byte[]? Pixels(nint hwnd,RECT bounds,Func<nint,bool>? render){
        int w=bounds.Right-bounds.Left,h=bounds.Bottom-bounds.Top;
        if(w<=0 || h<=0 || w*h>2400000 || !IsWindowVisible(hwnd))return null;
        using var bm=new System.Drawing.Bitmap(w,h,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using(var g=System.Drawing.Graphics.FromImage(bm)){
            var dc=g.GetHdc();
            try{if(!(render?.Invoke(dc)??PrintWindow(hwnd,dc,2)))return null;}finally{g.ReleaseHdc(dc);}
        }
        var locked=bm.LockBits(new System.Drawing.Rectangle(0,0,w,h),System.Drawing.Imaging.ImageLockMode.ReadOnly,bm.PixelFormat);
        byte[] bytes=new byte[w*h*4];
        try{if(locked.Stride!=w*4)return null;Marshal.Copy(locked.Scan0,bytes,0,bytes.Length);}
        finally{bm.UnlockBits(locked);}
        return bytes;
    }
    // A warm open already has a precise contour. Check its opaque interior
    // instead of widening the cutouts every time the pane opens.
    internal bool Matches(nint hwnd,RECT bounds){
        var bytes=Pixels(hwnd,bounds,null);
        if(bytes==null)return false;
        int w=bounds.Right-bounds.Left;
        foreach(var t in tiles){
            int n=t.Core.Right-t.Core.Left,changed=0,seen=0;
            for(int y=0;y<n;y++)for(int x=0;x<n;x++){
                int src=(y*n+x)*4;
                if(t.Alpha[src+3]<250)continue;
                int dst=((t.Core.Top+y)*w+t.Core.Left+x)*4;
                seen++;
                if(Math.Abs(bytes[dst]-t.Alpha[src])>32 ||
                   Math.Abs(bytes[dst+1]-t.Alpha[src+1])>32 ||
                   Math.Abs(bytes[dst+2]-t.Alpha[src+2])>32)changed++;
            }
            if(changed>Math.Max(4,seen/6))return false;
        }
        return true;
    }
    // UI Automation and the native render can be a frame apart. Locate the
    // single common offset that contains the most ink across the entire grid.
    internal static int FindRows(byte[] pixels,int stride,Rect[] cells,double scale,int extra){
        if(extra<=0)return 0;
        int size=(int)Math.Round(16*scale);
        var rows=new int[size+extra];
        foreach(var cell in cells){
            var c=TrayGlass.IconCore(cell,scale);
            if(c.Left<1 || c.Bottom+extra>=pixels.Length/(stride*4) || c.Right>=stride || c.Top<1)return 0;
            for(int y=0;y<rows.Length;y++){
                int first=((c.Top+y)*stride+c.Left)*4;
                for(int x=0;x<size;x++){
                    int off=first+x*4;
                    if(Math.Abs(pixels[off]-pixels[first-4])>9 ||
                       Math.Abs(pixels[off+1]-pixels[first-3])>9 ||
                       Math.Abs(pixels[off+2]-pixels[first-2])>9)rows[y]++;
                }
            }
        }
        int best=0,left=0,right=0;
        for(int dy=0;dy<=extra;dy++){
            int total=0;
            for(int y=0;y<size;y++)total+=rows[dy+y];
            if(total>best){left=right=dy;best=total;}
            else if(total==best)right=dy;
        }
        return (left+right)/2;
    }
    internal static TrayGlyphs? Capture(nint hwnd,RECT bounds,Rect[] cells,double scale,int extra,Func<nint,bool> render){
        var bytes=Pixels(hwnd,bounds,render);
        if(bytes==null)return null;
        int w=bounds.Right-bounds.Left,h=bounds.Bottom-bounds.Top;
        int shift=FindRows(bytes,w,cells,scale,extra);
        var tiles=new List<Tile>(cells.Length);
        foreach(var cell in cells){
            var core=TrayGlass.IconCore(cell,scale);
            int n=core.Right-core.Left;
            if(core.Left<1 || core.Top<1 || core.Right>=w || core.Bottom+shift>=h)return null;
            var data=Cut(bytes,w,core.Left,core.Top+shift,n,out int filled);
            if(filled<3)continue;
            var bitmap=BitmapSource.Create(n,n,96,96,PixelFormats.Pbgra32,null,data,n*4);
            bitmap.Freeze();
            tiles.Add(new(cell,core,bitmap,data));
        }
        return tiles.Count==0?null:new(tiles.ToArray());
    }
    internal int Count=>tiles.Length;
    internal void Draw(DrawingContext dc,double progress){
        // Each icon rises slightly from its own centre. The backing glass and
        // the native hit grid never move, nor is any rectangular tile drawn.
        foreach(var t in tiles){
            var c=t.Core;
            var amount=1-Math.Pow(1-Math.Clamp(progress,0,1),3);
            var n=c.Right-c.Left;
            var size=n*(.74+.26*amount);
            dc.PushOpacity(Math.Min(1,amount*1.4));
            dc.DrawImage(t.Image,new Rect(c.Left+(n-size)/2,c.Top+(n-size)/2+(1-amount)*n*.48,size,size));
            dc.Pop();
        }
    }
    // In the resting state Explorer draws the live glyph, not the cached
    // texture. Use its outline instead of exposing a square of shell acrylic.
    internal nint Region(Rect[] cells,double scale){
        nint all=CreateRectRgn(0,0,0,0),row=CreateRectRgn(0,0,0,0);
        if(row==0 || all==0){if(row!=0)DeleteObject(row);if(all!=0)DeleteObject(all);return 0;}
        try{
            foreach(var cell in cells){
                var t=Array.Find(tiles,x=>x.Cell==cell);
                if(t.Alpha==null){
                    var c=TrayGlass.IconCore(cell,scale);
                    if(!SetRectRgn(row,c.Left,c.Top,c.Right,c.Bottom) || CombineRgn(all,all,row,2)==0)return 0;
                    continue;
                }
                int n=t.Core.Right-t.Core.Left;
                for(int y=0;y<n;y++){
                    for(int x=0;x<n;){
                        while(x<n && t.Alpha[4*(y*n+x)+3]<60)x++;
                        int start=x;
                        while(x<n && t.Alpha[4*(y*n+x)+3]>=60)x++;
                        if(start==x)break;
                        int top=t.Core.Top+y;
                        if(!SetRectRgn(row,t.Core.Left+start,top,t.Core.Left+x,top+1) || CombineRgn(all,all,row,2)==0)return 0;
                    }
                }
            }
            nint result=all;all=0;return result;
        }finally{DeleteObject(row);if(all!=0)DeleteObject(all);}
    }
}
