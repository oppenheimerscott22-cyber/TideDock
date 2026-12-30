using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Automation;
using System.Windows.Threading;
using TideDock.Views;
using Forms=System.Windows.Forms;

namespace TideDock.Space;

internal sealed partial class SpaceWindow {
    string page="home";
    double railOffset;
    static readonly (string Kind,string Label,string Glyph)[] Types=[
        ("File","文件收纳","\uE8B7"),("Glance","时光","\uE823"),("Weather","天气","\uE9BD"),
        ("Music","音乐","\uE8D6"),("QuickCapture","随记","\uE70F"),("Todo","待办","\uE73A"),
        ("Search","搜索","\uE721"),("Clipboard","剪贴板","\uE77F"),("Custom","自定义卡片","\uE943"),
        ("Desk","桌面分类","\uE770"),("Link","工作接力","\uE71B")];
    internal static string Symbol(string kind)=>Types.FirstOrDefault(x=>x.Kind==kind).Glyph??"\uE8A5";
    TextBlock Text(string s,double size=13,Brush? color=null,bool heavy=false){
        var t=CardSkin.Text(s,size,color??ink);
        if(Hub){if(heavy)t.FontWeight=FontWeights.SemiBold;}
        else StyleChoice.Ink(t,size,heavy);
        return t;
    }
    TextBlock Glyph(string glyph,double size=16,Brush? brush=null){
        var t=CardSkin.Text(glyph=="\uE9BD"?"☀":glyph,size,brush??ink);
        t.FontFamily=new(glyph=="\uE9BD"?"Segoe UI Symbol":"Segoe Fluent Icons, Segoe MDL2 Assets");return t;
    }
    static T In<T>(Panel p,T element,int row=0,int col=0)where T:UIElement{
        Grid.SetRow(element,row);Grid.SetColumn(element,col);p.Children.Add(element);return element;
    }
    static Grid Sheet(string rows,string columns="*"){
        Grid g=new();
        static GridLength Unit(string n)=>n=="*"?new(1,GridUnitType.Star):n=="a"?GridLength.Auto:new(double.Parse(n,System.Globalization.CultureInfo.InvariantCulture));
        foreach(string s in rows.Split(' '))g.RowDefinitions.Add(new(){Height=Unit(s)});
        foreach(string s in columns.Split(' '))g.ColumnDefinitions.Add(new(){Width=Unit(s)});
        return g;
    }
    static StackPanel Row()=>new(){Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
    Border PanelOf(UIElement el,double p=8,bool active=false)=>new(){
        Background=active?selected:Hub?Brushes.Transparent:tile,Child=el,CornerRadius=new(15),Padding=new(p),Margin=new(3)
    };
    static ScrollViewer Scroll(UIElement el)=>new(){Content=el,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto,CanContentScroll=false,PanningMode=PanningMode.VerticalOnly};
    static readonly ControlTemplate Bare=new(typeof(Button)){
        VisualTree=new FrameworkElementFactory(typeof(ContentPresenter))
    };
    Button ActionTile(UIElement content,string title,Action action,bool on=false,double height=34,double pad=10){
        var cell=new Border{Child=content,CornerRadius=new(10),Padding=new(pad,0,pad,0),Background=on?selected:Brushes.Transparent};
        var b=new Button{Content=cell,Template=Bare,Cursor=Cursors.Hand,Margin=new(2),
            HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch,
            Background=Brushes.Transparent,BorderThickness=new(0),ToolTip=title};
        if(height>0)b.Height=height;
        AutomationProperties.SetName(b,title);
        var scale=new ScaleTransform(1,1);
        cell.RenderTransform=scale;cell.RenderTransformOrigin=new(.5,.5);
        void Highlight(bool hot){
            cell.Background=hot?tile:on?selected:Brushes.Transparent;
            if(Motion){
                var amount=hot?1.045:1;
                var start=scale.ScaleX;
                scale.ScaleX=scale.ScaleY=amount;
                scale.BeginAnimation(ScaleTransform.ScaleXProperty,Slide(start,amount,130));
                scale.BeginAnimation(ScaleTransform.ScaleYProperty,Slide(start,amount,130));
            }
        }
        b.MouseEnter+=(_,_)=>Highlight(true);b.MouseLeave+=(_,_)=>Highlight(false);
        b.GotKeyboardFocus+=(_,_)=>cell.BorderThickness=new(1);cell.BorderBrush=accent;
        b.LostKeyboardFocus+=(_,_)=>cell.BorderThickness=new(0);
        b.Click+=(_,e)=>{
            e.Handled=true;if(!Alive)return;
            try{action();}catch(Exception ex){App.Log("space button "+ex.GetType().Name);Notify("未完成，请检查所选项目");}
        };
        return b;
    }
    Button Btn(string label,Action action,bool on=false,double height=34){
        var caption=Text(label,13,on?accent:ink,true);
        var button=ActionTile(caption,label,action,on,height);
        if(Hub&&Configuring){
            caption.TextAlignment=TextAlignment.Center;
            button.MinWidth=80;button.MaxWidth=280;
            button.HorizontalAlignment=HorizontalAlignment.Left;
        }
        return button;
    }
    Button Mini(string glyph,string label,Action action,bool on=false){
        var b=ActionTile(Glyph(glyph,15,on?accent:ink),label,action,on,30,7);b.Width=32;return b;
    }
    TextBox Input(string value,string label,int max=150){
        var b=new TextBox{Text=value,ToolTip=label,MaxLength=max,FontFamily=StyleChoice.Font,FontSize=StyleChoice.Scale(14),Foreground=ink,
            Template=(ControlTemplate)Controls["TideEdit"],Background=Brushes.Transparent,FocusVisualStyle=null,
            Padding=new(9,4,9,5),SelectionBrush=selected,SelectionTextBrush=ink,SelectionOpacity=.9,CaretBrush=accent,BorderThickness=new(0),
            Margin=new(3),VerticalContentAlignment=VerticalAlignment.Center};
        AutomationProperties.SetName(b,label);
        return b;
    }
    TextBlock Hint(string s){
        var b=Text(s,12.5,secondary);b.TextWrapping=TextWrapping.Wrap;b.Margin=new(8);return b;
    }
    string beforeSettings="home";
    void Page(string value){
        if(!Configuring)beforeSettings=page is "ring" or "quick" or "add"?page:"home";
        page=value;Render();
    }
    internal void RingSettings()=>Page("ring");
    FrameworkElement Dashboard(){
        if(page!="look")pendingLook=null;
        if(Model.PreferRing&&page=="individual")page="prefs";
        if(Configuring)return SettingsPage();
        if(page is "home" or "ring" || (Model.PreferRing && page is ("add" or "edit")))
            page=Model.PreferRing?"ring":"home";
        var root=Sheet("54 44 * 32");root.Margin=new(16,10,16,9);
        HubHeader(root);
        var modes=In(root,Sheet("*","* a"),1);
        var pills=In(modes,Row());
        In(pills,Text("  桌面模式  ",13,secondary));
        In(pills,Pick("桌面模式",["卡片收纳","圆环收纳"],Model.PreferRing?"圆环收纳":"卡片收纳",
            mode=>{page="home";if(mode=="卡片收纳")host.UseCards();else host.ShowRing();},134));
        if(!Model.PreferRing){
            In(pills,Text("    场景  ",13,secondary));
            In(pills,Pick("工作场景",SpaceLayout.Modes,Model.Mode,mode=>{page="home";host.Scene(mode);},124));
        }
        int count=Model.Groups.Count(g=>g.Scenes.Contains(Model.Mode));
        var storage=In(modes,Row(),0,1);
        if(Model.PreferRing)In(storage,Btn(Model.Ring?"隐藏圆环":"显示圆环",()=>host.RingToggle(!Model.Ring),false,32));
        else In(storage,Btn(Model.Live?"收起卡片":$"显示卡片 · {count} 组",()=>host.Live(!Model.Live),false,32));
        status=In(root,Text(host.Status,12.5,secondary),3);status.Margin=new(9,0,0,0);
        if(page is "ring" or "quick" or "newShelf"){
            var content=In(root,Sheet("a * a"),2);
            changingContent=content;
            if(page=="ring")OrbitOptions(content);
            else if(page=="quick")IntakeView(content);
            else ShelfEditor(content);
            return root;
        }
        var main=In(root,Sheet("*","216 *"),2);
        var rail=Sheet("35 * 39");
        In(main,PanelOf(rail,7));
        Divide(main,0);
        In(rail,Text($"  组件库   /   {Model.Groups.Count:00}",12,secondary,true));
        var list=new StackPanel();
        var scroll=In(rail,Scroll(list),1);
        scroll.ScrollChanged+=(_,_)=>railOffset=scroll.VerticalOffset;
        scroll.Loaded+=(_,_)=>scroll.ScrollToVerticalOffset(railOffset);
        foreach(var group in Model.Groups){
            var g=group;var active=g.Active;
            var line=Sheet("*","26 * 24");
            In(line,Glyph(Symbol(active.Kind),16,accent));
            var names=In(line,new StackPanel{VerticalAlignment=VerticalAlignment.Center},0,1);
            In(names,Text(active.Title,13.5,ink,true));
            string sub=g.Tabs.Count>1?string.Join(" · ",g.Tabs.Select(z=>z.Title)):Types.FirstOrDefault(z=>z.Kind==active.Kind).Label??"卡片";
            if(sub!=active.Title)In(names,Text(sub,11.5,secondary));
            if(g.Scenes.Contains(Model.Mode))In(line,Glyph("\uE718",13,accent),0,2);
            var b=In(list,ActionTile(line,"选择组件："+active.Title,()=>{page="home";host.Select(g);},g==Model.Focus,52,8));
            b.AllowDrop=true;
            b.DragOver+=(_,e)=>{e.Effects=e.Data.GetDataPresent("TideSpace.Group")?DragDropEffects.Link:DragDropEffects.None;e.Handled=true;};
            b.Drop+=(_,e)=>{
                if(e.Data.GetData("TideSpace.Group") is string id&&Model.Groups.FirstOrDefault(x=>x.Id==id) is {} origin)
                    if(!host.Merge(origin,g))Notify("请先解除锁定，或选择另一组");
                e.Handled=true;
            };
            Point? start=null;
            b.PreviewMouseLeftButtonDown+=(_,e)=>start=e.GetPosition(b);
            b.PreviewMouseLeftButtonUp+=(_,_)=>start=null;
            b.PreviewMouseMove+=(_,e)=>{
                if(g.Locked||start is not {} p||e.LeftButton!=MouseButtonState.Pressed)return;
                if((e.GetPosition(b)-p).Length<8)return;
                start=null;b.ReleaseMouseCapture();
                try{DragDrop.DoDragDrop(b,new DataObject("TideSpace.Group",g.Id),DragDropEffects.Link);}catch{Notify("未能开始拖动");}
            };
        }
        In(rail,Btn("智能收件箱  ↗",()=>host.Files(null)),2);
        var area=In(main,Sheet("a * a"),0,1);area.Margin=new(12,0,0,0);
        changingContent=area;
        switch(page){
            case "add":AddView(area);break;
            case "edit":Edit(area,Model.Focus);break;
            default:Preview(area,Model.Focus);break;
        }
        return root;
    }
    void Preview(Grid area,SpaceGroup g){
        var head=In(area,Sheet("47","* a"));
        In(head,Text("  "+g.Active.Title,18,ink,true));
        var buttons=In(head,Row(),0,1);
        bool yes=g.Scenes.Contains(Model.Mode);
        In(buttons,Btn(yes?"移出"+Model.Mode:"加入"+Model.Mode,()=>host.Pin(g,!yes)));
        In(buttons,Btn("只放这组",()=>host.Solo(g),true));
        In(buttons,Mini("\uE70F","编辑组件与分组",()=>Page("edit")));
        var surface=Sheet("a *");
        In(area,PanelOf(surface,9),1);
        if(g.Tabs.Count>1)In(surface,Tabs(g));
        In(surface,Widget(g.Active),1);
        var tail=In(area,new WrapPanel{Margin=new(0,6,0,0)},2);
        In(tail,Btn(g.Compact?"靠近展开":"始终展开",()=>{g.Compact=!g.Compact;host.Update(g);},g.Compact));
        In(tail,Btn(g.Locked?"位置已锁":"锁定位置",()=>{g.Locked=!g.Locked;host.Update(g);},g.Locked));
        if(g.Tabs.Count>1){
            In(tail,Btn(NavTitle(g),()=>CycleNav(g)));
            In(tail,Btn("拆出当前",()=>host.Split(g)));
        }
        if(g.Reference!=null)In(tail,Btn("套用参考位置",()=>host.Reference(g)));
        if(host.Cards.TryGetValue(g,out var w))In(tail,Btn("定位",w.Raise));
    }
    int ringPreview;
    void OrbitOptions(Grid area){
        var files=Model.Folders();var enabled=files.Where(t=>!t.OffRing).ToArray();
        var head=In(area,Sheet("50","* a"));
        In(head,Text($"  圆环分区    ·    已启用 {enabled.Length} / {files.Length}",16,ink,true));
        var right=In(head,Row(),0,1);
        In(right,Btn("＋ 新建分区",()=>CreatePartition([]),true));
        In(right,Btn("关联文件夹",()=>host.NewPartition(this)));
        var main=In(area,Sheet("*","* 287"),1);
        var preview=In(main,Sheet("* 42"));
        int pages=OrbitPlan.Pages(enabled.Length);
        ringPreview=Math.Min(ringPreview,pages-1);
        var segments=OrbitPlan.Bank(enabled,ringPreview);
        var ring=FolderOrbit.Preview(segments,ink,selected,tile,Model.Look);
        In(preview,new Viewbox{Child=ring,Stretch=Stretch.Uniform,Margin=new(5)});
        if(pages>1){
            var nav=In(preview,Row(),1);nav.HorizontalAlignment=HorizontalAlignment.Center;
            In(nav,Mini("\uE76B","上一圈",()=>{ringPreview=(ringPreview+pages-1)%pages;Render();}));
            In(nav,Text($"{ringPreview+1} / {pages}"));
            In(nav,Mini("\uE76C","下一圈",()=>{ringPreview=(ringPreview+1)%pages;Render();}));
        }
        var list=new StackPanel();
        In(main,PanelOf(Scroll(list),4),0,1);
        Divide(main,0);
        In(list,Hint("点名称显示 / 隐藏，箭头调整顺序"));
        for(int i=0;i<files.Length;i++){
            int n=i;var item=files[i];
            var line=In(list,Sheet("44","* a a"));
            var b=In(line,Btn((item.OffRing?"○   ":"✓   ")+item.Title,()=>{
                item.OffRing=!item.OffRing;host.RingChanged(item.OffRing?null:item.Id);
            }));
            b.ToolTip=(item.Managed?"独立分区 · 复制":"关联目录 · 引用")+"\n"+item.Folder;
            void Shift(int step){
                int other=(n+step+files.Length)%files.Length;
                (files[other],files[n])=(files[n],files[other]);
                Model.RingOrder=files.Select(t=>t.Id).ToList();host.RingChanged(item.Id);
            }
            In(line,Mini("\uE74A","前移",()=>Shift(-1)),0,1);
            In(line,Mini("\uE74B","后移",()=>Shift(1)),0,2);
        }
        In(area,Hint(!Model.Ring?"圆环已隐藏。点击上方「显示圆环」恢复，分区和顺序保持不变。":
            "拖动圆心贴边或拉回。滚动内环切换分区，滚动扇面翻看文件。"),2);
    }
    static string NavTitle(SpaceGroup g)=>g.Navigation switch{"EqualTabs"=>"等宽标签","Stack"=>"堆叠","DotStack"=>"圆点","Tabs"=>"标签",_=>"切换样式"};
    void CycleNav(SpaceGroup g){
        g.Navigation=g.Navigation switch{"Tabs"=>"EqualTabs","EqualTabs"=>"Stack","Stack"=>"DotStack",_=>"Tabs"};
        host.Update(g);
    }
    void Preferences(Grid area){
        In(area,Hint("只整理这一次，选「便捷收纳」；以后有新文件就整理，选「自动整理」。"));
        var list=new StackPanel();In(area,SettingsScroll(list),1);
        var nav=In(list,SettingsActions());
        In(nav,Btn("便捷收纳",()=>Page("intake")));
        In(nav,Btn(Model.AutoDesktop||Model.AutoDownloads?"自动整理 · 已开启":"自动整理 · 已关闭",()=>Page("organize")));
        In(nav,Btn("整理历史",()=>Page("journal")));
        SectionTitle(list,"启动与显示","每块屏幕单独记住位置和大小。第一次使用新屏幕时，自动调整布局。");
        void Toggle(string label,bool value,Action change){
            var check=In(list,new CheckBox{Style=(Style)Controls["TideSwitch"],Height=46,Content=Text(label,14),IsChecked=value});
            AutomationProperties.SetName(check,label);
            void Changed(object sender,RoutedEventArgs args){change();host.Save();}
            check.Checked+=Changed;check.Unchecked+=Changed;
        }
        Toggle("下次启动恢复已放置的组件",Model.Restore,()=>Model.Restore=!Model.Restore);
        In(list,Hint("登录时启动潮汐后恢复上次显示的卡片或圆环。收起只隐藏组件，不暂停自动整理。"));
        Toggle("全屏隐藏，完全遮挡时暂停刷新",Model.Suspend,()=>Model.Suspend=!Model.Suspend);
        Toggle("贴边时保留整环（关闭时只露等大半环）",Model.FullAtEdge,()=>{
            Model.FullAtEdge=!Model.FullAtEdge;host.Ring?.AlignEdge();
        });
        Toggle("跟随关联目录与默认材质（保留手动外观）",Model.Follow,()=>Model.Follow=!Model.Follow);
        SectionTitle(list,"切换与分组","拖动卡片标题到另一张卡片中央合并；把标签拖回桌面可拆出。");
        Toggle("滚轮切换分组",Model.Wheel,()=>Model.Wheel=!Model.Wheel);
        Toggle("悬停切换标签",Model.HoverSwitch,()=>Model.HoverSwitch=!Model.HoverSwitch);
        SectionTitle(list,"关联 DeskBox","只读取目录和布局，不会修改原来的桌面。");
        var actions=In(list,SettingsActions());
        In(actions,Btn("检查关联目录",()=>host.Follow(true)));
        In(actions,Btn("补充新发现的 DeskBox 分组",ImportNew));
        In(list,Hint("仅读取本地布局、分类路径和文件顺序。不会导入聊天、剪贴板、笔记、账号或第三方代码。"));
    }
    async void ImportNew(){
        var token=lifetime.Token;
        try{
            var other=await Task.Run(()=>SpaceLayout.Snapshot(SpaceLayout.DeskData));
            if(token.IsCancellationRequested)return;
            if(other==null){Notify("没有可读取的来源");return;}
            var current=Model.Groups.SelectMany(g=>g.Tabs).Select(t=>t.Original).ToHashSet();
            int n=0;
            foreach(var g in other.Groups){
                g.Tabs.RemoveAll(t=>current.Contains(t.Original));
                if(g.Tabs.Count==0||Model.Groups.Count>=128)continue;
                g.Index=0;g.Scenes.Clear();Model.Groups.Add(g);n++;
            }
            host.Save();Render();Notify($"新增 {n} 组，不改已放置组件");
        }catch{if(Alive)Notify("没有可读取的布局");}
    }
    void AddView(Grid area){
        In(area,Text("  添加组件",18,ink,true));
        var list=new StackPanel();In(area,Scroll(list),1);
        In(list,Hint("组件先加入预览。确认后可单独放置或加入场景。"));
        var grid=In(list,new UniformGrid{Columns=3});
        foreach(var (kind,label,glyph) in Types){
            var line=Row();In(line,Glyph(glyph,20,accent)).Margin=new(3,0,8,0);In(line,Text(label,14,ink,true));
            In(grid,ActionTile(line,label,()=>{
                if(Model.Groups.Count>=128){Notify("组件已满");return;}
                string path="";
                if(kind=="File"){
                    var dialog=new Microsoft.Win32.OpenFolderDialog{Title="选取要映射的本地文件夹"};
                    if(dialog.ShowDialog(this)!=true)return;
                    path=dialog.FolderName;
                    if(!SpaceLayout.ValidFolder(path)){Notify("请选择本地普通文件夹");return;}
                }
                var g=Model.Add(kind,kind=="File"?new DirectoryInfo(path).Name:label,path);
                page=kind=="Custom"?"edit":"home";host.Select(g);
            },true,62));
        }
        In(list,Hint("桌面分类按类型生成动态视图。文件收纳映射现有文件夹，拖入只建立引用，拖出按复制接力。"));
    }
    void Edit(Grid area,SpaceGroup g){
        var item=g.Active;
        In(area,Text("  编辑组件",18,ink,true));
        var list=new StackPanel();In(area,Scroll(list),1);
        In(list,Hint("组件名称"));var name=In(list,Input(item.Title,"名称",46));
        TextBox? custom=null,accept=null;
        if(item.Kind=="File"){
            In(list,Hint("便捷收纳 · 接收扩展名或分类，用逗号隔开。扩展名优先，* 接收未匹配项。"));
            accept=In(list,Input(item.Accept,"如 pdf,docx,文档",160));
        }
        if(item.Kind=="Custom"){
            In(list,Hint("内容 · 可用 {时间}、{日期}、{天气}、{歌曲}、{待办}，不执行脚本。"));
            custom=In(list,Input(item.Text,"卡片模板",3000));custom.Height=120;
            custom.TextWrapping=TextWrapping.Wrap;custom.AcceptsReturn=true;
        }
        if(item.Kind is "File" or "Desk"){
            In(list,Hint("自定义堆叠 · 每行示例：设计=psd,ai,svg  。同一扩展名只分给一组。"));
            custom=In(list,Input(string.Join("\n",item.Rules.GroupBy(p=>p.Value).Select(p=>p.Key+"="+string.Join(",",p.Select(s=>s.Key)))),"分类规则",3000));
            custom.AcceptsReturn=true;custom.Height=80;custom.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        }
        var buttons=In(list,new WrapPanel());
        In(buttons,Btn("保存",()=>{
            if(string.IsNullOrWhiteSpace(name.Text)){Notify("请输入名称");return;}
            if(accept!=null&&!CheckAccept(accept.Text,item))return;
            if(custom!=null&&item.Kind=="Custom")item.Text=custom.Text;
            else if(custom!=null){
                Dictionary<string,string> rules=new();
                foreach(string raw in custom.Text.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)){
                    var line=raw.Split('=',2,StringSplitOptions.TrimEntries);
                    if(line.Length!=2||line[0].Length==0||line[1].Length==0){Notify("格式应为 分类名称=扩展名,扩展名");return;}
                    foreach(string e in line[1].Split([',','，'],StringSplitOptions.TrimEntries)){
                        var ext=e.TrimStart('.').ToLowerInvariant();
                        if(ext.Length==0||!rules.TryAdd(ext,line[0])){Notify("扩展名为空或重复");return;}
                    }
                }
                item.Rules=rules;if(rules.Count>0)item.Categories=true;
            }
            if(accept!=null)item.Accept=accept.Text.Trim();
            item.Title=name.Text.Trim();page="home";host.Update(g);
        },true));
        In(buttons,Btn("返回",()=>Page("home")));
        if(g.Tabs.Count>1){
            In(buttons,Btn("左移标签",()=>Reorder(g,-1)));In(buttons,Btn("右移标签",()=>Reorder(g,1)));
        }
        In(list,Hint("合入其他组 · 也可以拖动左侧组件"));
        var peers=In(list,new WrapPanel());
        foreach(var other in Model.Groups.Where(x=>x!=g&&!x.Locked))
            In(peers,Btn(other.Active.Title,()=>{if(!g.Locked){page="home";host.Merge(g,other);}else Notify("请先解除位置锁定");}));
        if(Model.Groups.Count>1||g.Tabs.Count>1)
            In(list,Btn("从潮汐移除此组件…",()=>{
                if(MessageBox.Show(this,"移除该组件及其潮汐本地内容？不会删除文件或更改 DeskBox。","移除组件",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                g.Tabs.Remove(item);
                if(g.Tabs.Count==0)Model.Groups.Remove(g);else g.Index=0;
                page="home";host.Sync();host.Update(g);
            }));
    }
    void Reorder(SpaceGroup g,int step){
        var next=(g.Index+step+g.Tabs.Count)%g.Tabs.Count;
        (g.Tabs[next],g.Tabs[g.Index])=(g.Tabs[g.Index],g.Tabs[next]);
        g.Index=next;host.Update(g);
    }
    int wheelRemainder;
    long lastWheel;
    FrameworkElement Tabs(SpaceGroup g){
        Panel tabs=g.Navigation=="EqualTabs"?new UniformGrid{Rows=1}:Row();
        var group=Sheet("40");
        group.Height=40;group.VerticalAlignment=VerticalAlignment.Center;
        tabs.VerticalAlignment=VerticalAlignment.Center;
        if(g.Navigation=="Stack"){
            In(tabs,Mini("\uE76B","上一个",()=>host.Switch(g,(g.Index+g.Tabs.Count-1)%g.Tabs.Count)));
            In(tabs,Text($"  {g.Active.Title}   {g.Index+1} / {g.Tabs.Count}  ",13));
            In(tabs,Mini("\uE76C","下一个",()=>host.Switch(g,(g.Index+1)%g.Tabs.Count)));
        }else for(int i=0;i<g.Tabs.Count;i++){
            int n=i;string title=g.Tabs[i].Title;
            var b=g.Navigation=="DotStack"?Btn(n==g.Index?"●":"○",()=>host.Switch(g,n),n==g.Index,28):
                Hub?Btn(title,()=>host.Switch(g,n),n==g.Index,29):
                ActionTile(Text(title,14,n==g.Index?ink:secondary,n==g.Index),title,()=>host.Switch(g,n),n==g.Index,30,7);
            b.Height=30;b.VerticalAlignment=VerticalAlignment.Center;
            if(b.Content is Border cell&&cell.Child is TextBlock label){
                label.TextAlignment=TextAlignment.Center;
                label.VerticalAlignment=VerticalAlignment.Center;
            }
            if(!Hub&&n==g.Index)b.Loaded+=(_,_)=>b.BringIntoView();
            b.ToolTip=title;AutomationProperties.SetName(b,title);
            if(!Hub&&!g.Locked)AttachTab(b,g,n,group,tabs);
            b.MouseEnter+=(_,_)=>{
                if(!Model.HoverSwitch||n==g.Index||Mouse.LeftButton==MouseButtonState.Pressed)return;
                hoverAction=()=>{if(b.IsMouseOver)host.Switch(g,n);};hoverDelay.Start();
            };
            b.MouseLeave+=(_,_)=>{hoverDelay.Stop();hoverAction=null;};
            In(tabs,b);
        }
        if(g.Navigation=="EqualTabs")In(group,tabs);
        else In(group,new ScrollViewer{Content=tabs,HorizontalScrollBarVisibility=ScrollBarVisibility.Hidden,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled});
        group.PreviewMouseWheel+=(_,e)=>{
            if(!Model.Wheel||e.Delta==0)return;
            e.Handled=true;
            long now=Environment.TickCount64;
            if(now-lastWheel>220||Math.Sign(wheelRemainder)!=Math.Sign(e.Delta))wheelRemainder=0;
            lastWheel=now;wheelRemainder+=e.Delta;
            if(Math.Abs(wheelRemainder)<120)return;
            int delta=Math.Sign(wheelRemainder);wheelRemainder=0;
            host.Switch(g,(g.Index+g.Tabs.Count-delta)%g.Tabs.Count);
        };
        return group;
    }
    FrameworkElement Floating(SpaceGroup g){
        var root=Sheet("44 *");
        // Alpha zero in a layered window lets clicks fall through to the desktop.
        root.Margin=new(9,0,9,6);root.Background=CardSkin.Seal(new SolidColorBrush(Color.FromArgb(1,127,127,127)));
        var head=In(root,Sheet("*","31 * a"));
        head.SnapsToDevicePixels=true;
        Border? handle=null;
        if(!g.Locked){
            handle=In(head,new Border{Width=31,Height=40,Cursor=Cursors.SizeAll,Background=Brushes.Transparent,
                ToolTip="拖动整张卡片 · 按住 Alt 也能从分类标签跨屏拖动，不合组",Child=Glyph("\uE700",13,secondary)});
            AutomationProperties.SetName(handle,"拖动整张卡片");
            DragHandle(root,blank:true);
        }
        var grab=In(head,new Border{Background=Brushes.Transparent,Padding=new(3,0,5,0)},0,1);
        if(g.Tabs.Count>1)grab.Child=Tabs(g);
        else{
            var title=Text(g.Active.Title,14,ink,true);
            title.Margin=new(9,0,0,0);grab.Child=title;
        }
        if(!g.Locked)grab.Cursor=Cursors.SizeAll;
        In(root,Widget(g.Active),1);
        var buttons=In(head,Row(),0,2);
        if(showSearch!=null)In(buttons,Mini("\uE721","搜索文件",()=>showSearch?.Invoke(null)));
        void More(){
            var menu=new Forms.ContextMenuStrip{ShowImageMargin=false};
            if(!g.Locked)menu.Items.Add("自由组合分类…",null,(_,_)=>CombineMenu(g,g.Index));
            if(host.MultiScreen&&!g.Locked)menu.Items.Add("移到下一屏并恢复布局",null,(_,_)=>host.NextScreen(g));
            if(g.Tabs.Count>1&&!g.Locked)menu.Items.Add("拆出当前标签",null,(_,_)=>host.Split(g));
            menu.Items.Add(g.Compact?"始终展开":"切换为靠近展开",null,(_,_)=>{g.Compact=!g.Compact;host.Update(g);});
            menu.Items.Add("打开潮汐栖境",null,(_,_)=>{Model.Selected=g.Id;host.Open();host.Hub?.Page("home");});
            menu.Items.Add("这张卡片的外观",null,(_,_)=>{Model.Selected=g.Id;host.Open();host.Hub?.Page("individual");});
            menu.Items.Add("从当前场景收起",null,(_,_)=>host.Pin(g,false));
            GlassMenu.Show(menu);
        }
        In(buttons,Mini("\uE712","卡片选项",More));
        head.MouseRightButtonUp+=(_,e)=>{e.Handled=true;More();};
        Border? grip=null;
        if(!g.Locked){
            grip=In(root,new Border{Width=17,Height=17,Background=Brushes.Transparent,Child=Glyph("\uE788",12,secondary),
                HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Bottom},1);
            DragHandle(grip,true);
        }
        // Reserve the hit areas even at rest so the tabs never shift under the pointer.
        void Chrome(bool animate){
            bool visible=root.IsMouseOver||buttons.IsKeyboardFocusWithin;
            buttons.IsHitTestVisible=visible;
            void Fade(UIElement element){
                double current=element.Opacity,target=visible?1:0;
                element.Opacity=target;
                element.BeginAnimation(OpacityProperty,animate&&Motion?Slide(current,target,125):null);
            }
            Fade(buttons);if(grip!=null)Fade(grip);if(handle!=null)Fade(handle);
        }
        Chrome(false);
        root.MouseEnter+=(_,_)=>Chrome(true);root.MouseLeave+=(_,_)=>Chrome(true);
        buttons.IsKeyboardFocusWithinChanged+=(_,_)=>Chrome(true);
        return root;
    }
}
