using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Text.Json;

namespace TideDock.Space;
internal sealed partial class SpaceWindow {
    void SectionTitle(StackPanel list,string title,string help){
        var heading=In(list,Text(title,15,ink,true));
        heading.Margin=new(8,15,8,0);
        var hint=In(list,Hint(help));hint.Margin=new(8,5,8,6);
    }
    void Extras(Grid area){
        var list=new StackPanel();In(area,SettingsScroll(list),1);
        void Note(string s)=>In(list,Hint(s)).Margin=new(8,9,6,9);
        void Switch(string label,bool current,Action<bool> set){
            var control=In(list,new CheckBox{Style=(Style)Controls["TideSwitch"],Height=46,Content=Text(label,14),IsChecked=current});
            AutomationProperties.SetName(control,label);
            control.Click+=(_,_)=>{
                try{set(control.IsChecked==true);current=control.IsChecked==true;host.Save();}
                catch{control.IsChecked=current;Notify("未应用，请检查权限或其他版本的注册");}
            };
        }
        void Selection(string label,string[] items,string selected,Action<string> apply){
            var row=In(list,Sheet("46","* a"));In(row,SettingLabel(label));
            In(row,Pick(label,items,selected,apply,220),0,1);
        }
        if(page=="intake"){
            SectionTitle(list,"这次要整理什么？","选好文件后先预览，再选择放到哪里。点「确认收纳」前不会动原件。");
            var sources=In(list,SettingsActions());
            In(sources,Btn("选择文件…",()=>host.Pick(this)));
            In(sources,Btn("粘贴已复制的文件",host.Paste));
            In(sources,Btn("预览桌面文件",host.QuickDesktop));
            SectionTitle(list,"收纳后，原文件还在吗？","看预览中每个文件旁边的操作。文件夹只添加引用。");
            Note("引用　只在卡片和圆环里增加入口，原件留在原处。取消引用不会删除文件。");
            Note("复制　在潮汐自建分区保存一份副本，原件保留。遇到同名文件会自动编号。");
            Note("移动　桌面预览里另选「移动原件…」并确认，文件才会离开桌面。可在「整理历史」中还原。");
            SectionTitle(list,"从右键菜单收纳","开启后，在资源管理器右键单个本地文件即可预览。Windows 11 请在「显示更多选项」里找。");
            Switch("资源管理器右键 · 便捷收纳",SpaceShell.Installed,SpaceShell.Register);
            SectionTitle(list,"以后也想这样整理？","新建分区指定文件放在哪里，再到「自动整理」选择监听的目录。");
            var more=In(list,SettingsActions());
            In(more,Btn("新建分区",()=>CreatePartition([])));
            In(more,Btn("设置自动整理",()=>Page("organize")));
            return;
        }
        if(page=="tools"){
            SectionTitle(list,"显示或收起","只影响潮汐卡片与圆环，不隐藏 Windows 图标。双击收纳优先于双击隐藏图标。");
            Switch("双击桌面空白处显示或收起收纳",Model.DoubleSpace,v=>{Model.DoubleSpace=v;host.Gesture();});
            Switch("显示桌面后恢复卡片（Win + D）",Model.KeepDesktop,v=>Model.KeepDesktop=v);
            Selection("全局收纳快捷键",SpaceHost.Shortcuts,Model.SpaceKey,x=>{if(!host.Hotkey(x)){Render();Notify("快捷键已被占用，已保留原设置");}});
            SectionTitle(list,"桌面图标与底栏位置",App.SpaceDock?.Layouts.Status??"请启动潮汐坞");
            var row=In(list,SettingsActions());
            foreach(bool recall in new[]{false,true}){
                In(row,Btn(recall?"还原本屏布局":"记住本屏布局",()=>{
                    if(App.SpaceDock?.Layouts is not {} memory)return;
                    if(recall&&MessageBox.Show(this,"按当前屏幕组合的手动快照还原 Windows 桌面图标与底栏排列？","还原布局",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
                    memory.Command(recall);Notify(memory.Status);
                })).IsEnabled=App.SpaceDock?.Layouts.Ready==true;
            }
            Note("桌面图标由潮汐坞的多屏布局记忆管理。使用其他收纳软件时，请勿同时还原两套布局。");
            return;
        }
        if(page=="organize"){
            SectionTitle(list,"1　从哪里收文件？","只处理开启后新到的文件。收起卡片不会暂停整理；要停止，请关闭下面两个开关。");
            var roots=SpaceHost.Sources();
            Switch("自动整理桌面新文件",Model.AutoDesktop,v=>{Model.AutoDesktop=v;host.WatchNew();});
            Note(roots[0]);
            Switch("自动整理下载完成的文件",Model.AutoDownloads,v=>{Model.AutoDownloads=v;host.WatchNew();});
            Note(roots[1]);
            Selection("文件稳定后整理延迟",new[]{1,2,5,10,15,30,60,Model.FilingDelay}.Distinct().Order().Select(n=>n+" 秒").ToArray(),
                Model.FilingDelay+" 秒",s=>{Model.FilingDelay=int.Parse(s.Split(' ')[0]);host.Save();});
            SectionTitle(list,"2　哪些文件放到哪里？","例：接收填「文档」，排除填「pdf,txt」，就会收取 PDF 和 TXT 以外的文档。输入后点空白处保存。");
            Note("先匹配扩展名，再匹配子类（表格、演示、音频等），最后匹配大类（图片、影音等）。* 接收剩余文件。");
            void Field(string title,string value,Action<string> apply){
                var row=In(list,Sheet("46","* 320"));
                In(row,SettingLabel(title));
                var input=In(row,Input(value,title,500),0,1);
                input.LostKeyboardFocus+=(_,_)=>{apply(input.Text.Trim());host.Save();};
            }
            var folders=Model.Folders();
            var linked=folders.Where(t=>!t.Managed).ToArray();
            var labels=linked.Select((t,i)=>$"{i+1} · {t.Title}").ToArray();
            foreach(var r in Model.FilingRules){
                int index=Array.FindIndex(linked,r.For);
                string title=index<0?"未绑定 · "+(r.Include==""?"新规则":r.Include):linked[index].Title;
                if(index<0)Note("「"+(r.Include==""?"新规则":r.Include)+"」还没有对应的文件夹。请先在下方选择目标，否则这条规则不会生效。");
                Switch(title+" · 仅引用",r.Enabled,b=>r.Enabled=b);
                Selection("显示在哪个文件夹",["未绑定",..labels],index<0?"未绑定":labels[index],s=>{
                    int i=Array.IndexOf(labels,s);
                    r.Widget="";r.Target=i<0?"":linked[i].Id;
                    host.Save();Render();
                });
                Field("接收规则 · "+title,r.Include,s=>r.Include=s);
                Field("排除扩展名 · "+title,r.Exclude,s=>r.Exclude=s);
            }
            if(linked.Length>0)In(list,Btn("新增引用规则",()=>{Model.FilingRules.Add(new());host.Save();Render();}));
            SectionTitle(list,"移动到自建分区","上面的引用规则只增加入口。下面的分区会移动原件，可在整理历史里还原。快捷方式只引用，程序、临时文件和超过 100 MiB 的文件跳过。");
            foreach(var t in folders.Where(t=>t.Managed&&t.Original=="")){
                Switch(t.Title+" · 移动原件",t.AutoReceive,b=>t.AutoReceive=b);
                Field("接收规则 · "+t.Title,t.Accept,s=>t.Accept=s);
                Field("排除扩展名 · "+t.Title,t.Exclude,s=>t.Exclude=s);
            }
            var buttons=In(list,SettingsActions());
            In(buttons,Btn("新建分区",()=>CreatePartition([])));
            In(buttons,Btn("预览现有桌面",host.QuickDesktop));
            In(buttons,Btn("查看整理历史",()=>Page("journal")));
            return;
        }
        var life=lifetime.Token;
        if(page=="journal"){
            SectionTitle(list,"找回移动过的文件","可以单独还原，也可以撤销一批。原位置已有同名文件时跳过，不覆盖。");
            if(host.Book.Blocked){Note("历史文件异常，移动和还原已暂停。");return;}
            if(host.Filing){Note("正在整理…");In(list,Btn("刷新",Render));return;}
            var rows=host.Book.Rows.ToArray();
            if(rows.Length==0){Note("还没有原件移动记录。复制、添加引用和分组不会移动文件。");return;}
            async void Undo(Filed[] items){
                if(MessageBox.Show(this,$"还原 {items.Length} 个文件？同名或内容已变化时不会覆盖。","撤销整理",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
                await host.UndoFiles(items);if(!life.IsCancellationRequested)Render();
            }
            In(list,Btn("撤销最近一批",()=>Undo(rows.Where(r=>r.Batch==rows[0].Batch).ToArray()),true));
            foreach(var r in rows){
                var row=In(list,Sheet("58","* a"));
                var col=In(row,new StackPanel{VerticalAlignment=VerticalAlignment.Center});
                In(col,Text(r.When.ToLocalTime().ToString("MM-dd HH:mm")+"     "+Path.GetFileName(r.Source),14));
                In(col,Text(r.Source+" → "+r.Destination,12,secondary)).ToolTip=r.Destination;
                In(row,Btn("还原",()=>Undo([r])),0,1);
            }
            return;
        }
        if(page=="repairs"){
            SectionTitle(list,"快捷方式打不开？","先扫描桌面和自建分区里的快捷方式，再选新的目标。修复前会备份旧链接，不会启动程序。");
            var scan=In(list,Btn("检查失效快捷方式",()=>{},true));
            var results=In(list,new StackPanel());
            scan.AddHandler(Button.ClickEvent,new RoutedEventHandler(async (_,_)=>{
                scan.IsEnabled=false;results.Children.Clear();
                var dirs=Model.Folders().Where(t=>t.Managed&&t.Original=="").Select(t=>t.Folder).Prepend(SpaceHost.Sources()[0]).ToArray();
                var broken=await Task.Run(()=>SpaceRepairs.Scan(dirs));
                if(life.IsCancellationRequested)return;
                scan.IsEnabled=true;
                In(results,Hint($"发现 {broken.Count} 个疑似失效的本地链接。"));
                foreach(var entry in broken){
                    var row=In(results,Sheet("52","* a"));
                    In(row,Text(Path.GetFileName(entry.FileName)+"    "+entry.OldTarget)).ToolTip=entry.FileName;
                    In(row,Btn("选择新目标",()=>{
                        var picker=new Microsoft.Win32.OpenFileDialog{Title="指定新目标",CheckFileExists=true,DereferenceLinks=false};
                        if(picker.ShowDialog(this)!=true)return;
                        if(MessageBox.Show(this,entry.FileName+"\n\n"+entry.OldTarget+"\n→ "+picker.FileName+"\n\n保留原启动参数，仅修复可信快捷方式。","确认替换目标",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
                        try{SpaceRepairs.Repair(entry,picker.FileName,Path.Combine(App.Home,"TideSpace","快捷方式备份"));results.Children.Remove(row);Notify("已备份并修复");}
                        catch{Notify("请确认类型相同、文件未变且可写");}
                    }),0,1);
                }
            }),true);
            return;
        }
        SectionTitle(list,"找回刚复制的内容","只保留本次运行最近 30 项，图片最多 3 张。关掉记录或退出潮汐就会清空，固定项也一样。");
        Note("会跳过隐私格式和部分敏感文本，但并非所有机密内容都能识别。");
        Switch("记录新复制的文本、文件和小图",Model.Clips,v=>{
            if(!host.Record(v))throw new IOException();
            Model.Clips=v;Render();
        });
        var blacklist=In(list,Input(Model.ClipExcept,"不记录的进程名",500));
        blacklist.LostKeyboardFocus+=(_,_)=>{Model.ClipExcept=blacklist.Text;host.Save();};
        Note("排除进程名（逗号分隔），例如 Weixin.exe,QQ.exe。密码管理器和系统隐私标记默认跳过。");
        var bar=In(list,SettingsActions());
        In(bar,Btn("刷新",Render));In(bar,Btn("清空未固定",()=>{host.Clips.RemoveAll(c=>!c.Pinned);Render();}));
        foreach(var clip in host.Clips.OrderByDescending(c=>c.Pinned)){
            var row=In(list,Sheet("46","* a"));
            In(row,Text(clip.Source+"   ·   "+clip.Title,13));
            var actions=In(row,Row(),0,1);
            In(actions,Btn(clip.Pinned?"取消固定":"固定",()=>{clip.Pinned=!clip.Pinned;Render();}));
            In(actions,Btn("复制",()=>{clip.Copy();Notify("已复制");}));
            if(clip.Files.Length>0){
                In(actions,Btn("收纳",()=>host.Quick(clip.Files)));
                In(actions,Btn("发到岛",()=>{
                    string data=Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(clip.Files));
                    if(data.Length>23980){Notify("路径过长，请分批发送");return;}
                    host.Island("spaceShelf:"+data);
                }));
            }
            In(actions,Btn("移除",()=>{host.Clips.Remove(clip);Render();}));
        }
    }
}
