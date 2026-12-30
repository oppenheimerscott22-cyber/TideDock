using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AI_Island.Services;

namespace AI_Island.Views;

public partial class PlanWindow : Window
{
    static PlanWindow? current;
    readonly DispatcherTimer clock=new(){Interval=TimeSpan.FromSeconds(30)};
    AccountResetService source=AccountResetService.Codex;
    PlanProfile? editing;
    bool visible,armed;
    string unit="%";
    internal static void Open(AccountResetService? provider=null){
        AccountResetService.Start();
        if(current==null){
            current=new();
            GlassDrag.FitPage(current,474,620);
            current.Show();
            GlassDrag.FitPage(current,474,620);
        }
        if(current.editing==null)current.Select(provider??current.source);
        current.Activate();
    }
    internal PlanWindow(){
        InitializeComponent();
        GlassDrag.Attach(this);
        GlassDrag.ClickAway(this,Close);
        PreviewKeyDown+=(_,e)=>{
            if(e.Key!=Key.Escape)return;
            e.Handled=true;
            if(editing!=null)Finish();else Close();
        };
        clock.Tick+=(_,_)=>{AccountResetService.RefreshVisible();Render();};
        AccountResetService.Changed+=Render;
        PlanBook.Changed+=Render;
        Loaded+=(_,_)=>{clock.Start();Render();};
        Closed+=(_,_)=>{
            clock.Stop();AccountResetService.Changed-=Render;PlanBook.Changed-=Render;
            if(current==this)current=null;
        };
    }
    void Dismiss(object sender,RoutedEventArgs e)=>Close();
    void Select(AccountResetService s){
        source=s;Scroll.ScrollToTop();Render();_ = source.RefreshAsync();
    }
    void PickSource(object sender,RoutedEventArgs e){
        var menu=new ContextMenu();
        foreach(var s in AccountResetService.Providers){
            var item=new MenuItem{Header=$"{s.Title}   ·   {PlanBook.List(s).Length} 个账号",IsChecked=s==source};
            item.Click+=(_,_)=>Select(s);
            menu.Items.Add(item);
        }
        GlassDrag.ShowChoices(Source,menu,"选择智能体",290);
    }
    async void Detect(object sender,RoutedEventArgs e){
        await source.Detect();
    }
    void AddAccount(object sender,RoutedEventArgs e){
        if(source==AccountResetService.Custom){NewManual();return;}
        var menu=new ContextMenu();
        var add=new MenuItem{Header="识别已切换的登录账号"};
        add.Click+=async (_,_)=>await source.Detect();
        var manual=new MenuItem{Header="手动新增 · 自定义余量和重置时间"};
        manual.Click+=(_,_)=>NewManual();
        menu.Items.Add(add);menu.Items.Add(manual);
        GlassDrag.ShowChoices(Add,menu,"新增 "+source.Title,324);
    }
    void NewManual()=>Edit(new PlanProfile(source.Id,"manual:"+Guid.NewGuid().ToString("N"),"",true),null);

