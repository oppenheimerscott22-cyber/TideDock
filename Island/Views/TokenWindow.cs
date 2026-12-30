using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Interop;
using AI_Island.Native;
using System.Windows.Shapes;
using System.Windows.Threading;
using System.Globalization;
using System.Text.Json;
using AI_Island.Services;
using static AI_Island.Services.LocalTokenStats;
using Path=System.IO.Path;

namespace AI_Island.Views;
public partial class TokenWindow : Window
{
    static TokenWindow? active;
    readonly DispatcherTimer outside=new(){Interval=TimeSpan.FromMilliseconds(20)};
    bool pressed,modal;
    nint panelHandle;
    void CheckClickAway(object? sender,EventArgs args){
        bool prior=pressed;
        pressed=PopupPageWindow.PointerDown();
        if(prior || !pressed || modal || !IsVisible || IsMouseCaptureWithin ||
           WindowState==WindowState.Minimized)return;
        if(PopupPageWindow.OutsideBranch(panelHandle))Close();
    }
    readonly DispatcherTimer timer=new(){ Interval=TimeSpan.FromMinutes(1) };
    readonly string[] periods=["过去 24 小时","近 7 天","近 30 天","近 90 天","全部时间"];
    readonly string[] palette=["#101725","#075B9A","#006D67","#3C4EB1","#6942A6","#5137AE","#843A16","#006055",
        "#354889","#304759","#762B64","#8D2F3D","#2F5B21"];
    readonly string[] colors=["DataPurple","InkAccent","DataOrange"];
    const string dim=InkTheme.KeyDim, white=InkTheme.KeyText;
    Report report=new([],0,0,0);
    Dictionary<string,double[]> rates=new();
    readonly string config=Path.Combine(Folder,"prices.json");
    const int AllAgents=-1,BothEditions=-2;
    int range=4,filter=AllAgents;
    bool money,busy;
    Usage[] rows=[];
    DateTime start;
    public static void Open(){
        if(active==null){
            active=new();
            Reanchor();
            active.Show();
            Reanchor();
        }
        if(active.WindowState==WindowState.Minimized)active.WindowState=WindowState.Normal;
        active.Activate();
    }
    internal static void Reanchor(){
        if(active is not {WindowState:WindowState.Normal} panel ||
           Application.Current?.Windows.OfType<IslandWindow>().FirstOrDefault() is not {IsVisible:true} island ||
           !Win32.GetWindowRect(new WindowInteropHelper(island).Handle,out var box))return;
        var screen=IslandScreen.Primary();
        panel.WindowStartupLocation=WindowStartupLocation.Manual;
        panel.MinWidth=Math.Min(760,Math.Max(1,screen.Width-12));
        panel.MinHeight=Math.Min(480,Math.Max(1,screen.Height-16));
        panel.Width=Math.Min(940,Math.Max(1,screen.Width-12));
        panel.Height=Math.Min(876,Math.Max(1,screen.Height-16));
        screen.Position(panel,screen.Below(island.MainCenter(box,screen),box.Top,box.Bottom,panel.Width,panel.Height));
    }
    internal TokenWindow(){
        InitializeComponent();
        GlassDrag.Attach(this);
        // Keep a distinct provider colour on both polarities of this page.
        string[] bright=["#FFFFFF","#95D8FF","#71E5CE","#A8BBFF","#E4C6FF","#CCBFFF","#FFCF99","#8EEBDD",
            "#BECFFF","#D2E2F2","#FFBEED","#FFB9C1","#CCEF9D"];
        var glass=(PopupGlass)Resources[typeof(PopupGlass)];
        for(int j=0;j<palette.Length;j++)
            glass.Accent("AgentInk"+j,(Color)ColorConverter.ConvertFromString(bright[j%bright.Length]),
                (Color)ColorConverter.ConvertFromString(palette[j]));
        HeroSlot.SizeChanged+=(_,_)=>FitHero();
        DpiChanged+=(_,_)=>Dispatcher.InvokeAsync(FitHero,DispatcherPriority.Loaded);
        try{if(File.Exists(config))rates=JsonSerializer.Deserialize<Dictionary<string,double[]>>(File.ReadAllBytes(config))!
            .Where(p=>p.Value is {Length:3} && p.Value.All(x=>x>=0&&double.IsFinite(x))).ToDictionary();}catch{}
        timer.Tick+=Refresh;
        Loaded+=(_,_)=>{timer.Start();Refresh(null,null);};
        outside.Tick+=CheckClickAway;
        IsVisibleChanged+=(_,_)=>{
            if(!IsVisible){outside.Stop();return;}
            panelHandle=new WindowInteropHelper(this).Handle;
            pressed=PopupPageWindow.PointerDown();
            outside.Start();
        };
        Closed+=(_,_)=>{outside.Stop();outside.Tick-=CheckClickAway;timer.Stop();active=null;};
        PreviewKeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Escape) Close();};
    }
    async void Refresh(object? sender,EventArgs? args){
        if(busy)return;
        busy=true;
        DshPath.IsEnabled=false;
        try{
            var progress=new Progress<string>(s=>{if(busy)Status.Text=s;});
            var data=await Task.Run(()=>Scan(((IProgress<string>)progress).Report));
            report=data;Render();
            Status.Text=$"本机 · {DateTime.Now:HH:mm:ss} 更新   /   {report.Sources} 份记录   /   打开时每分钟刷新"+(report.Errors>0?$"  ·  {report.Errors} 项未读取":"")
                +(report.DshStatus==""?"":"\n"+report.DshStatus);
            try{DshPath.ToolTip=DshJournal.Root(Home,Folder)+"\n选择会话根目录，实时胶囊将在一分钟内切换";}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException){DshPath.ToolTip="请重新选择 DSH 目录";}
        }catch(Exception e){Status.Text="读取未完成 · "+e.GetType().Name;}
        finally{busy=false;DshPath.IsEnabled=true;}
    }
    static Brush B(string hex)=>new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    static TextBlock T(string value,double size=14,string color=white,bool bold=false){
        var label=new TextBlock{Text=value,FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,
            TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center,ToolTip=value};
        label.SetResourceReference(TextBlock.ForegroundProperty,color);
        return label;
    }
    Brush Tone(string key)=>InkTheme.Res(this,key,Colors.Gray);
    static string Short(double x)=>x>=1e9?$"{x/1e9:0.##}B":x>=1e6?$"{x/1e6:0.##}M":x>=1000?$"{x/1e3:0.##}K":x.ToString("N0");
    string Amount(double v)=>money?"US$"+v.ToString("N2",CultureInfo.InvariantCulture):Short(v);
    double[] Parts(Usage r){
        double[] nums=[r.Input,r.Cache,r.Output];
        if(!money)return nums;
        if(!rates.TryGetValue(r.Model,out var p))return [0,0,0];
        return [nums[0]*p[0]/1e6,nums[1]*p[1]/1e6,nums[2]*p[2]/1e6];
    }
    double Value(Usage r)=>money?Parts(r).Sum():r.Total;
    bool Known(IEnumerable<Usage> r)=>!money||r.Any(x=>rates.ContainsKey(x.Model));
    static DateTime Local(Usage r)=>DateTimeOffset.FromUnixTimeSeconds(r.Hour*3600).LocalDateTime;
    static int Sessions(IEnumerable<Usage> r)=>r.Select(x=>(x.Agent,x.Session)).Distinct().Count();
    void Menu(Button b,IEnumerable<string> names,int selected,Action<int> change){
        var menu=new ContextMenu{PlacementTarget=b,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
        int idx=0;
        foreach(var name in names){
            int k=idx++;var item=new MenuItem{Header=name,IsChecked=selected==k,Padding=new Thickness(9,5,9,5)};
            item.Click+=(_,_)=>{change(k);Render();};menu.Items.Add(item);
        }
        GlassDrag.ShowChoices(b,menu,b==Period?"时间范围":"智能体");
    }
    void ChooseTime(object sender,RoutedEventArgs e)=>Menu(Period,periods,range,i=>range=i);
    // The combined choice is a filter, never an additional usage record.
    static string FilterName(int id)=>id switch{
        AllAgents=>"全部智能体",BothEditions=>"WorkBuddy 合计",_=>LocalTokenStats.Agents[id]
    };
    void ChooseAgent(object sender,RoutedEventArgs e){
        int[] choices=[AllAgents,BothEditions,..Enumerable.Range(0,LocalTokenStats.Agents.Length)];
        Menu(Provider,choices.Select(FilterName),Array.IndexOf(choices,filter),i=>filter=choices[i]);
    }
    void Switch(object sender,RoutedEventArgs e){money=!money;Render();}
    // Reflow at the final font size instead of downscaling a rendered label.
    void FitHero(){
        if(HeroSlot.ActualWidth<=0 || HeroSlot.ActualHeight<=0)return;
        var face=new Typeface(Hero.FontFamily,Hero.FontStyle,Hero.FontWeight,Hero.FontStretch);
        double dpi=VisualTreeHelper.GetDpi(Hero).PixelsPerDip;
        var text=new FormattedText(Hero.Text,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,
            face,49,Hero.Foreground,null,TextFormattingMode.Display,dpi);
        int size=49;
        while(size>16 && (text.Width>HeroSlot.ActualWidth-2 || text.Height>HeroSlot.ActualHeight))
            text.SetFontSize(--size);
        Hero.FontSize=size;
    }
    void Render(){
        Period.Content=periods[range]+"  ▾";Provider.Content=FilterName(filter)+"  ▾";
        Mode.Content=money?"看 Token":"API 估算";
        var now=DateTime.Now;
        start=range==0?now.Date.AddHours(now.Hour-23):range==4?DateTime.MinValue:now.Date.AddDays(1-new[]{1,7,30,90}[range]);
        var period=report.Rows.Where(r=>Local(r)>=start&&Local(r)<=now).ToArray();
        rows=filter switch{
            AllAgents=>period,
            BothEditions=>period.Where(r=>IsBuddy(r.Agent)).ToArray(),
            _=>period.Where(r=>r.Agent==LocalTokenStats.Agents[filter]).ToArray()
        };
        var total=rows.Sum(Value);
        var shareBase=filter<0?total:period.Sum(Value);
        int missing=rows.Where(r=>!rates.ContainsKey(r.Model)).Select(r=>r.Model).Distinct().Count();
        bool has=rows.Length>0&&Known(rows);
        Hero.Text=has?Amount(total):"—";
        FitHero();
        Hero.ToolTip=has?total.ToString(money?"N2":"N0"):"暂无可统计记录";
        Meta.Text=$"{Sessions(rows)} 个会话  ·  "+(money?"API 估算，非账单"+(missing>0?$" · {missing} 个模型未计价":""):"处理的 Token");
        if(FilterName(filter)==DshJournal.App && report.DshStatus!=""){
            Meta.Text=report.DshStatus;
            Hero.ToolTip=report.DshStatus;
        }
        Agents.Children.Clear();
        for(int j=0;j<LocalTokenStats.Agents.Length;j++){
            var name=LocalTokenStats.Agents[j];
            var part=rows.Where(r=>r.Agent==name).ToArray();
            if(filter>=0 && j!=filter)continue;
            if(filter==BothEditions && !IsBuddy(name))continue;
            if(filter==AllAgents && name!="Codex" && !report.Rows.Any(r=>r.Agent==name))continue;
            var line=new DockPanel();
            var v=part.Sum(Value);
            var amt=T(part.Length==0?"暂无记录":Known(part)?Amount(v):"未定价",15,part.Length>0?white:dim,true);
            DockPanel.SetDock(amt,Dock.Right);line.Children.Add(amt);
            var label=T("●  "+name+"   ",15,"AgentInk"+(j%palette.Length),true);
            label.ToolTip=filter<0?"只看 "+name:"返回全部智能体";
            line.Children.Add(label);line.Children.Add(T(part.Length==0?"":$"{Sessions(part)} 个会话",12,dim));
            var caption=part.Length==0?(report.Rows.Any(x=>x.Agent==name)?"当前时段没有记录":"未找到带 Token 数的本机记录"):
                (shareBase>0&&Known(part)?$"占{(filter==BothEditions?"两版合计":money?"总费用":"总用量")} {v/shareBase:P1}   ·   ":"")+$"{part.Sum(r=>r.Total):N0} Token";
            var detail=new StackPanel();
            detail.Children.Add(line);detail.Children.Add(T("     "+caption,12,dim));
            int index=j;
            var pick=new Button{Style=(Style)FindResource("AgentRow"),Content=detail};
            System.Windows.Automation.AutomationProperties.SetName(pick,filter<0?"只看 "+name:"返回全部智能体");
            pick.Click+=(_,_)=>{filter=filter==index?AllAgents:index;Render();};
            Agents.Children.Add(pick);
        }
        Totals.Children.Clear();Bar.Children.Clear();Bar.ColumnDefinitions.Clear();Legend.Children.Clear();
        string[] titles=["处理的 Token","缓存输入","未缓存输入","输出"];
        long[] values=[rows.Sum(r=>r.Total),rows.Sum(r=>r.Cache),rows.Sum(r=>r.Input),rows.Sum(r=>r.Output)];
        for(int j=0;j<4;j++){
            var cell=new StackPanel();cell.Children.Add(T(titles[j],13,dim));
            var txt=T(rows.Length==0?"—":Short(values[j]),23,white,true);
            txt.ToolTip=values[j].ToString("N0");cell.Children.Add(txt);Totals.Children.Add(cell);
        }
        LegendTitle.Text=money?"按类型统计的费用":"按类型统计的 Token";
        for(int j=0;j<3;j++){
            double value=rows.Sum(r=>Parts(r)[j]);
            Bar.ColumnDefinitions.Add(new(){Width=new GridLength(value,GridUnitType.Star)});
            var seg=new Border{Background=Tone(colors[j]),ToolTip=total>0?$"{value/total:P2}":null};
            Grid.SetColumn(seg,j);if(value>0)Bar.Children.Add(seg);
            Legend.Children.Add(T("●  "+new[]{"未缓存输入","缓存读取","输出"}[j]+"  "+(has?Amount(value):"—")+"       ",13,colors[j],true));
        }
        Hint.Text=money?"仅含已定价模型 · 单价按每百万 Token":"悬停数值查看完整用量";
        Table.Children.Clear();
        Line(["智能体","模型","会话","未缓存输入","缓存输入","输出",money?"估算费用":"总 Token"],true);
        foreach(var g in rows.GroupBy(x=>(x.Model,x.Agent)).OrderByDescending(g=>g.Sum(Value))){
            Line([g.Key.Agent,g.Key.Model,Sessions(g).ToString(),g.Sum(r=>r.Input).ToString("N0"),g.Sum(r=>r.Cache).ToString("N0"),g.Sum(r=>r.Output).ToString("N0"),Known(g)?Amount(g.Sum(Value)):"未定价"],false);
        }
        var ag=AccountResetService.Antigravity;
        var acc=ag.Accounts.FirstOrDefault(a=>a.AccountKey==ag.CurrentKey);
        var q=acc?.Windows.FirstOrDefault(w=>w.UsedPercent!=null);
        var agState=report.Rows.Any(x=>x.Agent=="Antigravity")?"已读取本机用量":report.AgFiles>0?"有会话库，未找到带用量的转录记录":"暂无带 Token 的本机记录";
        Notes.Text="仅统计本机可读的用量记录，缓存输入只计一次。额度、上下文占用和实时速率不折算为 Token。";
        if(filter==BothEditions || rows.Any(r=>IsBuddy(r.Agent)))Notes.Text+="\nWorkBuddy 国内版和国际版分别统计，子任务计入所属版本的主会话。筛选「WorkBuddy 合计」可对比两版。";
        if(rows.Any(r=>r.Agent==DshJournal.App))Notes.Text+="\nDSH 按会话结构识别用量，继承的消息按 ID 去重。同一会话优先读取最高版本。";
        else if(FilterName(filter)==DshJournal.App && !report.Rows.Any(r=>r.Agent==DshJournal.App))
            Notes.Text+="\nDSH 读取含实际用量的 JSONL 会话（含 Zstandard、GZip）。自定义路径请点下方「DSH 目录」。";
        if(ByteClients.IsClient(FilterName(filter))){
            Notes.Text+="\n只统计带时间、请求 ID 和 Token 数的记录。不把任务次数、上下文或额度当用量。";
            if(!report.Rows.Any(r=>r.Agent==FilterName(filter)))Notes.Text+="\n客户端未提供用量时，可在 TokenUsage\\"+FilterName(filter)+" 中放入用量 JSONL。";
        }
        if(filter==AllAgents || FilterName(filter)=="Antigravity")
            Notes.Text+="\nAntigravity  ·  "+agState+(q==null?"":$"   /   {q.Group} {q.Name}额度已用 {q.UsedPercent:0.#}%（{acc!.CheckedAt.LocalDateTime:MM/dd HH:mm} 缓存）");
        if(money&&missing>0)Notes.Text+="\n点右上角「单价」填写实际模型价格。尚未定价的模型不参与费用合计。";
        Chart();
    }
    void Line(string[] values,bool head){
        var grid=new Grid{Margin=new Thickness(0,8,0,8)};
        foreach(double v in new[]{1.24,1.6,.46,1.13,1.24,.96,.98})grid.ColumnDefinitions.Add(new(){Width=new GridLength(v,GridUnitType.Star)});
        // Don't clip the edition suffix on the narrower secondary display.
        grid.ColumnDefinitions[0].MinWidth=136;
        for(int j=0;j<values.Length;j++){
            var label=T(values[j],head?12:13,head?dim:j==6?InkTheme.KeyAccent:white,j==0||j==6);
            if(j>1)label.TextAlignment=TextAlignment.Right;else label.Margin=new Thickness(0,0,6,0);
            Grid.SetColumn(label,j);grid.Children.Add(label);
        }
        Table.Children.Add(new Border{Child=grid,BorderBrush=Tone("Separator"),BorderThickness=new Thickness(0,0,0,1)});
    }
    void OnChartSize(object sender,SizeChangedEventArgs e)=>Chart();
    void Chart(){
        Plot.Children.Clear();
        bool hourly=range==0;
        ChartTitle.Text=(hourly?"每小时":"每日")+(money?"费用":"用量");
        double w=Plot.ActualWidth-65,h=Plot.ActualHeight-36;
        if(w<60||h<40)return;
        void Put(UIElement item,double x,double y){Canvas.SetLeft(item,x);Canvas.SetTop(item,y);Plot.Children.Add(item);}
        if(rows.Length==0||!Known(rows)){Put(T(rows.Length==0?"暂无记录":"请先设置模型单价",14,dim),25,h/2);return;}
        DateTime from=range==4?rows.Min(Local).Date:start;
        int count=hourly?24:(DateTime.Today-from).Days+1;
        var bins=new double[Math.Max(2,count)];
        foreach(var r in rows){int idx=hourly?(int)(Local(r)-from).TotalHours:(Local(r).Date-from).Days;if(idx>=0&&idx<bins.Length)bins[idx]+=Value(r);}
        var max=Math.Max(.001,bins.Max()*1.1);
        for(int i=0;i<=3;i++){
            double y=8+h*i/3;
            Put(new Line{X2=w,Stroke=Tone("Separator"),StrokeThickness=1},54,y);
            Put(T((money?"$":"")+Short(max*(3-i)/3),11,dim),0,y-8);
        }
        double step=w/(bins.Length-1);
        var shape=new Polygon{Fill=new LinearGradientBrush(Color.FromArgb(180,123,106,255),Color.FromArgb(8,80,91,245),90)};
        var line=new Polyline{Stroke=Tone(InkTheme.KeyAccent),StrokeThickness=2.2,StrokeLineJoin=PenLineJoin.Round};
        shape.Points.Add(new(0,h));
        for(int i=0;i<bins.Length;i++){Point pt=new(i*step,h*(1-bins[i]/max));shape.Points.Add(pt);line.Points.Add(pt);}
        shape.Points.Add(new(w,h));Put(shape,54,8);Put(line,54,8);
        int last=-100;
        for(int i=0;i<bins.Length;i++){
            var time=hourly?from.AddHours(i):from.AddDays(i);
            var label=time.ToString(hourly?"HH:mm":"MM/dd");
            if(i*step-last>=52){Put(T(label,11,dim),Math.Clamp(54+i*step-15,0,w+24),h+14);last=(int)(i*step);}
            var hit=new Rectangle{Width=step,Height=h,Fill=Brushes.Transparent,ToolTip=label+"  ·  "+(money?Amount(bins[i]):bins[i].ToString("N0")+" token")};
            ToolTipService.SetInitialShowDelay(hit,50);Put(hit,54+(i-.5)*step,8);
        }
    }
    void DshDirectory(object sender,RoutedEventArgs e){
        var menu=new ContextMenu{PlacementTarget=DshPath};
        var choose=new MenuItem{Header="选择会话目录…"};
        var reset=new MenuItem{Header="恢复默认 .dsh\\sessions"};
        choose.Click+=(_,_)=>{
            var dialog=new Microsoft.Win32.OpenFolderDialog{Title="选择 DSH 会话目录（sessions）"};
            modal=true;
            try{if(dialog.ShowDialog(this)==true)ChangeDshRoot(dialog.FolderName);}
            finally{pressed=PopupPageWindow.PointerDown();modal=false;}
        };
        reset.Click+=(_,_)=>ChangeDshRoot(null);
        menu.Items.Add(choose);menu.Items.Add(reset);
        GlassDrag.ShowChoices(DshPath,menu,"DSH 目录");
    }
    void ChangeDshRoot(string? value){
        try{
            DshJournal.SetRoot(Folder,value);
            Refresh(null,null);
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException){
            Status.Text="请选择可访问的 DSH 会话文件夹，不要选择整个磁盘。";
        }
    }
    void Import(object sender,RoutedEventArgs e){
        var dir=Directory.CreateDirectory(Path.Combine(Folder,"Antigravity"));
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dir.FullName){UseShellExecute=true});
    }
    void Price(object sender,RoutedEventArgs e){
        var panel=new StackPanel{Margin=new Thickness(22)};
        var box=new Window{Title="API 单价 · 美元 / 百万 Token",Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=600,Height=420,Background=Brushes.Transparent,ShowInTaskbar=false,
            WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,AllowsTransparency=true,Topmost=true,
            Content=new Border{CornerRadius=new CornerRadius(22),BorderThickness=new Thickness(1),
                Child=GlassDrag.GlassScroll(panel,true)}};
        GlassDrag.Attach(box);
        var title=new DockPanel{Background=Brushes.Transparent,Cursor=System.Windows.Input.Cursors.SizeAll,Margin=new Thickness(0,0,0,14)};
        GlassDrag.ClickAway(box,box.Close);
        title.Children.Add(T("API 单价 · 美元 / 百万 Token",17,white,true));panel.Children.Add(title);
        box.PreviewKeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Escape)box.Close();};
        panel.Children.Add(T("按实际合同或 API 价格填写，整行留空则不计价。",14));
        panel.Children.Add(T("模型                                            未缓存输入       缓存读取           输出",13,dim));
        var fields=new Dictionary<string,TextBox[]>();
        foreach(string name in report.Rows.Select(r=>r.Model).Distinct().Order()){
            var p=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,9,0,0)};
            var label=T(name);label.Width=218;p.Children.Add(label);
            var inputs=fields[name]=new TextBox[3];
            for(int i=0;i<3;i++){
                inputs[i]=new TextBox{Text=rates.TryGetValue(name,out var rate)?rate[i].ToString(CultureInfo.InvariantCulture):"",Margin=new Thickness(3),Padding=new Thickness(5),Width=91,
                    Background=InkTheme.Res(box,"FieldFill",Colors.Transparent),Foreground=InkTheme.Res(box,white,Colors.Black),
                    CaretBrush=InkTheme.Res(box,white,Colors.Black)};
                p.Children.Add(inputs[i]);
            }
            panel.Children.Add(p);
        }
        var save=new Button{Style=(Style)FindResource("MacButtonStyle"),Content="保存并查看估算",Margin=new Thickness(0,20,0,0),Padding=new Thickness(10),Background=B("#6354CC"),Foreground=Brushes.White};
        panel.Children.Add(save);
        save.Click+=(_,_)=>{
            Dictionary<string,double[]> next=[];
            foreach(var (name,inputs) in fields){
                if(inputs.All(t=>string.IsNullOrWhiteSpace(t.Text)))continue;
                double[] prices=new double[3];
                for(int i=0;i<3;i++)if(!double.TryParse(inputs[i].Text,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out prices[i])||prices[i]<0||prices[i]>1000000){
                    MessageBox.Show(box,"请填完三项非负单价，或清空整行。");inputs[i].Focus();return;
                }
                next[name]=prices;
            }
            try{File.WriteAllText(config,JsonSerializer.Serialize(next));rates=next;money=true;box.Close();Render();}
            catch(IOException){MessageBox.Show(box,"未能保存价格，请检查本机存储空间。");}
        };
        modal=true;
        try{box.ShowDialog();}
        finally{pressed=PopupPageWindow.PointerDown();modal=false;}
    }
}
