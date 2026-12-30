namespace TideDock.Panels;

public sealed partial class DesktopPanel {
    sealed record Slice(string Name,string Path,bool Directory,long Size);
    static (Slice[] slices,long total,long count) MeasureSpace(string path,Action<long> report,CancellationToken cancel){
        long total=0,count=0;
        var biggest=new PriorityQueue<Slice,long>();
        var timer=Stopwatch.StartNew();
        void Count(){
            cancel.ThrowIfCancellationRequested();
            if((++count&2047)==0){
                if(timer.ElapsedMilliseconds>350){report(count);timer.Restart();}
                Thread.Sleep(2);
            }
        }
        foreach(var entry in SafeEntries(path)){
            Count();
            long size=0;
            if(entry is FileInfo single)size=single.Length;
            else{
                var folders=new Stack<string>();folders.Push(entry.FullName);
                while(folders.TryPop(out var dir)){
                    cancel.ThrowIfCancellationRequested();
                    foreach(var child in SafeEntries(dir)){
                        Count();
                        if(child is FileInfo f)size+=f.Length;
                        else folders.Push(child.FullName);
                    }
                }
            }
            total+=size;
            if(size==0||biggest.Count==24&&biggest.Peek().Size>=size)continue;
            biggest.Enqueue(new(entry.Name,entry.FullName,entry is DirectoryInfo,size),size);
            if(biggest.Count>24)biggest.Dequeue();
        }
        var result=biggest.UnorderedItems.Select(x=>x.Element).OrderByDescending(x=>x.Size).ToList();
        long rest=total-result.Sum(x=>x.Size);
        if(rest>0)result.Add(new("其他项目","",false,rest));
        return(result.ToArray(),total,count);
    }
    void ShowSpace(Grid shell,Grid root,string initial,Action<string> go){
        var (body,end,life)=ToolView(shell,root,"空间分析   /   点击色块深入目录");
        var area=Put(body,Box("* 12 292","48 45 * 38"));
        var tools=Row();
        Put(area,new ScrollViewer{Content=tools,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalAlignment=VerticalAlignment.Center});
        var actions=Put(area,Box("* 8 * 8 *"),2);
        TextBlock Caption(string text,bool bold=false){
            var t=Txt(text,14,Ink,bold);t.TextAlignment=TextAlignment.Center;return t;
        }
        var heading=Put(area,Txt("选择磁盘开始只读扫描",15,Ink,true),0,1);Grid.SetColumnSpan(heading,3);
        var chart=Put(area,Box(),0,2);
        var legend=new StackPanel();Put(area,Scroll(legend),2,2);
        var status=Put(area,Txt("按逻辑文件大小统计，硬链接可能重复计入。跳过无权限、系统属性、脱机文件和链接。",13,Soft),0,3);
        Grid.SetColumnSpan(status,3);
        string currentPath="";
        CancellationTokenSource? active=null;
        foreach(var drive in FixedRoots()){
            var name=drive;
            Put(tools,Pad(Btn(Caption(name[..2],true),name,()=>Scan(name),52,36,Card),0,0,8,0));
        }
        Put(actions,Btn(Caption("上一级"),"上一级",()=>{if(currentPath.Length>0&&Directory.GetParent(currentPath) is {} p)Scan(p.FullName);},0,36,Card),0);
        Put(actions,Btn(Caption("打开目录"),"在当前栏查看",()=>{if(currentPath.Length>0){end();go(currentPath);}},0,36,Card),2);
        Put(actions,Btn(Caption("停止"),"停止扫描",()=>active?.Cancel(),0,36,Card),4);
        Brush Tone(int i)=>B((dark?new[]{"#905277AE","#9050877C","#90815893","#90795838","#904A7687"}:
                                    new[]{"#445385C4","#4642B492","#439455BB","#48E9A44C","#495BA5CB"})[i%5]);
        void Draw(Slice[] rows,int lo,int hi,Grid host,double w,double h){
            if(hi<=lo)return;
            if(hi-lo==1){
                var item=rows[lo];
                var label=Txt(w>65&&h>30?item.Name+(h>54?"\n"+SizeText(item.Size):""):"",13,Ink,true);
                label.TextAlignment=TextAlignment.Center;
                var cell=Put(host,Tile(label,Tone(lo),6,4));
                cell.Margin=new(1.5);cell.ClipToBounds=true;
                cell.ToolTip=item.Name+"    "+SizeText(item.Size);
                if(item.Directory){
                    cell.Cursor=Cursors.Hand;cell.MouseLeftButtonUp+=(_,e)=>{e.Handled=true;Scan(item.Path);};
                }
                return;
            }
            double sum=0;for(int i=lo;i<hi;i++)sum+=rows[i].Size;
            int mid=lo;double a=0;
            do{a+=rows[mid++].Size;}while(mid<hi-1&&a<sum*.5);
            double f=Math.Clamp(a/sum,.02,.98);
            bool columns=w>=h;
            if(columns){
                host.ColumnDefinitions[0].Width=new(f,GridUnitType.Star);
                host.ColumnDefinitions.Add(new(){Width=new(1-f,GridUnitType.Star)});
            }else{
                host.RowDefinitions[0].Height=new(f,GridUnitType.Star);
                host.RowDefinitions.Add(new(){Height=new(1-f,GridUnitType.Star)});
            }
            Draw(rows,lo,mid,Put(host,Box()),columns?w*f:w,columns?h:h*f);
            Draw(rows,mid,hi,Put(host,Box(),columns?1:0,columns?0:1),columns?w*(1-f):w,columns?h:h*(1-f));
        }
        async void Scan(string path){
            active?.Cancel();
            using var next=CancellationTokenSource.CreateLinkedTokenSource(life);
            active=next;currentPath=path;var token=next.Token;
            chart.Children.Clear();legend.Children.Clear();
            heading.Text=path+"   ·   正在统计…";
            try{
                await ScanSlot.WaitAsync(token);
                try{
                    IProgress<long> progress=new Progress<long>(n=>{if(active==next&&!token.IsCancellationRequested)heading.Text=$"{path}   ·   已检查 {n:N0} 项";});
                    var (rows,total,count)=await Task.Run(()=>MeasureSpace(path,progress.Report,token),token);
                    if(token.IsCancellationRequested)return;
                    heading.Text=$"{path}    ·    {SizeText(total)}    /    {count:N0} 项";
                    Draw(rows,0,rows.Length,Put(chart,Box()),690,444);
                    for(int i=0;i<rows.Length;i++){
                        var row=rows[i];var lab=Box("8 6 * 84");
                        Put(lab,new Border{Background=Tone(i),CornerRadius=new(3),Height=21});
                        Put(lab,Txt(row.Name,13),2);Put(lab,Txt(SizeText(row.Size),13,Ink,true),3).TextAlignment=TextAlignment.Right;
                        Put(legend,Btn(lab,row.Name,()=>{
                            if(row.Directory)Scan(row.Path);
                            else if(row.Path!=""){end();go(path);}
                        },0,34));
                    }
                }finally{ScanSlot.Release();}
            }catch(OperationCanceledException){if(active==next)heading.Text="扫描已停止";}
            catch{if(active==next)heading.Text="无法统计该目录，请选择其他位置";}
            finally{if(active==next)active=null;}
        }
        if(!Virtual(initial)&&Path.IsPathFullyQualified(initial)&&!initial.StartsWith(@"\\")&&new DriveInfo(initial).DriveType==DriveType.Fixed)Scan(initial);
    }
}
