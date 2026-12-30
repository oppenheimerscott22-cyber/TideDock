using System.Runtime.InteropServices;
namespace TideDock.Panels;

public sealed partial class DesktopPanel {
    [DllImport("shell32.dll",EntryPoint="SHCreateItemFromParsingName",CharSet=CharSet.Unicode,ExactSpelling=true,PreserveSig=false)]
    static extern void ParseMenuItem(string path,nint context,in Guid iid,out nint item);
    [DllImport("user32.dll")]
    static extern uint GetClipboardSequenceNumber();
    static bool Editable(string path){
        try{
            if(!ValidSource(path)||!PlainFolder(Path.GetDirectoryName(path)!)||
                new DriveInfo(path).DriveType!=DriveType.Fixed)return false;
            return (File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.System))==0;
        }catch{return false;}
    }
    static int ShellBatch(string[] paths,string? dest){
        var op=(IBinOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new("3AD05575-8857-4850-9277-11B85BDB8E09"),true)!)!;
        nint parent=0;
        var iid=new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");
        try{
            if(dest!=null){
                if(!PlainFolder(dest))throw new IOException();
                ParseMenuItem(dest,0,iid,out parent);
            }
            // Move conflicts get a unique name. Recycling requests undo and
            // a Windows warning if the destination cannot support recycling.
            op.SetOperationFlags(dest==null?0x80000u|0x4000|0x40|0x04:0x614u|0x08);
            var queued=new List<string>();
            foreach(var path in paths){
                if(!Editable(path))continue;
                if(dest!=null&&(PathOrder.Equals(dest,Path.GetDirectoryName(path))||PathOrder.Equals(dest,path)||
                    dest.StartsWith(path+"\\",StringComparison.OrdinalIgnoreCase)))continue;
                ParseMenuItem(path,0,iid,out var item);
                try{
                    if(dest==null)op.DeleteItem(item,0);
                    else op.MoveItem(item,parent,0,0);
                    queued.Add(path);
                }finally{Marshal.Release(item);}
            }
            if(queued.Count>0)op.PerformOperations();
            return queued.Count(p=>!Path.Exists(p));
        }finally{if(parent!=0)Marshal.Release(parent);ReleaseBinObject(op);}
    }
    static void RenameEntry(string path,string name){
        if(!Editable(path)||string.IsNullOrWhiteSpace(name)||name!=name.Trim()||name.EndsWith('.')||
            name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||
            System.Text.RegularExpressions.Regex.IsMatch(name,@"^(con|prn|aux|nul|com[1-9]|lpt[1-9])\s*(\.|$)",System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new ArgumentException();
        string next=Path.Combine(Path.GetDirectoryName(path)!,name);
        if(Directory.Exists(path))Directory.Move(path,next);else File.Move(path,next,false);
    }
    void WireFileMenu(Grid shell,Grid root,FileSide side,Action refresh){
        var list=side.List;
        Point anchor=new(165,155);
        string[] Selected()=>list.SelectedItems.Cast<Item>().Select(x=>x.Path).Distinct(PathOrder).ToArray();
        bool CanChange()=>side.Path is not (Computer or Sources or InboxRoots);
        void Hide()=>closePreview?.Invoke();
        void Fly(FrameworkElement content,double width,double height){
            Hide();
            var scrim=Put(shell,new Canvas{Background=Brushes.Transparent});
            double x=Math.Clamp(anchor.X,6,Math.Max(6,shell.ActualWidth-width-6));
            double y=Math.Clamp(anchor.Y,6,Math.Max(6,shell.ActualHeight-height-6));
            var stack=Box();
            var blur=new VisualBrush(root){ViewboxUnits=BrushMappingMode.Absolute,Viewbox=new Rect(x,y,width,height),Stretch=Stretch.Fill};
            Put(stack,new Border{Background=blur,Effect=new System.Windows.Media.Effects.BlurEffect{Radius=20},IsHitTestVisible=false});
            Put(stack,Tile(content,B(dark?"#DA1C222A":"#E5F6F6F6"),13,8,Line));
            stack.Width=width;stack.Height=height;
            stack.Clip=new RectangleGeometry(new Rect(0,0,width,height),13,13);
            scrim.Children.Add(stack);Canvas.SetLeft(stack,x);Canvas.SetTop(stack,y);
            void Close(){
                if(!shell.Children.Contains(scrim))return;
                shell.Children.Remove(scrim);filePreviewKey=null;closePreview=null;
                if(list.IsVisible)list.Focus();
            }
            closePreview=Close;
            filePreviewKey=e=>{
                if(e.Key==Key.Escape){Close();return true;}
                if(e.Key is Key.F5 or Key.F6 || Keyboard.Modifiers==ModifierKeys.Control&&e.Key is Key.P or Key.T or Key.W or Key.Tab or Key.L or Key.K or Key.F){Close();}
                return false;
            };
            scrim.MouseDown+=(_,e)=>{if(e.OriginalSource==scrim){e.Handled=true;Close();}};
            FileReveal(stack);
        }
        void Copy(bool cut){
            var paths=Selected();Hide();
            if(paths.Length==0||cut&&!CanChange())return;
            try{
                var data=new DataObject(DataFormats.FileDrop,paths,false);
                data.SetData("Preferred DropEffect",new MemoryStream(BitConverter.GetBytes(cut?2:1)));
                Clipboard.SetDataObject(data,true);
                Note($"已{(cut?"剪切":"复制")} {paths.Length} 项");
            }catch{Note("剪贴板忙，请稍后重试");}
        }
        async void Run(string[] paths,string? dest,bool move,uint seq=0){
            Hide();if(copying||paths.Length==0)return;
            copying=true;
            try{
                string result;
                if(move){
                    int count=await BinThread(()=>ShellBatch(paths,dest));
                    if(dest!=null&&count==paths.Length&&GetClipboardSequenceNumber()==seq)Clipboard.Clear();
                    result=$"{(dest==null?"移到回收站":"移动")} {count} 项 · 跳过或未完成 {paths.Length-count} 项";
                }else{
                    var done=await Task.Run(()=>CopyBatch(paths,dest!));
                    result=$"复制完成 {done.copied} 项 · 跳过 {done.failed} 项";
                }
                if(!dead)Note(result);
            }catch{if(!dead)Note("部分操作可能未完成，请检查路径和权限");}
            finally{copying=false;if(!dead&&page==0)refresh();}
        }
        void Paste(){
            Hide();if(Virtual(side.Path)){Note("请进入目标文件夹后粘贴");return;}
            try{
                uint seq=GetClipboardSequenceNumber();
                var data=Clipboard.GetDataObject();
                if(data?.GetData(DataFormats.FileDrop) is not string[] files){Note("剪贴板中没有文件");return;}
                bool move=data.GetData("Preferred DropEffect") is MemoryStream ms&&ms.ToArray() is [2,0,0,0];
                if(seq==GetClipboardSequenceNumber())Run(files.Distinct(PathOrder).ToArray(),side.Path,move,seq);
            }catch{Note("无法读取剪贴板");}
        }
        void Prompt(bool rename){
            var paths=Selected();
            if(!CanChange()||paths.Length==0||rename&&paths.Length!=1||copying)return;
            var box=Box("*","34 44 42");
            Put(box,Txt(rename?"重命名":$"将所选 {paths.Length} 项移到系统回收站？",14,Ink,true));
            TextBox? input=null;
            if(rename)input=Field(box,"新名称",0,1,Path.GetFileName(paths[0]));
            else Put(box,Txt(paths[0]+(paths.Length>1?" 等":""),13,Soft),0,1);
            void Submit(){
                if(!rename){Run(paths,null,true);return;}
                try{RenameEntry(paths[0],input!.Text);Hide();refresh();Note("已重命名");}
                catch{Note("名称无效、已存在或文件正在使用");}
            }
            var actions=Put(box,Row(),0,2);
            Put(actions,Btn(Txt("取消",14,Soft),"取消文件操作",Hide,146));
            Put(actions,Btn(Txt(rename?"保存":"移到回收站",14,Ink,true),rename?"保存新名称":"确认移到回收站",Submit,174,34,Card));
            Fly(box,352,140);
            if(input!=null){
                input.Focus();input.Select(0,Directory.Exists(paths[0])?input.Text.Length:Path.GetFileNameWithoutExtension(paths[0]).Length);
                input.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;Submit();}};
            }else actions.Children[0].Focus();
        }
        void Menu(){
            int n=list.SelectedItems.Count;
            var menu=new StackPanel();
            Put(menu,Pad(Txt(n>0?$"已选 {n} 项":"当前列表",13,Soft,true),10,3,0,5));
            void Add(string icon,string name,string key,Action action,bool enabled){
                var row=Box("30 * 66");
                Put(row,Glyph(icon,15,Ink));Put(row,Txt(name,14,Ink),1);Put(row,Txt(key,12,Soft),2);
                var btn=Put(menu,Btn(row,name,action,0,36));btn.IsEnabled=enabled;btn.Opacity=enabled?1:.42;
            }
            Add("\uE8B3","全选","Ctrl+A",()=>{Hide();list.SelectAll();},list.Items.Count>0);
            Add("\uE8C8","复制","Ctrl+C",()=>Copy(false),n>0);
            Add("\uE8C6","剪切","Ctrl+X",()=>Copy(true),n>0&&CanChange());
            Add("\uE77F","粘贴","Ctrl+V",Paste,!Virtual(side.Path)&&!copying);
            Add("\uE8AC","重命名","F2",()=>Prompt(true),n==1&&CanChange()&&!copying);
            if(CollectInSpace!=null)Add("\uE8B7","便捷收纳","",()=>{
                var paths=Selected();Hide();
                if(paths.Length>0)CollectInSpace?.Invoke(paths);
            },n>0&&!copying);
            Put(menu,new Border{Height=1,Background=Line});
            Add("\uE74D","移到回收站","Del",()=>Prompt(false),n>0&&CanChange()&&!copying);
            Fly(menu,244,CollectInSpace!=null?308:272);menu.Children[1].Focus();
        }
        list.PreviewMouseRightButtonDown+=(_,e)=>{
            e.Handled=true;list.Focus();anchor=e.GetPosition(shell);
            if(ItemsControl.ContainerFromElement(list,e.OriginalSource as DependencyObject) is ListBoxItem row){
                if(!row.IsSelected)list.SelectedItem=row.Content;
            }else list.UnselectAll();
            Menu();
        };
        list.PreviewKeyDown+=(_,e)=>{
            if(e.IsRepeat)return;
            var m=Keyboard.Modifiers;
            Action? command=(m,e.Key) switch{
                (ModifierKeys.Control,Key.A)=>list.SelectAll,
                (ModifierKeys.Control,Key.C)=>()=>Copy(false),
                (ModifierKeys.Control,Key.X)=>()=>Copy(true),
                (ModifierKeys.Control,Key.V)=>Paste,
                (ModifierKeys.None,Key.F2)=>()=>Prompt(true),
                (ModifierKeys.None,Key.Delete)=>()=>Prompt(false),
                (ModifierKeys.Shift,Key.F10) or (ModifierKeys.None,Key.Apps)=>Menu,
                _=>null};
            if(command!=null){e.Handled=true;anchor=list.TranslatePoint(new Point(24,32),shell);command();}
        };
    }
}
