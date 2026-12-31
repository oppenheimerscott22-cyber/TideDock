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
    public int RingCapacity {get;init;}
    public int RingScale {get;init;}=100;
    public bool SplitWheel {get;init;}=true;
    internal int Capacity=>RingCapacity==0?ItemsPerFan:RingCapacity;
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
        RingScale=Math.Clamp(RingScale,70,100),RingCapacity=RingCapacity is 8 or 10 or 12 or 14?RingCapacity:0,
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
        bool ring=Model.PreferRing, motionPage=page=="motion";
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
            var mat=new SpaceMaterial(Model.Finish,ring?draft with{Surface=draft.OrbitSurface}:draft);
            bool light=draft.Tone=="浅色"||draft.Tone=="自动"&&ink.Color.R<128;
            example.Background=mat.Fill(light);example.BorderBrush=mat.Rim(light);
            example.BorderThickness=new(!ring&&draft.CardOutline?1:0);
            example.CornerRadius=new(ring?28:Math.Min(28,draft.Corner));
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
        void Section(string label)=>In(list,Text(label,13,accent,true)).Margin=new(8,13,0,4);
        if(!motionPage){
            Section(ring?"圆环与扇面":"卡片与图标");
            Range("图标大小",18,36,1,draft.IconSize,"",x=>draft=draft with{IconSize=x});
            if(ring){
                Range("圆环直径",70,100,5,draft.RingScale,"%",x=>draft=draft with{RingScale=x});
                Options("扇面容量",SpaceLook.Densities,SpaceLook.Densities[(draft.Capacity-8)/2],
                    x=>draft=draft with{RingCapacity=8+2*Array.IndexOf(SpaceLook.Densities,x)});
                Options("圆环材质",SpaceLook.RingSurfaces,draft.OrbitSurface,x=>draft=draft with{OrbitSurface=x});
            }else{
                string[] density=["宽松","适中","紧凑","密集"];
                Options("排列密度",density,density[draft.Density],x=>draft=draft with{
                    RingCapacity=draft.Capacity,ItemsPerFan=8+2*Array.IndexOf(density,x)});
                string[] presets=["DeskBox 经典","潮汐液态","极简透明","自定义"];
                var preset=draft switch{
                    {Surface:"原生亚克力",Opacity:20,Strength:60}=>presets[0],
                    {Surface:"液态玻璃"}=>presets[1],
                    {Surface:"原生亚克力",Opacity:20,Strength:0}=>presets[2],_=>presets[3]};
                var custom=new StackPanel();
                var main=list;
                ComboBox? surface=null;Slider? opacity=null,strength=null;
                void Tune(){
                    bool tune=draft.Surface is "亚克力" or "磨砂" or "原生亚克力";
                    ((FrameworkElement)opacity!.Parent).Visibility=((FrameworkElement)strength!.Parent).Visibility=tune?Visibility.Visible:Visibility.Collapsed;
                }
                Options("材质预设",presets,preset,x=>{
                    custom.Visibility=x==presets[3]?Visibility.Visible:Visibility.Collapsed;
                    if(x==presets[3])return;
                    var chosen=x==presets[1]?draft with{Surface="液态玻璃"}:
                        draft with{Surface="原生亚克力",Opacity=20,Strength=x==presets[0]?60:0};
                    surface!.SelectedItem=chosen.Surface;opacity!.Value=chosen.Opacity;strength!.Value=chosen.Strength;
                    draft=chosen;Tune();
                });
                In(main,custom);list=custom;
                var title=local==null?"卡片材质":"当前卡片材质";
                var row=In(list,Sheet("46","* a"));In(row,SettingLabel(title));
                surface=In(row,Pick(title,SpaceLook.Surfaces,draft.Surface,x=>{
                    draft=draft with{Surface=x};Tune();PreviewStyle(true);
                }),0,1);
                opacity=Range("不透明度",20,100,1,draft.Opacity,"%",x=>draft=draft with{Opacity=x});
                strength=Range("模糊强度",0,100,1,draft.Strength,"%",x=>draft=draft with{Strength=x});
                Tune();custom.Visibility=preset==presets[3]?Visibility.Visible:Visibility.Collapsed;
                list=main;
                Range("卡片倒角",0,48,1,draft.Corner," DIP",x=>draft=draft with{Corner=x});
                Options("卡片描边",["无边","细边"],draft.CardOutline?"细边":"无边",x=>draft=draft with{CardOutline=x=="细边"});
            }
            if(local==null)Options("设置材质",SpaceLook.Surfaces,draft.HubSurface,x=>draft=draft with{HubSurface=x});
            Options("明暗",SpaceLook.Tones,draft.Tone,x=>draft=draft with{Tone=x});
            Section("文字");
            Options("字体",SpaceLook.Faces,draft.Typeface,x=>draft=draft with{Typeface=x});
            if(!ring)Options("卡片文字颜色",SpaceLook.Inks,draft.InkColor,x=>draft=draft with{InkColor=x});
            Options("文字阴影",["关闭","开启"],draft.Shadow?"开启":"关闭",x=>draft=draft with{Shadow=x=="开启"});
            Range("字号比例",90,120,5,draft.TextScale,"%",x=>draft=draft with{TextScale=x});
            Options("字重",["常规","加粗"],draft.Bold?"加粗":"常规",x=>draft=draft with{Bold=x=="加粗"});
        }
        if(motionPage||local!=null){
            if(motionPage){
                Section(ring?"贴边与翻页":"标签与分组");
                if(ring){
                    Options("贴边显示",["半圆","整环"],Model.FullAtEdge?"整环":"半圆",x=>{
                        Model.FullAtEdge=x=="整环";host.Ring?.AlignEdge();host.Save();});
                    Options("双层滚动",["开启","关闭"],draft.SplitWheel?"开启":"关闭",x=>draft=draft with{SplitWheel=x=="开启"});
                    In(list,Hint("开启时内圈切换分区、外圈翻文件；关闭后滚轮只切换分区，文件用翻页按钮。"));
                }else{
                    Options("滚轮切换分组",["开启","关闭"],Model.Wheel?"开启":"关闭",x=>{Model.Wheel=x=="开启";host.Save();});
                    Options("悬停切换标签",["开启","关闭"],Model.HoverSwitch?"开启":"关闭",x=>{Model.HoverSwitch=x=="开启";host.Save();});
                    In(list,Hint("拖标题到另一张卡片中央合并，拖出标签拆分。按住 Alt 拖动时只移动，不合并。"));
                }
            }
            Section("动画与悬停");
            Options("过渡",SpaceLook.Animations,draft.Transition,x=>draft=draft with{Transition=x});
            if(!ring)Options("滑入方向",SpaceLook.Directions,draft.Direction,x=>draft=draft with{Direction=x});
            Options("缓动",SpaceLook.Curves,draft.Easing,x=>draft=draft with{Easing=x});
            Range("动画时长",100,500,10,draft.Duration," ms",x=>draft=draft with{Duration=x});
            Range("靠近展开",25,500,25,draft.Hover," ms",x=>draft=draft with{Hover=x});
            Range("移开收起",100,800,10,draft.Leave," ms",x=>draft=draft with{Leave=x});
        }
        var foot=In(area,SettingsActions(),2);
        void Apply(SpaceLook? value){
            if(local==null){
                if(value==null){
                    var d=new SpaceLook();var old=Model.Look;
                    value=motionPage?old with{Duration=d.Duration,Hover=d.Hover,Leave=d.Leave,Transition=d.Transition,
                        Direction=d.Direction,Easing=d.Easing,SplitWheel=ring||old.SplitWheel}:
                        old with{IconSize=d.IconSize,Typeface=d.Typeface,TextScale=d.TextScale,Shadow=d.Shadow,Bold=d.Bold,
                            HubSurface=d.HubSurface,Tone=d.Tone};
                    if(!motionPage)value=ring?value with{OrbitSurface=d.OrbitSurface,RingScale=100,RingCapacity=10}:
                        value with{Surface=d.Surface,Opacity=d.Opacity,Strength=d.Strength,Corner=d.Corner,
                            CardOutline=false,InkColor=d.InkColor,RingCapacity=old.Capacity,ItemsPerFan=d.ItemsPerFan};
                }
                var resize=Model.Look.RingScale!=value.RingScale;
                host.ApplyLook(value);
                if(resize)host.Ring?.AlignEdge();
                return;
            }
            local.Individual=value?.Checked();host.Save();
            if(host.Cards.TryGetValue(local,out var card))card.ApplyLook();
            pendingLook=null;Render();Notify(value==null?"已恢复默认外观":"已更新 "+local.Active.Title);
        }
        In(foot,Btn(local==null?"应用更改":"仅应用到 "+local.Active.Title,()=>Apply(pendingLook??draft),true));
        example.Cursor=System.Windows.Input.Cursors.Hand;example.ToolTip="点击预览动效";
        example.MouseLeftButtonUp+=(_,_)=>PreviewStyle(true);
        In(foot,Btn("恢复默认",()=>Apply(null)));
        PreviewStyle(false);
    }
}
