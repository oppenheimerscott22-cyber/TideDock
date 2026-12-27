using System.Buffers;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AI_Island.Services;

// The text of a custom-drawn strip already exists as correctly shaped glyphs.
// Keep those pixels, including diacritics, combining marks and karaoke tint.
// Only the ink is transferred; the desktop, player chrome and background are not.
internal sealed record LyricInk(BitmapSource Mask,double Height) {
    internal int Revision {get;init;}
    // Rasterize the player's already-shaped text once at the destination DPI.
    // Area coverage preserves small strokes and diacritics on reduction. The
    // result goes straight to an Image without an extra opacity-mask pass.
    internal BitmapSource Render(double dpi,Color ink){
        int sw=Mask.PixelWidth,sh=Mask.PixelHeight;
        double scale=Math.Min(370*dpi/sw,Height*dpi/sh);
        int w=Math.Max(1,(int)Math.Round(sw*scale)),h=Math.Max(1,(int)Math.Round(sh*scale));
        var pool=ArrayPool<byte>.Shared;
        var source=pool.Rent(sw*sh*4);
        var output=pool.Rent(w*h*4);
        try{
            Mask.CopyPixels(source,sw*4,0);
            double sx=(double)sw/w,sy=(double)sh/h;
            for(int y=0;y<h;y++){
                double top=y*sy,bottom=(y+1)*sy;
                int endY=Math.Min(sh,(int)Math.Ceiling(bottom));
                for(int x=0;x<w;x++){
                    double l=x*sx,r=(x+1)*sx,area=0;
                    int endX=Math.Min(sw,(int)Math.Ceiling(r));
                    for(int v=(int)top;v<endY;v++){
                        double fy=Math.Min(v+1,bottom)-Math.Max(v,top);
                        for(int u=(int)l;u<endX;u++)
                            area+=source[(v*sw+u)*4+3]*fy*(Math.Min(u+1,r)-Math.Max(u,l));
                    }
                    // A narrow shoulder suppresses the player's soft fringe
                    // without turning fine text into a thresholded silhouette.
                    int a=Math.Clamp((int)Math.Round((area/(sx*sy)-18)*255/219),0,255);
                    int i=(y*w+x)*4;
                    output[i]=(byte)((ink.B*a+127)/255);
                    output[i+1]=(byte)((ink.G*a+127)/255);
                    output[i+2]=(byte)((ink.R*a+127)/255);
                    output[i+3]=(byte)a;
                }
            }
            var bitmap=BitmapSource.Create(w,h,96*dpi,96*dpi,PixelFormats.Pbgra32,null,output,w*4);
            bitmap.Freeze();return bitmap;
        }finally{pool.Return(source,true);pool.Return(output,true);}
    }
    internal static LyricInk? Extract(byte[] data,int w,int h){
        if(w<2 || h<2 || (long)w*h*4!=data.Length)return null;
        int left=w,right=-1,top=h,bottom=-1,solid=0;
        int rows=0,blank=99,separation=0;
        for(int y=0;y<h;y++){
            int count=0;
            for(int x=0,i=y*w*4;x<w;x++,i+=4){
                int value=Math.Max(data[i],Math.Max(data[i+1],data[i+2]));
                // Black is the transparent backing of a PrintWindow render. Its
                // alpha is often 255 inside the DWM rectangle, 0 outside it.
                int a=value<12?0:Math.Min(255,((value-12)*5)/4);
                data[i]=data[i+1]=data[i+2]=data[i+3]=(byte)a;
                if(a<24)continue;
                left=Math.Min(left,x);right=Math.Max(right,x);
                top=Math.Min(top,y);bottom=y;
                count++;
            }
            solid+=count;
            if(count<2){blank++;continue;}
            if(rows>0)separation=Math.Max(separation,blank);
            rows++;blank=0;
        }
        if(solid<12 || rows<3 || solid>w*h*.50 || right<left)return null;
        left=Math.Max(0,left-2);top=Math.Max(0,top-2);
        right=Math.Min(w-1,right+2);bottom=Math.Min(h-1,bottom+2);
        int width=right-left+1,height=bottom-top+1,stride=width*4;
        if(width!=w || top!=0){
            for(int y=0;y<height;y++)Buffer.BlockCopy(data,((y+top)*w+left)*4,data,y*stride,stride);
        }
        var bitmap=BitmapSource.Create(width,height,96,96,PixelFormats.Pbgra32,null,data,stride);
        bitmap.Freeze();
        var key=new HashCode();
        key.Add(width);key.Add(height);key.AddBytes(data.AsSpan(0,stride*height));
        return new(bitmap,separation>=Math.Max(4,rows/12)?58:30){Revision=key.ToHashCode()};
    }
}
