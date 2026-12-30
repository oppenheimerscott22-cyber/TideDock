using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using TideDock.Panels;
using TideDock.Views;

namespace TideDock.Space;

// Only the numerical appearance of the desktop cards crosses the boundary.
// These values are snapshotted, not a dependency on the original renderer.
internal sealed record SpaceFinish(double Opacity,double Intensity) {
    internal static SpaceFinish? Read(string folder){
        try{
            if(SpaceLayout.ReadSmall(Path.Combine(folder,"settings.json")) is not {} raw)return null;
            using var document=JsonDocument.Parse(raw);
            var cfg=document.RootElement;
            double Number(string key,double fallback)=>cfg.TryGetProperty(key,out var e)&&e.TryGetDouble(out double n)&&double.IsFinite(n)
                ?Math.Clamp(n,0,1):fallback;
            if(cfg.TryGetProperty("widgetMaterialType",out var type)&&type.GetString()=="Acrylic")
                return new(Number("widgetOpacity",.2),Number("widgetMaterialIntensity",.60));
        }catch(JsonException){}catch(IOException){}catch(InvalidOperationException){}catch(UnauthorizedAccessException){}
        return null;
    }
}
internal sealed class SpaceMaterial {
    readonly SpaceFinish? settings;
    readonly SpaceLook look;
    readonly Brush night,day;
    internal SpaceMaterial(SpaceFinish? detected,SpaceLook style){
        look=style;
        settings=style.Surface switch{
            "亚克力" or "磨砂"=>new(style.Opacity/100d,style.Strength/100d),
            "原生亚克力"=>new(style.Opacity/100d,style.Strength/100d),
            "跟随"=>detected??new(.2,.60),_=>null
        };
        Brush Make(bool light)=>style.Surface=="纯色"?(light?Brushes.WhiteSmoke:
            CardSkin.Seal(new SolidColorBrush(Color.FromRgb(32,33,36)))):Coat(settings,light);
        night=Make(false);day=Make(true);
    }
    internal bool Liquid=>!SystemParameters.HighContrast&&
        (look.Surface=="液态玻璃"||look.Surface=="跟随"&&settings==null&&GlassMenu.Liquid);
    internal bool Light(int x,int y,int w,int h){
        if(SystemParameters.HighContrast)return false;
        if(look.Tone!="自动")return look.Tone=="浅色";
        if(look.Surface=="纯色")return false;
        if(settings!=null){
            try{return Equals(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",0),1);}
            catch{return false;}
        }
        var bits=QuickContrast.Sample(x,y,w,h);
        return bits.HasValue&&System.Numerics.BitOperations.PopCount(bits.Value)>=11;
    }
    internal GlassPane Pane(double scale,bool light=false){
        float blur=settings==null?IslandFinish.Blur:(float)(look.Surface=="磨砂"?18+32*settings.Intensity:8+20*Math.Clamp(settings.Intensity,0,1));
        bool native=look.Surface is "原生亚克力" or "跟随"&&!SystemParameters.HighContrast;
        return new(blur*(float)scale,topmost:false,shell:true,liquid:Liquid){
            Acrylic=native?new AcrylicProfile(light,settings!.Opacity,settings.Intensity):null
        };
    }
    static Brush Coat(SpaceFinish? finish,bool light){
        if(finish==null)return IslandFinish.Fill(!light,false);
        // Acrylic tint only. Ink and icons never inherit the surface alpha.
        byte Alpha(double strength)=>(byte)Math.Round(255*Math.Clamp(finish.Opacity,0,1)*
            (.34+.54*Math.Clamp(finish.Intensity,0,1))*strength);
        var top=light?Color.FromArgb(Alpha(1.04),249,249,249):Color.FromArgb(Alpha(1.04),34,34,34);
        var low=light?Color.FromArgb(Alpha(.95),238,238,239):Color.FromArgb(Alpha(.95),26,26,27);
        return CardSkin.Seal(new LinearGradientBrush(top,low,90));
    }
    static readonly Brush thinDark=CardSkin.Seal(new SolidColorBrush(Color.FromArgb(54,255,255,255)));
    static readonly Brush thinLight=CardSkin.Seal(new SolidColorBrush(Color.FromArgb(48,0,0,0)));
    internal Brush Rim(bool light)=>!look.Rim?Brushes.Transparent:settings!=null?(light?thinLight:thinDark):Liquid?CapsuleGlass.Rim:IslandFinish.Rim;
    internal Brush Fill(bool light)=>SystemParameters.HighContrast?CardSkin.Flat:Liquid?CapsuleGlass.Wash:light?day:night;
}
