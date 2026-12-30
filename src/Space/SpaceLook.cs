using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using TideDock.Native;
using TideDock.Panels;
using TideDock.Views;

namespace TideDock.Space;

internal sealed record SpaceLook {
    public string Surface {get;init;}="原生亚克力";
    public string OrbitSurface {get;init;}="液态玻璃";
    public string HubSurface {get;init;}="液态玻璃";
    public int Corner {get;init;}=16;
    public bool Shadow {get;init;}
    public string InkColor {get;init;}="自动";
    public string Tone {get;init;}="自动";
    public int Opacity {get;init;}=20;
    public int Strength {get;init;}=60;
    public bool Rim {get;init;}=true;
    public bool CardOutline {get;init;}
    public string Typeface {get;init;}="默认";
    public int TextScale {get;init;}=100;
    public int IconSize {get;init;}=26;
    public int ItemsPerFan {get;init;}=10;
    internal static readonly string[] Densities=["宽松 · 8 项","适中 · 10 项","紧凑 · 12 项","密集 · 14 项"];
    internal int Density=>(ItemsPerFan-8)/2;
    internal int ColumnWidth=>Math.Max(IconSize+18,78-7*Density);
    public bool Bold {get;init;}
    public string Transition {get;init;}="滑入";
    public string Direction {get;init;}="下";
    public int Duration {get;init;}=210;
    public int Hover {get;init;}=75;
    public int Leave {get;init;}=280;
    public string Easing {get;init;}="自然";
    internal static readonly string[] RingSurfaces=["液态玻璃","柔光玻璃","亚克力","磨砂","纯色"];
    internal static readonly string[] Surfaces=["原生亚克力",..RingSurfaces,"跟随"];
    internal static readonly string[] Inks=["自动","象牙白","石墨黑","冰蓝","暖金"];
    internal static readonly string[] Faces=["默认","微软雅黑","等线","宋体","楷体","Segoe UI"];
    internal static readonly string[] Animations=["滑入","淡入","缩放","关闭"];
    internal static readonly string[] Directions=["左","右","上","下"];
    internal static readonly string[] Tones=["自动","浅色","深色"];
    internal static readonly string[] Curves=["柔和","自然","利落"];
    internal SpaceLook Checked()=>this with{
        OrbitSurface=RingSurfaces.Contains(OrbitSurface)?OrbitSurface:"液态玻璃",
        HubSurface=Surfaces.Contains(HubSurface)?HubSurface:"液态玻璃",
        InkColor=Inks.Contains(InkColor)?InkColor:"自动",Corner=Math.Clamp(Corner,0,48),
        Surface=Surfaces.Contains(Surface)?Surface:"原生亚克力",Tone=Tones.Contains(Tone)?Tone:"自动",
        Typeface=Faces.Contains(Typeface)?Typeface:"默认",Transition=Animations.Contains(Transition)?Transition:"滑入",
        Direction=Directions.Contains(Direction)?Direction:"下",Easing=Curves.Contains(Easing)?Easing:"自然",
        Opacity=Math.Clamp(Opacity,20,100),Strength=Math.Clamp(Strength,0,100),
        IconSize=Math.Clamp(IconSize,18,36),ItemsPerFan=ItemsPerFan is 8 or 10 or 12 or 14?ItemsPerFan:10,
        TextScale=Math.Clamp(TextScale,90,120),Duration=Math.Clamp(Duration,100,500),
        Hover=Math.Clamp(Hover,25,500),Leave=Math.Clamp(Leave,100,800)
    };
    static readonly Dictionary<string,FontFamily> Fonts=new(){
        ["微软雅黑"]=new("Microsoft YaHei UI, Microsoft YaHei"),
        ["等线"]=new("DengXian, Microsoft YaHei UI"),
        ["宋体"]=new("SimSun, Microsoft YaHei UI"),
        ["楷体"]=new("KaiTi, Microsoft YaHei UI"),
        ["Segoe UI"]=new("Segoe UI, Microsoft YaHei UI")
    };
    internal FontFamily Font=>Fonts.GetValueOrDefault(Typeface,CardSkin.Face);
    internal double Scale(double size)=>size*TextScale/100d;
    internal void Ink(TextBlock t,double size,bool title=false){
        if(Shadow&&!SystemParameters.HighContrast)t.Effect=new System.Windows.Media.Effects.DropShadowEffect{
            ShadowDepth=1,BlurRadius=3,Color=Colors.Black,Opacity=.55};
        t.FontFamily=Font;t.FontSize=Scale(size);
        t.FontWeight=Bold?FontWeights.Bold:title?FontWeights.SemiBold:FontWeights.Medium;
    }
    internal bool Motion=>Transition!="关闭"&&PanelEntrance.Enabled(GlassMenu.Motion);
    internal double Speed=>Duration/(double)PanelEntrance.DurationMs;
    internal double Power=>Easing=="柔和"?2:Easing=="利落"?4:3;
    internal double Remaining(double ms)=>Math.Pow(Math.Clamp(1-ms/Duration,0,1),Power);
    internal DoubleAnimation Tween(double a,double b,int ms)=>new(a,b,TimeSpan.FromMilliseconds(ms*Speed)){
        EasingFunction=new PowerEase{Power=Power,EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop
    };
    internal SpaceRect Start(SpaceRect r,Desk d){
        int distance=d.Px(18);
        if(Transition=="缩放"){
            var dx=(int)(r.W*.035);var dy=(int)(r.H*.035);
            return new(r.X+dx,r.Y+dy,r.W-2*dx,r.H-2*dy);
        }
        if(Transition!="滑入")return r;
        var x=Direction=="左"?-distance:Direction=="右"?distance:0;
        var y=Direction=="上"?-distance:Direction=="下"?distance:0;
        return r with{X=Math.Clamp(r.X+x,d.X,d.Right-r.W),Y=Math.Clamp(r.Y+y,d.Top,d.Bottom-r.H)};
    }
}

internal sealed partial class SpaceHost {
    internal SpaceMaterial RingMaterial {get;private set;}=null!;
    internal SpaceMaterial HubMaterial {get;private set;}=null!;
    void Materials(){
        var look=Model.Look;
        Material=new(Model.Finish,look with{Rim=look.CardOutline});
        RingMaterial=new(Model.Finish,look with {Surface=look.OrbitSurface});
        HubMaterial=new(Model.Finish,new SpaceLook{Surface=look.HubSurface});
    }
    internal void ApplyLook(SpaceLook look){
        Model.Look=look.Checked();
        Materials();
        Save();
        foreach(var w in Cards.Values)w.ApplyLook();
        Ring?.ApplyLook();
        Hub?.ApplyLook();
        Tell("已更新卡片和圆环的外观与动效");
    }
}

internal sealed partial class SpaceWindow {
    SpaceLook? pendingLook;
    internal void IconSettings()=>Page("look");
    internal void ApplyLook(){
        pendingLook=null;
        closeDelay.Interval=TimeSpan.FromMilliseconds(StyleChoice.Leave);
        UpdateGlass();Sample();Render();
    }
    void Looks(Grid area){
        var local=page=="individual"?Model.Focus:null;
        var draft=pendingLook??local?.Individual??Model.Look;
        var list=new StackPanel();
        var scroll=In(area,SettingsScroll(list),1);
        var example=In(area,new Border{Height=56,CornerRadius=new(12),BorderThickness=new(0),
            Margin=new(4,3,4,6),ClipToBounds=true,RenderTransformOrigin=new(.5,.5),
            OpacityMask=CardSkin.Seal(new LinearGradientBrush{StartPoint=new(0,0),EndPoint=new(1,0),
                GradientStops={new(Colors.Transparent,0),new(Colors.Black,.23),new(Colors.Black,.77),new(Colors.Transparent,1)}})});
        var sample=CardSkin.Text("我的文件   /   Tide Space   12:30",15);
        var samples=Row();samples.HorizontalAlignment=HorizontalAlignment.Center;
        var symbols=new[]{"\uE8B7","\uE8B9","\uE8A5"}.Select(code=>Glyph(code,draft.IconSize,ink)).ToArray();
        foreach(var glyph in symbols)samples.Children.Add(glyph);
        sample.Margin=new(10,0,0,0);samples.Children.Add(sample);example.Child=samples;
        void PreviewStyle(bool play){
            pendingLook=draft;
            var mat=new SpaceMaterial(Model.Finish,draft);
            bool light=draft.Tone=="浅色"||draft.Tone=="自动"&&ink.Color.R<128;
            example.Background=mat.Fill(light);example.BorderBrush=mat.Rim(light);
            example.BorderThickness=new(draft.CardOutline?1:0);
            example.CornerRadius=new(Math.Min(28,draft.Corner));
            sample.Foreground=light?Brushes.Black:Brushes.White;
            draft.Ink(sample,15,true);
            foreach(var glyph in symbols){
                glyph.FontSize=draft.IconSize;glyph.Width=draft.ColumnWidth;
                glyph.Foreground=sample.Foreground;glyph.TextAlignment=TextAlignment.Center;
            }
            example.BeginAnimation(OpacityProperty,null);example.RenderTransform=Transform.Identity;
            if(!play||!draft.Motion)return;
            example.BeginAnimation(OpacityProperty,draft.Tween(.85,1,210));
            if(draft.Transition=="缩放"){
                var zoom=new ScaleTransform();example.RenderTransform=zoom;
                zoom.BeginAnimation(ScaleTransform.ScaleXProperty,draft.Tween(.9,1,210));
                zoom.BeginAnimation(ScaleTransform.ScaleYProperty,draft.Tween(.9,1,210));
            }else if(draft.Transition=="滑入"){
                var offset=new TranslateTransform();example.RenderTransform=offset;
                bool vertical=draft.Direction is "上" or "下";
                offset.BeginAnimation(vertical?TranslateTransform.YProperty:TranslateTransform.XProperty,
                    draft.Tween(draft.Direction is "左" or "上"?-18:18,0,210));
            }
        }
        void Options(string title,string[] names,string chosen,Action<string> choose){
            var row=In(list,Sheet("46","* a"));
            In(row,SettingLabel(title));
            In(row,Pick(title,names,chosen,n=>{choose(n);PreviewStyle(true);},206),0,1);
        }
        Slider Range(string title,int min,int max,int step,int initial,string suffix,Action<int> change){
            var row=In(list,Sheet("46","96 * 86"));
            In(row,SettingLabel(title));
            var v=In(row,Text(initial+suffix,13,accent,true),0,2);
            v.HorizontalAlignment=HorizontalAlignment.Right;v.Margin=new(0,0,14,0);
            var bar=In(row,new Slider{Style=(Style)Controls["TideRange"],Foreground=accent,Background=rule,
                Minimum=min,Maximum=max,TickFrequency=step,SmallChange=step,LargeChange=step*2,
                IsMoveToPointEnabled=true,IsSnapToTickEnabled=true,Value=initial,VerticalAlignment=VerticalAlignment.Center,Margin=new(10,0,6,0)},0,1);
            System.Windows.Automation.AutomationProperties.SetName(bar,title);
            bar.ValueChanged+=(_,_)=>{var n=(int)Math.Round(bar.Value);v.Text=n+suffix;change(n);PreviewStyle(false);};
            return bar;
        }
        Slider? opacity=null,strength=null;
        void Enabled(){
            bool tune=draft.Surface is "亚克力" or "磨砂" or "原生亚克力";
            opacity!.IsEnabled=strength!.IsEnabled=tune;
        }
        void Section(string label){
            var t=In(list,Text(label,12.5,accent,true));t.Margin=new(8,15,0,4);
        }
        Section("01    应用与文件图标");
        Range("图标大小",18,36,1,draft.IconSize,"",x=>draft=draft with{IconSize=x});
        Options("排列密度",SpaceLook.Densities,SpaceLook.Densities[draft.Density],
            x=>draft=draft with{ItemsPerFan=8+2*Array.IndexOf(SpaceLook.Densities,x)});
        In(list,Hint("数量是圆环扇面每页的上限。卡片随密度调整间距，文件名字号独立设置。"));
        Section("02    玻璃与边缘");
        Options(local==null?"卡片材质":"当前卡片材质",SpaceLook.Surfaces,draft.Surface,x=>{
            if(x=="跟随"&&Model.Finish is {} source){
                opacity!.Value=Math.Round(100*source.Opacity);strength!.Value=Math.Round(100*source.Intensity);
            }
            draft=draft with{Surface=x};Enabled();
        });
        opacity=Range("不透明度",20,100,1,draft.Opacity,"%",x=>draft=draft with{Opacity=x});
        strength=Range("模糊强度",0,100,1,draft.Strength,"%",x=>draft=draft with{Strength=x});
        Enabled();
        if(local==null){
            Options("圆环材质",SpaceLook.RingSurfaces,draft.OrbitSurface,x=>draft=draft with{OrbitSurface=x});
            Options("设置材质",SpaceLook.Surfaces,draft.HubSurface,x=>draft=draft with{HubSurface=x});
        }
        In(list,Hint("跟随使用原生亚克力和关联参数。原生合成暂不可用时使用潮汐亚克力。倒角设为 0 即直角。"));
        Range("卡片倒角",0,48,1,draft.Corner," DIP",x=>draft=draft with{Corner=x});
        Options("明暗",SpaceLook.Tones,draft.Tone,x=>draft=draft with{Tone=x});
        Options("卡片描边",["无边","细边"],draft.CardOutline?"细边":"无边",x=>draft=draft with{CardOutline=x=="细边"});
        Section("03    文字");
        Options("字体",SpaceLook.Faces,draft.Typeface,x=>draft=draft with{Typeface=x});
        Options("卡片文字颜色",SpaceLook.Inks,draft.InkColor,x=>draft=draft with{InkColor=x});
        Options("文字阴影",["关闭","开启"],draft.Shadow?"开启":"关闭",x=>draft=draft with{Shadow=x=="开启"});
        Range("字号比例",90,120,5,draft.TextScale,"%",x=>draft=draft with{TextScale=x});
        Options("字重",["常规","加粗"],draft.Bold?"加粗":"常规",x=>draft=draft with{Bold=x=="加粗"});
        Section("04    动画与悬停");
        Options("过渡",SpaceLook.Animations,draft.Transition,x=>draft=draft with{Transition=x});
        Options("滑入方向",SpaceLook.Directions,draft.Direction,x=>draft=draft with{Direction=x});
        Options("缓动",SpaceLook.Curves,draft.Easing,x=>draft=draft with{Easing=x});
        Range("动画时长",100,500,10,draft.Duration," ms",x=>draft=draft with{Duration=x});
        Range("靠近展开",25,500,25,draft.Hover," ms",x=>draft=draft with{Hover=x});
        Range("移开收起",100,800,10,draft.Leave," ms",x=>draft=draft with{Leave=x});
        var foot=In(area,SettingsActions(),2);
        void Apply(SpaceLook? value){
            if(local==null){host.ApplyLook(value??new());return;}
            local.Individual=value?.Checked();host.Save();
            if(host.Cards.TryGetValue(local,out var card))card.ApplyLook();
            pendingLook=null;Render();Notify(value==null?"已恢复默认外观":"已更新 "+local.Active.Title);
        }
        In(foot,Btn(local==null?"应用到圆环和卡片":"仅应用到 "+local.Active.Title,()=>Apply(pendingLook??draft),true));
        example.Cursor=System.Windows.Input.Cursors.Hand;example.ToolTip="点击预览动效";
        example.MouseLeftButtonUp+=(_,_)=>PreviewStyle(true);
        In(foot,Btn("恢复默认",()=>Apply(null)));
        PreviewStyle(false);
    }
}
