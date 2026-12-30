using System.Buffers;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AI_Island.Services;

// The text of a custom-drawn strip already exists as correctly shaped glyphs.
// Keep those pixels, including diacritics, combining marks and karaoke tint.
// Only the ink is transferred; the desktop, player chrome and background are not.
internal sealed record LyricInk(BitmapSource Mask,double Height) {
    internal int Revision {get;init;}
    internal LyricInk? Translation {get;init;}
    // A single frozen primary mask, never a list of lines. Capture buffers
    // belong to the caller or pool and must not be retained here.
    static LyricInk? primary;
    static LyricInk Raster(byte[] data,int width,int rows,double height,bool reuse){
        var hash=new HashCode();
        hash.Add(width);hash.Add(rows);hash.AddBytes(data.AsSpan(0,width*rows*4));
        int revision=hash.ToHashCode();
        if(reuse && primary is {} last && last.Revision==revision && last.Height==height &&
           last.Mask.PixelWidth==width && last.Mask.PixelHeight==rows)return last;
        var mask=BitmapSource.Create(width,rows,96,96,PixelFormats.Pbgra32,null,data,width*4);
        mask.Freeze();
        var result=new LyricInk(mask,height){Revision=revision};
        if(reuse)primary=result;
        return result;
    }
    static LyricInk? locked;
    static nint lockedOwner;
    static byte[]? pattern;
    internal static void ReleaseFrames(){
        primary=locked=null;pattern=null;lockedOwner=0;bounds=default;
    }
    static LyricInk Row(byte[] data,int w,int y0,int y1,double height,nint owner){
        int left=w,right=-1,first=y1,last=y0;
        for(int y=y0;y<=y1;y++)for(int x=0;x<w;x++)
            if(data[(y*w+x)*4+3]>=55){
                left=Math.Min(left,x);right=Math.Max(right,x);
                first=Math.Min(first,y);last=Math.Max(last,y);
            }
        if(first<last){y0=Math.Max(y0,first-2);y1=Math.Min(y1,last+2);}
        if(right<left){left=0;right=w-1;}
        left=Math.Max(0,left-2);right=Math.Min(w-1,right+2);
        int width=right-left+1,h=y1-y0+1;
        Span<byte> signature=stackalloc byte[96*12];
        if(owner!=0){
            // Compare glyph occupancy rather than animated karaoke brightness.
            signature.Clear();
            for(int y=0;y<h;y++)for(int x=0;x<width;x++){
                if(data[((y+y0)*w+x+left)*4+3]<70)continue;
                int i=y*12/h*96+x*96/width;
                if(signature[i]<255)signature[i]++;
            }
            if(lockedOwner==owner && locked!=null && pattern!=null &&
               Math.Abs(locked.Mask.PixelWidth-width)<=6){
                int delta=0,total=0;
                for(int i=0;i<signature.Length;i++){
                    delta+=Math.Abs(signature[i]-pattern[i]);total+=signature[i]+pattern[i];
                }
                if(total>0 && delta<total*.18)return locked;
            }
        }
        var pixels=ArrayPool<byte>.Shared.Rent(width*h*4);
        try{
            for(int y=0;y<h;y++)Buffer.BlockCopy(data,((y0+y)*w+left)*4,pixels,y*width*4,width*4);
            var result=Raster(pixels,width,h,height,owner==0);
            if(owner!=0){lockedOwner=owner;pattern=signature.ToArray();locked=result;}
            return result;
        }finally{ArrayPool<byte>.Shared.Return(pixels,true);}
    }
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
    // Karaoke highlights change edge coverage. Keep both baselines and the
    // centre fixed while the same strip is repainted.
    static (nint owner,int w,int h,int l,int t,int r,int b,bool pair) bounds;
    internal static LyricInk? Extract(byte[] data,int w,int h,nint owner){
        if(w<2 || h<2 || (long)w*h*4!=data.Length)return null;
        int left=w,right=-1,top=h,bottom=-1,solid=0;
        int rows=0,blank=99,separation=0,split=0;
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
            if(rows>0 && blank>separation){separation=blank;split=y-blank/2;}
            rows++;blank=0;
        }
        if(solid<12 || rows<3 || solid>w*h*.50 || right<left)return null;
        left=Math.Max(0,left-2);top=Math.Max(0,top-2);
        right=Math.Min(w-1,right+2);bottom=Math.Min(h-1,bottom+2);
        bool pair=separation>=Math.Max(4,rows/12);
        if(pair && split-top>=9 && bottom-split>=9){
            var original=Row(data,w,top,split-1,27,0);
            var translation=Row(data,w,split,bottom,21,owner);
            return original with {Translation=translation};
        }
        var prev=bounds;
        if(prev.owner==owner && prev.w==w && prev.h==h &&
            Math.Abs(top-prev.t)<=2 && Math.Abs(bottom-prev.b)<=2){
            top=prev.t;bottom=prev.b;pair=prev.pair;
            if(Math.Abs(left-prev.l)<=2 && Math.Abs(right-prev.r)<=2){
                left=prev.l;right=prev.r;
            }
        }
        bounds=(owner,w,h,left,top,right,bottom,pair);
        int width=right-left+1,height=bottom-top+1,stride=width*4;
        if(width!=w || top!=0){
            for(int y=0;y<height;y++)Buffer.BlockCopy(data,((y+top)*w+left)*4,data,y*stride,stride);
        }
        return Raster(data,width,height,pair?58:30,true);
    }
}
