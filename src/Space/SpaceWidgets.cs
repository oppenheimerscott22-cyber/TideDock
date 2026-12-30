using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TideDock.Views;
using SystemHistory=Windows.ApplicationModel.DataTransfer.Clipboard;
using Format=Windows.ApplicationModel.DataTransfer.StandardDataFormats;

namespace TideDock.Space;
internal sealed partial class SpaceWindow {
    FrameworkElement Widget(SpaceItem t){
        var g=Group??Model.Focus;
        switch(t.Kind){
            case "File":case "Desk":return Library(t);
            case "Music":return Player();
            case "QuickCapture":return NoteView(t,g);
            case "Todo":return TasksView(t,g);
            case "Clipboard":return ClipboardView();
            case "Search":case "Link":return Tools(t);
            default:return Glance(t);
        }
    }
    FrameworkElement Glance(SpaceItem item){
        var lines=new StackPanel{Margin=new(12,7,12,7),VerticalAlignment=VerticalAlignment.Center};
        var title=In(lines,Text("",item.Kind=="Glance"?37:item.Kind=="Custom"?19:23,ink,true));
        title.TextWrapping=TextWrapping.Wrap;
        var sub=In(lines,Text("",14,secondary));sub.TextWrapping=TextWrapping.Wrap;sub.Margin=new(0,6,0,6);
        string? last=null;
        void Read(){
            var time=DateTime.Now;
            var now=host.Now();
            var sky=string.IsNullOrWhiteSpace(now.Sky)?"天气暂无数据":now.Sky;
            int pending=Model.Groups.SelectMany(g=>g.Tabs).SelectMany(t=>t.Tasks).Count(t=>!t.Done);
            string text=item.Kind switch{
                "Weather"=>sky,
                "Custom"=>(item.Text.Length==0?"{日期}    {时间}\n{天气}\n{歌曲}":item.Text)
                    .Replace("{日期}",time.ToString("MM 月 dd 日  dddd")).Replace("{时间}",time.ToString("HH:mm"))
                    .Replace("{天气}",sky).Replace("{歌曲}",now.Song??"暂未播放").Replace("{待办}",pending.ToString()),
                _=>time.ToString("HH:mm")};
            string detail=item.Kind switch{
                "Weather"=>string.IsNullOrWhiteSpace(now.Detail)?"沿用顶部岛的天气设置，不额外请求位置。":now.Detail,
                "Custom"=>"",
                _=>$"{time:MM 月 dd 日  dddd}   ·   {pending} 项待办\n{sky}"};
            if(text+detail==last)return;
            last=text+detail;title.Text=text;sub.Text=detail;
        }
        Read();refresh=Read;
        var row=In(lines,new WrapPanel());
        if(item.Kind=="Glance"){
            In(row,Btn("日历",()=>App.Present(2)));In(row,Btn("课表",()=>host.Island("course")));In(row,Btn("计划",()=>host.Island("plans")));
        }else if(item.Kind=="Weather")In(row,Btn("顶部岛",()=>host.Island("popup")));
        return Scroll(lines);
    }
    FrameworkElement Player(){
        var root=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        var head=In(root,Sheet("76","78 *"));head.Margin=new(4);
        var art=In(head,new Image{Width=68,Height=68,Stretch=Stretch.UniformToFill});
        var fallback=In(head,Glyph("\uE8D6",32,accent));fallback.HorizontalAlignment=HorizontalAlignment.Center;
        var names=In(head,new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new(8,0,0,0)},0,1);
        var title=In(names,Text("",16,ink,true));var artist=In(names,Text("",13,secondary));artist.Margin=new(0,5,0,0);
        var buttons=In(root,Row());buttons.HorizontalAlignment=HorizontalAlignment.Center;
        Func<int,Task<bool>>? invoke=null;
        var life=lifetime.Token;
        async void Send(int direction){
            if(invoke==null){host.Island("mediaBubble");return;}
            buttons.IsEnabled=false;
            try{
                bool ok=await invoke(direction);
                if(!life.IsCancellationRequested&&!ok)Notify("播放器未响应或不支持这一操作");
            }catch{if(!life.IsCancellationRequested)Notify("当前会话已变化，请重试");}
            finally{if(!life.IsCancellationRequested)buttons.IsEnabled=true;}
        }
        In(buttons,Mini("\uE892","上一首",()=>Send(-1)));
        var play=In(buttons,Mini("\uE768","播放或暂停",()=>Send(0),true));
        In(buttons,Mini("\uE893","下一首",()=>Send(1)));
        In(buttons,Btn("岛上控制",()=>host.Island("mediaBubble")));
        void Read(){
            var now=host.Now();
            invoke=now.Control;
            title.Text=string.IsNullOrWhiteSpace(now.Song)?"等待播放":now.Song;
            artist.Text=now.Artist??"使用顶部岛音乐会话";
            if(play.Content is Border {Child:TextBlock label})label.Text=now.Playing?"\uE769":"\uE768";
            art.Source=now.Art;fallback.Visibility=now.Art==null?Visibility.Visible:Visibility.Collapsed;
        }
        Read();refresh=Read;
        return Scroll(root);
    }
    FrameworkElement NoteView(SpaceItem t,SpaceGroup group){
        var root=Sheet("* 40");
        var input=In(root,Input(t.Text,"随记 · 仅本机保存",60000));
        input.VerticalContentAlignment=VerticalAlignment.Top;input.AcceptsReturn=true;input.TextWrapping=TextWrapping.Wrap;
        input.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        bool sync=false;
        input.TextChanged+=(_,_)=>{if(!sync){t.Text=input.Text;host.Save();}};
        refresh=()=>{
            if(!input.IsKeyboardFocusWithin&&input.Text!=t.Text){
                sync=true;input.Text=t.Text;sync=false;
            }
        };
        var row=In(root,Row(),1);
        In(row,Btn("复制",()=>{if(t.Text.Length>0)Clipboard.SetText(t.Text);}));
        In(row,Btn("转待办",()=>{
            string note=(input.SelectedText.Length>0?input.SelectedText:t.Text).Trim();
            if(note.Length==0)return;
            var todo=Model.Groups.FirstOrDefault(g=>g.Tabs.Any(i=>i.Kind=="Todo"));
            if(todo==null&&Model.Groups.Count>=128)return;
            todo??=Model.Add("Todo","待办");
            todo.Tabs.First(i=>i.Kind=="Todo").Tasks.Add(new(note[..Math.Min(note.Length,500)],false));
            host.Update(todo,this);Notify("已加入待办");
        }));
        In(row,Btn("潮汐互联",()=>host.Island("tideLink")));
        return root;
    }
    FrameworkElement TasksView(SpaceItem t,SpaceGroup g){
        var root=Sheet("43 *");
        var head=In(root,Sheet("*","* a"));
        var field=In(head,Input("","输入待办，回车添加",500));
        var items=new StackPanel();In(root,Scroll(items),1);
        void Redraw(){
            items.Children.Clear();
            if(t.Tasks.Count==0)In(items,Hint("输入一条待办，按 Enter 保存。"));
            foreach(var todo in t.Tasks.OrderBy(x=>x.Done)){
                var line=In(items,Sheet("a","* a"));
                var text=Text((todo.Done?"✓   ":"○   ")+todo.Text,13,todo.Done?secondary:ink);
                text.TextWrapping=TextWrapping.Wrap;text.Margin=new(2,8,2,8);
                if(todo.Done)text.TextDecorations=TextDecorations.Strikethrough;
                int Find()=>t.Tasks.FindIndex(x=>ReferenceEquals(x,todo));
                In(line,ActionTile(text,todo.Text,()=>{
                    int i=Find();if(i<0)return;
                    t.Tasks[i]=todo with{Done=!todo.Done};Redraw();host.Update(g,this);
                },!todo.Done,0));
                In(line,Mini("\uE711","移除这一条",()=>{
                    int i=Find();if(i<0)return;t.Tasks.RemoveAt(i);Redraw();host.Update(g,this);
                }),0,1);
            }
        }
        void Add(){
            string value=field.Text.Trim();if(value.Length==0)return;
            if(t.Tasks.Count>=300){Notify("请先清理已完成的待办");return;}
            t.Tasks.Insert(0,new(value,false));field.Clear();Redraw();host.Update(g,this);field.Focus();
        }
        field.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;Add();}};
        In(head,Btn("添加",Add,true),0,1);
        Redraw();return root;
    }
    FrameworkElement Tools(SpaceItem t){
        var stack=new StackPanel{Margin=new(10)};
        In(stack,Hint(t.Kind=="Search"?"调用潮汐文件与应用索引，不重复扫描磁盘。":"在文件、智能岛和手机之间接力。拖动文件到任务栏图标可唤起目标应用。"));
        var row=In(stack,new WrapPanel());
        In(row,Btn("超级搜索",App.SuperSearch));
        In(row,Btn("智能收件箱",()=>host.Files(null)));
        In(row,Btn("最近通知",()=>App.Present(2)));
        In(row,Btn("潮汐互联",()=>host.Island("tideLink")));
        In(row,Btn("智能体用量",()=>host.Island("usage")));
        In(row,Btn("性能",()=>host.Island("perf")));
        if(t.Kind=="Link"){
            var drop=In(stack,PanelOf(Hint("将文件拖到这里，确认后复制到智能收件箱"),6,true));
            drop.AllowDrop=true;
            drop.DragOver+=(_,e)=>{
                e.Effects=e.AllowedEffects.HasFlag(DragDropEffects.Copy)&&e.Data.GetDataPresent(DataFormats.FileDrop)?
                    DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;
            };
            drop.Drop+=(_,e)=>{
                e.Handled=true;e.Effects=DragDropEffects.None;
                if(e.Data.GetData(DataFormats.FileDrop) is string[] files){
                    var copy=files.ToArray();
                    Dispatcher.InvokeAsync(()=>ReceiveFiles(copy));
                }
            };
        }
        return Scroll(stack);
    }
    FrameworkElement ClipboardView(){
        var root=Sheet("42 *");
        var top=In(root,Row());var list=new StackPanel();In(root,Scroll(list),1);
        var life=lifetime.Token;
        void Clear(){
            list.Children.Clear();
            In(list,Hint("查看 Windows 历史，或打开潮汐剪贴板管理固定项与文件接力。"));
        }
        async void Read(){
            top.IsEnabled=false;
            try{
                var result=await SystemHistory.GetHistoryItemsAsync();
                if(life.IsCancellationRequested)return;
                list.Children.Clear();
                if(result.Items.Count==0){In(list,Hint("没有可用历史，或系统未开启剪贴板历史。"));return;}
                foreach(var entry in result.Items.Take(25)){
                    var content=entry.Content;
                    string label="其他项目";
                    if(content.Contains(Format.Text)){
                        string value=await content.GetTextAsync();
                        if(life.IsCancellationRequested)return;
                        label=value[..Math.Min(120,value.Length)].Replace('\n',' ');
                    }else if(content.Contains(Format.Bitmap))label="图片";
                    else if(content.Contains(Format.StorageItems))label="文件";
                    var row=In(list,Btn(label,()=>{
                        var status=SystemHistory.SetHistoryItemAsContent(entry);
                        Notify(status==Windows.ApplicationModel.DataTransfer.SetHistoryItemAsContentStatus.Success?"已复制":"该历史项已失效");
                    },false,36));row.HorizontalAlignment=HorizontalAlignment.Stretch;
                }
            }catch{if(!life.IsCancellationRequested){Clear();Notify("系统未允许读取剪贴板历史");}}
            finally{if(!life.IsCancellationRequested)top.IsEnabled=true;}
        }
        In(top,Btn("查看历史",Read,true));In(top,Btn("隐藏内容",Clear));
        In(top,Btn("潮汐",()=>{host.Open();host.Hub?.Page("clipboard");}));
        Clear();return root;
    }
}
