using System.Runtime.InteropServices;
using Drawing=System.Drawing;

namespace TideDock.Views;

// Pick ink before showing the window. Only the area the card will occupy is
// sampled, reduced straight into 30 x 39 cells, once. Never recolour a live
// card in response to its own contents, an animation or a video behind it.
internal static class QuickContrast {
    [DllImport("user32.dll")]static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")]static extern int ReleaseDC(nint hwnd,nint dc);
    [DllImport("gdi32.dll")]static extern int SetStretchBltMode(nint dc,int mode);
    [DllImport("gdi32.dll")]static extern bool StretchBlt(nint dest,int dx,int dy,int dw,int dh,
        nint src,int sx,int sy,int sw,int sh,uint mode);

    internal static uint? Sample(int x,int y,int w,int h){
        var screen=GetDC(0);
        if(screen==0)return null;
        try{
            using var cells=new Drawing.Bitmap(30,39,Drawing.Imaging.PixelFormat.Format32bppRgb);
            using(var g=Drawing.Graphics.FromImage(cells)){
                var dc=g.GetHdc();
                try{
                    SetStretchBltMode(dc,4);
                    if(!StretchBlt(dc,0,0,30,39,screen,x,y,w,h,0x00CC0020))return null;
                }finally{g.ReleaseHdc(dc);}
            }
            int[] rows=[4,8,14,18,24,30,36];
            uint bits=0;
            for(int i=0;i<21;i++){
                int col=i%3,row=i/3;
                int cx=15+(row<4?9:11)*(col-1),cy=rows[row],total=0;
                for(int v=-1;v<=1;v++)for(int u=-2;u<=2;u++){
                    var p=cells.GetPixel(cx+u,cy+v);
                    total+=(54*p.R+183*p.G+19*p.B)>>8;
                }
                if(total>=15*126)bits|=1u<<i;
            }
            return bits;
        }catch(ExternalException){return null;}
        finally{ReleaseDC(0,screen);}
    }
}