    internal static TextBlock Line(string value,double size=12,string key="InkText"){
        var t=new TextBlock{Text=value,FontSize=size,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
        t.SetResourceReference(TextBlock.ForegroundProperty,key);
        return t;
    }
    Button ActionButton(string title,Action action){
        var b=new Button{Content=title,FontSize=12,Padding=new Thickness(9,4,9,4),Margin=new Thickness(5,0,0,0)};
        DockPanel.SetDock(b,Dock.Right);b.Click+=(_,_)=>action();return b;
    }
    void Render(){
        if(editing!=null)return;
        Source.Content=source.Title+"   ▾";
        var accounts=PlanBook.List(source);
        var now=DateTimeOffset.UtcNow;
        Count.Text=$"{accounts.Length} 个账号";
        Sync.IsEnabled=!source.IsRefreshing && source!=AccountResetService.Custom;
        Tip.Text=source.Help;
        Footer.Text=source==AccountResetService.Custom?"独立记录 · 北京时间":
            source.IsRefreshing?"正在识别当前账号…":source.Status+"  ·  北京时间";
        Rows.Children.Clear();
        if(accounts.Length==0){
            var hint=Line("暂无账号。切换登录后点「识别当前」，或用右上角「新增账号」手动添加。",13);
            hint.TextWrapping=TextWrapping.Wrap;hint.Margin=new Thickness(6,18,6,0);Rows.Children.Add(hint);
        }
        foreach(var a in accounts.OrderByDescending(x=>x.AccountKey==source.CurrentKey)){
            var p=PlanBook.Profile(source,a.AccountKey);
            var card=new StackPanel();
            var header=new DockPanel();
            header.Children.Add(ActionButton("编辑",()=>Edit(p,a)));
            header.Children.Add(ActionButton("重置日历",()=>{
                ResetCalendarWindow.OpenAccount(this,source,a.AccountKey);
                Close();
            }));
            var title=Line(PlanBook.Label(source,a),15);
            title.ToolTip=title.Text;title.FontWeight=FontWeights.SemiBold;
            header.Children.Add(title);card.Children.Add(header);
            var subtitle=string.Join("  ·  ",new[]{PlanBook.State(source,a),a.Plan,PlanBook.Stamp(a.CheckedAt),
                p.Visible?"首页显示":"已隐藏"}.Where(x=>!string.IsNullOrWhiteSpace(x)));
            var stamp=Line(subtitle,12,"InkDim");stamp.Margin=new Thickness(0,4,0,4);card.Children.Add(stamp);
            foreach(var w in a.Windows){
                var row=new DockPanel{Margin=new Thickness(0,5,0,0)};
                var value=Line(PlanBook.Remaining(w,now),13);
                value.FontWeight=FontWeights.SemiBold;DockPanel.SetDock(value,Dock.Right);
                row.Children.Add(value);
                var label=Line(PlanBook.Kind(w)+"  ·  "+PlanBook.Stamp(w.ResetsAt)+" 重置",12);
                label.ToolTip=label.Text;row.Children.Add(label);card.Children.Add(row);
                if(w.UsedPercent is double used && used>=0 && used<=100 && w.ResetsAt>now){
                    var grid=new Grid{Height=4,Margin=new Thickness(0,5,0,3)};
                    grid.ColumnDefinitions.Add(new(){Width=new GridLength(100-used,GridUnitType.Star)});
                    grid.ColumnDefinitions.Add(new(){Width=new GridLength(used,GridUnitType.Star)});
                    var back=new Border{Opacity=.13,CornerRadius=new CornerRadius(2)};
                    back.SetResourceReference(Border.BackgroundProperty,"InkText");Grid.SetColumnSpan(back,2);
                    var fill=new Border{CornerRadius=new CornerRadius(2),Opacity=.82};
                    fill.SetResourceReference(Border.BackgroundProperty,"InkAccent");
                    grid.Children.Add(back);grid.Children.Add(fill);card.Children.Add(grid);
                }
            }
            if(a.Credits!=null)card.Children.Add(Line(PlanBook.Metric(a,now),13));
            else if(a.Windows.Length==0)card.Children.Add(Line("未返回剩余额度",13));
            if(a.AvailableResets is int n)card.Children.Add(Line($"储备重置 {n} 次"+(a.NextCardExpiry is {} due?$"   ·   {PlanBook.Stamp(due)} 到期":""),12,"InkDim"));
            var shell=new Border{CornerRadius=new CornerRadius(14),Padding=new Thickness(13,10,13,12),
                BorderBrush=new SolidColorBrush(Color.FromArgb(48,255,255,255)),BorderThickness=new Thickness(1),
                Margin=new Thickness(0,0,0,8),Child=card};
            shell.SetResourceReference(Border.BackgroundProperty,"PaneFill");
            Rows.Children.Add(shell);
        }
    }
    void Edit(PlanProfile p,AccountResetSnapshot? a){
        editing=p;armed=false;visible=p.Visible;unit=p.Unit;
        Remove.Content="移除";Remove.Visibility=p.Added && a!=null?Visibility.Visible:Visibility.Collapsed;
        EditTitle.Text=a==null?"新增 · "+source.Title:"编辑 · "+PlanBook.Label(source,a);
        Alias.Text=p.Alias;Amount.Text=p.Value??"";Unit.Content=unit+"  ▾";
        Reset.Text=p.Reset is {} at?ResetCalendarService.Beijing(at).ToString("yyyy-MM-dd HH:mm"):"";
        Fallback.Visibility=a==null||a.Manual||a.Windows.Length==0 && a.Credits==null?Visibility.Visible:Visibility.Collapsed;
        Display.Content=visible?"✓ 首页显示":"首页隐藏";
        Error.Text="";Rows.Visibility=Visibility.Collapsed;Editor.Visibility=Visibility.Visible;
        Add.IsEnabled=Source.IsEnabled=Sync.IsEnabled=false;Scroll.ScrollToTop();Alias.Focus();
        Footer.Text="仅保存别名和额度设置，不切换软件登录。";
    }
    void Flip(object sender,RoutedEventArgs e){visible=!visible;Display.Content=visible?"✓ 首页显示":"首页隐藏";}
    void PickUnit(object sender,RoutedEventArgs e){
        var menu=new ContextMenu();
        foreach(var name in new[]{"%","积分","次","点","元","美元"}){
            var option=new MenuItem{Header=name,IsChecked=name==unit};
            option.Click+=(_,_)=>{unit=name;Unit.Content=unit+"  ▾";};menu.Items.Add(option);
        }
        GlassDrag.ShowChoices(Unit,menu,"额度单位",164);
    }
    void Finish(){
        editing=null;Rows.Visibility=Visibility.Visible;Editor.Visibility=Visibility.Collapsed;
        Add.IsEnabled=Source.IsEnabled=true;Render();
    }
    void Cancel(object sender,RoutedEventArgs e)=>Finish();
    void Delete(object sender,RoutedEventArgs e){
        if(editing is not {Added:true})return;
        if(!armed){armed=true;Remove.Content="确认移除";return;}
        if(PlanBook.Store(editing,true))Finish();else Error.Text="保存失败，记录未移除。";
    }
    void Commit(object sender,RoutedEventArgs e){
        if(editing is not {} p)return;
        var alias=Alias.Text.Trim();
        if(p.Added && alias==""){Error.Text="请填写账号别名。";return;}
        if(alias.Length>0 && PlanBook.List(source).Any(a=>a.AccountKey!=p.Key && string.Equals(a.MaskedName,alias,StringComparison.OrdinalIgnoreCase))){
            Error.Text="这个名称已使用，请用不同别名区分账号。";return;
        }
        if(!PlanBook.TryValue(Amount.Text,unit,out var value)){Error.Text="请填写非负余量，百分比范围 0–100，次数为整数。";return;}
        DateTimeOffset? reset=null;
        if(Reset.Text.Trim()!=""){
            if(!DateTime.TryParseExact(Reset.Text.Trim(),"yyyy-MM-dd HH:mm",CultureInfo.InvariantCulture,
               DateTimeStyles.None,out var dt) || dt.Year is <2000 or >2100){
                Error.Text="日期格式为 yyyy-MM-dd HH:mm（北京时间）。";return;}
            reset=new DateTimeOffset(dt,TimeSpan.FromHours(8));
        }
        var updated=p.Value==value && p.Unit==unit && p.Reset==reset && p.Updated!=default?p.Updated:DateTimeOffset.UtcNow;
        if(PlanBook.Store(p with{Alias=alias,Visible=visible,Value=value,Unit=unit,Reset=reset,Updated=updated}))Finish();
        else Error.Text="本机配置暂不可写，原账号已保留。";
    }
}
