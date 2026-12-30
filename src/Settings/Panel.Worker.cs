using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace TidePanel;

sealed partial class Panel {
    // Built only when the user selects workers.dev. No account calls on load.
    static Action WorkerGuide(StackPanel host,ComboBox choice,Button change,Action collapse,
        string? before,Func<string?,string,NamedLink?,CancellationToken,Task<string>> commit,CancellationToken lifetime){
        var setup=new WorkerSetup();
        bool existing=WorkerSetup.IsWorker(before),disposed=false;
        CancellationTokenSource? busy=null;
        var manual=new CheckBox{Content="已有 workers.dev 地址，或手动配置",IsChecked=existing};
        var tunnel=new PasswordBox{PlaceholderText="隧道令牌或 Windows 安装命令",MaxLength=4096,
            PasswordRevealMode=PasswordRevealMode.Hidden,HorizontalAlignment=HorizontalAlignment.Stretch};
        Name(tunnel,"免域名隧道令牌");
        var api=new PasswordBox{PlaceholderText="仅创建时使用的 API 令牌",MaxLength=256,
            PasswordRevealMode=PasswordRevealMode.Hidden,HorizontalAlignment=HorizontalAlignment.Stretch};
        Name(api,"仅本次使用的 Cloudflare API 令牌");
        var address=new TextBox{PlaceholderText="https://名称.账号.workers.dev",Text=existing?before!:"",
            MaxLength=264,IsSpellCheckEnabled=false,IsTextPredictionEnabled=false,HorizontalAlignment=HorizontalAlignment.Stretch};
        Name(address,"已有 workers.dev 地址");
        var automatic=new StackPanel{Spacing=6};
        var reuse=new StackPanel{Spacing=6};
        var note=Text("",13);note.IsTextSelectionEnabled=true;
        var apply=new Button{MinWidth=108};
        var back=new Button{Content="取消"};
        var foot=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};
        foot.Children.Add(apply);foot.Children.Add(back);
        void Note(string value){
            if(disposed)return;
            note.Visibility=value.Length==0?Visibility.Collapsed:Visibility.Visible;
            note.Text=value;
        }
        Button Open(string label,string url){
            var b=new Button{Content=label};
            b.Click+=async (_,_)=>{
                try{if(await Windows.System.Launcher.LaunchUriAsync(new Uri(url)))return;}catch{}
                Note("请手动打开 "+url);
            };
            return b;
        }
        var tunnels=Open("打开隧道","https://dash.cloudflare.com/?to=/:account/tunnels");
        var tokens=Open("创建 API 令牌","https://dash.cloudflare.com/profile/api-tokens");
        var workers=Open("Workers 和 Pages","https://dash.cloudflare.com/?to=/:account/workers-and-pages");
        var vpc=Open("打开 Workers VPC","https://dash.cloudflare.com/?to=/:account/workers/vpc");
        var copy=new Button{Content="复制 Worker 代码"};
        copy.Click+=(_,_)=>{
            try{
                var content=new DataPackage();content.SetText(WorkerScript.Code);
                Clipboard.SetContent(content);copy.Content="已复制代码";
            }catch{Note("剪贴板暂不可用，请重试。");}
        };
        var links=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};
        links.Children.Add(tunnels);links.Children.Add(workers);
        var first=Text("",13);
        foreach(var item in new UIElement[]{
            Text("用已有 Cloudflare 隧道，不用购买域名或安装服务。先验证本机，再切换，保留现有配对。",13),
            manual,first,links,tunnel,automatic,reuse,note,foot
        })host.Children.Add(item);
        foreach(var item in new UIElement[]{
            Text("2   创建仅限本账号的短期 API 令牌，选 Workers Scripts（编辑）和 Connectivity Directory Admin。",13),
            tokens,api,
            Text("将新建 VPC 服务和公开的 Worker，仅转发潮汐接口。隧道令牌在本机加密保存；API 令牌不保存，用后可撤销。取消不会删除云端资源。",13)
        })automatic.Children.Add(item);
        var details=new StackPanel{Spacing=6};
        foreach(var item in new UIElement[]{
            Text("在 Workers VPC 创建 HTTP 服务，选择同一条隧道，IP 填 127.0.0.1，HTTP 端口填 48176。",13),
            vpc,Text("在 Workers 和 Pages 新建 Worker，用下方代码替换示例。绑定 VPC Service，变量名填 TIDE，选择刚才的服务，部署后复制正式地址。",13),
            copy
        })details.Children.Add(item);
        var steps=new Expander{Header="手动配置步骤 · 无需 API 令牌",Content=details,HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch};
        reuse.Children.Add(steps);
        reuse.Children.Add(Text("2   粘贴自己的正式地址（非预览），潮汐会先验证是否连到本机。",13));
        reuse.Children.Add(address);

        void Update(){
            if(disposed)return;
            bool idle=busy==null,m=manual.IsChecked==true;
            choice.IsEnabled=idle;
            manual.IsEnabled=idle&&!setup.Started;
            first.Text=m?"1   粘贴对应隧道令牌。重新验证当前地址或已有外部连接时可留空。":
                "1   选择隧道，复制令牌或 Windows 安装命令到下方。只提取令牌，不执行命令。首次使用请先在 Workers 和 Pages 启用 workers.dev。";
            automatic.Visibility=m||setup.Published?Visibility.Collapsed:Visibility.Visible;
            reuse.Visibility=m?Visibility.Visible:Visibility.Collapsed;
            tunnel.IsEnabled=api.IsEnabled=address.IsEnabled=idle;
            apply.Content=!idle?"处理中…":m||setup.Published?"验证并应用":setup.Started?"继续创建并应用":"创建并应用";
            apply.IsEnabled=idle;
        }
        // Anchor the first step after layout, not at the old card's scroll
        // position. Never chase the cursor while the user types or scrolls.
        void Reveal(FrameworkElement element){
            element.DispatcherQueue.TryEnqueue(()=>{
                if(!disposed&&element.XamlRoot!=null)
                    element.StartBringIntoView(new BringIntoViewOptions{VerticalAlignmentRatio=0,AnimationDesired=true});
            });
        }
        first.Loaded+=(_,_)=>Reveal(choice);
        steps.Expanding+=(_,_)=>Reveal(steps);
        manual.Click+=(_,_)=>{api.Password="";Note("");Update();Reveal(choice);};
        back.Click+=(_,_)=>collapse();
        apply.Click+=async (_,_)=>{
            if(disposed||busy!=null||lifetime.IsCancellationRequested)return;
            if(!change.IsEnabled){Note("请等待当前操作结束。");return;}
            bool m=manual.IsChecked==true;
            string next=setup.Origin;
            if(m&&(!FixedLink.TryNormalize(address.Text,out next)||!WorkerSetup.IsWorker(next))){
                Note("请填写 名称.账号.workers.dev 的正式 HTTPS 地址，不含路径或参数。");return;
            }
            if(tunnel.Password.Length==0&&(!m||ManagedOrigin(before)&&next!=before)){
                Note("请先粘贴这条隧道的令牌或 Windows 安装命令。");return;
            }
            if(!m&&!setup.Published&&string.IsNullOrWhiteSpace(api.Password)){
                Note("请填写短期 API 令牌。已有地址时可勾选上方选项。");return;
            }
            using var op=CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            busy=op;Update();
            string hint="";
            NamedLink? trial=null;
            try{
                if(!m&&!setup.Published){
                    var task=setup.CreateAsync(tunnel.Password,api.Password,s=>Note(s+"…"),op.Token);
                    api.Password="";
                    next=await task;
                }
                op.Token.ThrowIfCancellationRequested();
                hint=m?"":"已创建 "+next+"。";
                if(tunnel.Password.Length>0){
                    Note(hint+"正在启动内置隧道…");
                    trial=await NamedLink.BeginAsync(WakeHome,tunnel.Password,op.Token);
                }
                op.Token.ThrowIfCancellationRequested();
                Note(hint+"正在核对本机和公网响应…");
                string error=await commit(before,next,trial,op.Token);
                if(disposed)return;
                if(error==""){busy=null;collapse();return;}
                Note(hint+error+" 仍保留原连接。");
            }catch(OperationCanceledException)when(op.IsCancellationRequested){}
            catch(InvalidOperationException ex)when(trial==null&&ex.GetType()==typeof(InvalidOperationException)){
                Note((setup.Started?"云端名称："+setup.Label+"。":"")+ex.Message);
            }
            catch{Note(hint+"未完成切换，请检查连接和本机权限。");}
            finally{
                trial?.Dispose();busy=null;
                if(!disposed){api.Password="";Update();}
            }
        };
        Note("");Update();
        return ()=>{
            disposed=true;
            busy?.Cancel();
            tunnel.Password=api.Password="";
            host.Children.Clear();
        };
    }
}
