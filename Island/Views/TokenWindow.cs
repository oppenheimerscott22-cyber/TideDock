using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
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
    readonly DispatcherTimer timer=new(){ Interval=TimeSpan.FromMinutes(1) };
    readonly string[] periods=["过去 24 小时","近 7 天","近 30 天","近 90 天","全部时间"];
    readonly string[] palette=["#101725","#5137AE","#843A16","#006055"];
    readonly string[] colors=["#5443A2","#095FBE","#90520A"];
    const string dim="#354057", white="#101421";
    Report report=new([],0,0,0);
    Dictionary<string,double[]> rates=new();
    readonly string config=Path.Combine(Folder,"prices.json");
    int range=4,filter=-1;
    bool money,busy;
    Usage[] rows=[];
    DateTime start;
    public static void Open(){
        if(active==null){
            active=new();
            var island=Application.Current.Windows.OfType<IslandWindow>().FirstOrDefault();
            if(island?.IsVisible==true){
                var work=SystemParameters.WorkArea;
                active.WindowStartupLocation=WindowStartupLocation.Manual;
                active.Left=Math.Clamp(island.Left+(island.Width-active.Width)/2,work.Left,Math.Max(work.Left,work.Right-active.Width));
                active.Top=Math.Clamp(island.Top+island.Height+10,work.Top,Math.Max(work.Top,work.Bottom-active.Height-6));
            }
            active.Show();
        }
        if(active.WindowState==WindowState.Minimized)active.WindowState=WindowState.Normal;
        active.Activate();
    }
    internal TokenWindow(){
        InitializeComponent();
        GlassDrag.Attach(this);
        Height=Math.Min(Height,SystemParameters.WorkArea.Height-16); Width=Math.Min(Width,SystemParameters.WorkArea.Width-12);
        try{if(File.Exists(config))rates=JsonSerializer.Deserialize<Dictionary<string,double[]>>(File.ReadAllBytes(config))!
            .Where(p=>p.Value is {Length:3} && p.Value.All(x=>x>=0&&double.IsFinite(x))).ToDictionary();}catch{}
        timer.Tick+=Refresh;
        Loaded+=(_,_)=>{timer.Start();Refresh(null,null);};
        Closed+=(_,_)=>{timer.Stop();active=null;};
        PreviewKeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Escape) Close();};
    }
    async void Refresh(object? sender,EventArgs? args){
        if(busy)return;
        busy=true;
        try{
            var progress=new Progress<string>(s=>Status.Text=s);
            var data=await Task.Run(()=>Scan(((IProgress<string>)progress).Report));
            report=data;Render();
            Status.Text=$"本机 · {DateTime.Now:HH:mm:ss} 更新   /   {report.Sources} 份记录   /   打开时每分钟刷新"+(report.Errors>0?$"  ·  {report.Errors} 项未读取":"");
        }catch(Exception e){Status.Text="读取未完成 · "+e.GetType().Name;}
        finally{busy=false;}
    }
    static Brush B(string hex)=>new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    static TextBlock T(string value,double size=14,string color=white,bool bold=false)=>new(){
        Text=value,FontSize=size,Foreground=B(color),FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,
        TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center,ToolTip=value};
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
        GlassDrag.ShowChoices(b,menu,b==Period?"时间范围":"提供方");
    }
    void ChooseTime(object sender,RoutedEventArgs e)=>Menu(Period,periods,range,i=>range=i);
    void ChooseAgent(object sender,RoutedEventArgs e)=>Menu(Provider,new[]{"全部提供方"}.Concat(LocalTokenStats.Agents),filter+1,i=>filter=i-1);
    void Switch(object sender,RoutedEventArgs e){money=!money;Render();}
    void Render(){
        Period.Content=periods[range]+"  ▾";Provider.Content=(filter<0?"全部提供方":LocalTokenStats.Agents[filter])+"  ▾";
        Mode.Content=money?"看 Token":"API 估算";
        var now=DateTime.Now;
        start=range==0?now.Date.AddHours(now.Hour-23):range==4?DateTime.MinValue:now.Date.AddDays(1-new[]{1,7,30,90}[range]);
        rows=report.Rows.Where(r=>Local(r)>=start&&Local(r)<=now&&(filter<0||r.Agent==LocalTokenStats.Agents[filter])).ToArray();
        var total=rows.Sum(Value);
        int missing=rows.Where(r=>!rates.ContainsKey(r.Model)).Select(r=>r.Model).Distinct().Count();
        bool has=rows.Length>0&&Known(rows);
        Hero.Text=has?Amount(total):"—";
        Hero.ToolTip=has?total.ToString("N2"):"暂无可统计记录";
        Meta.Text=$"{Sessions(rows)} 个会话  ·  "+(money?"API 估算，非账单"+(missing>0?$" · {missing} 个模型未计价":""):"处理的 Token");
        Agents.Children.Clear();
        for(int j=0;j<LocalTokenStats.Agents.Length;j++){
            var name=LocalTokenStats.Agents[j];
            var part=rows.Where(r=>r.Agent==name).ToArray();
            if(filter>=0?j!=filter:part.Length==0&&j>1)continue;
            var line=new DockPanel{Margin=new Thickness(0,6,0,0)};
            var v=part.Sum(Value);
            var amt=T(part.Length==0?"暂无记录":Known(part)?Amount(v):"未定价",15,part.Length>0?white:dim,true);
            DockPanel.SetDock(amt,Dock.Right);line.Children.Add(amt);
            line.Children.Add(T("●  "+name+"   ",15,palette[j],true));line.Children.Add(T(part.Length==0?"":$"{Sessions(part)} 个会话",12,dim));
            Agents.Children.Add(line);
            var caption=part.Length==0?"当前范围没有可读用量":(total>0&&Known(part)?$"占{(money?"费用":"用量")} {v/total:P1}   ·   ":"")+$"{part.Sum(r=>r.Total):N0} token";
            Agents.Children.Add(T("     "+caption,12,dim));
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
            var seg=new Border{Background=B(colors[j]),ToolTip=total>0?$"{value/total:P2}":null};
            Grid.SetColumn(seg,j);if(value>0)Bar.Children.Add(seg);
            Legend.Children.Add(T("●  "+new[]{"未缓存输入","缓存读取","输出"}[j]+"  "+(has?Amount(value):"—")+"       ",13,j==1?"#084B92":colors[j],true));
        }
        Hint.Text=money?"仅含已定价模型 · 单价按每百万 Token":"悬停数值查看完整用量";
        Table.Children.Clear();
        Line(["模型 / 提供方","会话","未缓存输入","缓存输入","输出",money?"估算费用":"总 Token"],true);
        foreach(var g in rows.GroupBy(x=>(x.Model,x.Agent)).OrderByDescending(g=>g.Sum(Value))){
            Line([g.Key.Model+"  ·  "+g.Key.Agent,Sessions(g).ToString(),g.Sum(r=>r.Input).ToString("N0"),g.Sum(r=>r.Cache).ToString("N0"),g.Sum(r=>r.Output).ToString("N0"),Known(g)?Amount(g.Sum(Value)):"未定价"],false);
        }
        var ag=AccountResetService.Antigravity;
        var acc=ag.Accounts.FirstOrDefault(a=>a.AccountKey==ag.CurrentKey);
        var q=acc?.Windows.FirstOrDefault(w=>w.UsedPercent!=null);
        var agState=report.Rows.Any(x=>x.Agent=="Antigravity")?"已读取本机用量":report.AgFiles>0?"有会话库，未找到带用量的转录记录":"暂无带 Token 的本机记录";
        Notes.Text="Antigravity  ·  "+agState+(q==null?"":$"   /   {q.Group} {q.Name}额度已用 {q.UsedPercent:0.#}%（{acc!.CheckedAt.LocalDateTime:MM/dd HH:mm} 缓存，不折算 Token）")+
          "\n数据来自本机日志，包含归档。缓存输入仅计一次；输出含已报告的推理。可自动识别 Claude Code 和 Gemini CLI。";
        if(money&&missing>0)Notes.Text+="\n点右上角「单价」填写实际模型价格。尚未定价的模型不参与费用合计。";
        Chart();
    }
    void Line(string[] values,bool head){
        var grid=new Grid{Margin=new Thickness(0,8,0,8)};
        foreach(double v in new[]{2.45,.55,1.15,1.22,.96,1.08})grid.ColumnDefinitions.Add(new(){Width=new GridLength(v,GridUnitType.Star)});
        for(int j=0;j<values.Length;j++){
            var label=T(values[j],head?12:13,head?dim:j==5?"#174F94":white,j==0||j==5);
            if(j>0)label.TextAlignment=TextAlignment.Right;Grid.SetColumn(label,j);grid.Children.Add(label);
        }
        Table.Children.Add(new Border{Child=grid,BorderBrush=B("#3036425A"),BorderThickness=new Thickness(0,0,0,1)});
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
            Put(new Line{X2=w,Stroke=B("#40374160"),StrokeThickness=1},54,y);
            Put(T((money?"$":"")+Short(max*(3-i)/3),11,dim),0,y-8);
        }
        double step=w/(bins.Length-1);
        var shape=new Polygon{Fill=new LinearGradientBrush(Color.FromArgb(180,123,106,255),Color.FromArgb(8,80,91,245),90)};
        var line=new Polyline{Stroke=B("#265DB9"),StrokeThickness=2.2,StrokeLineJoin=PenLineJoin.Round};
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
    void ClosePanel(object sender,RoutedEventArgs e)=>Close();
    void Import(object sender,RoutedEventArgs e){
        var dir=Directory.CreateDirectory(Path.Combine(Folder,"Antigravity"));
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dir.FullName){UseShellExecute=true});
    }
    void Price(object sender,RoutedEventArgs e){
        var panel=new StackPanel{Margin=new Thickness(22)};
        var box=new Window{Title="API 单价 · 美元 / 百万 Token",Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=600,Height=420,Background=Brushes.Transparent,Foreground=Foreground,ShowInTaskbar=false,
            WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,AllowsTransparency=true,Topmost=true,
            Content=new Border{CornerRadius=new CornerRadius(22),Background=B("#EAFFFFFF"),BorderThickness=new Thickness(1),
                BorderBrush=Brushes.White,Child=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}}};
        GlassDrag.Attach(box);
        var title=new DockPanel{Background=Brushes.Transparent,Cursor=System.Windows.Input.Cursors.SizeAll,Margin=new Thickness(0,0,0,14)};
        var close=new Button{Content="×",Style=(Style)FindResource("MacButtonStyle")};
        DockPanel.SetDock(close,Dock.Right);close.Click+=(_,_)=>box.Close();title.Children.Add(close);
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
                inputs[i]=new TextBox{Text=rates.TryGetValue(name,out var rate)?rate[i].ToString(CultureInfo.InvariantCulture):"",Margin=new Thickness(3),Padding=new Thickness(5),Width=91,Background=B("#E6FFFFFF"),Foreground=B(white),CaretBrush=B(white)};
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
        box.ShowDialog();
    }
}
