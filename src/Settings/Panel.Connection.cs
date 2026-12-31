using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace TidePanel;

sealed partial class Panel {
    static string? ReadConnectionOrigin(){
        try{return FixedLink.Read(WakeHome);}
        catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException){return null;}
    }
    static bool ManagedOrigin(string? origin){
        try{return origin is {Length:>0}&&NamedLink.IsManaged(WakeHome,origin);}
        catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException){return false;}
    }

    // No network request, clipboard access or service start on opening the guide.
    // The draft owns only its preview connector, never a user's external service.
    static void ConfigureConnectionEditor(Button change,StackPanel editor,
        Func<string?,string,NamedLink?,CancellationToken,Task<string>> commit,CancellationToken lifetime){
        const string dashboard="https://dash.cloudflare.com/?to=/:account/tunnels";
        Action? discard=null;
        void Collapse(){
            discard?.Invoke();
            discard=null;
            editor.Visibility=Visibility.Collapsed;
            editor.Children.Clear();
            change.Content="更改";Name(change,"更改公网连接方式");
        }
        lifetime.Register(Collapse);
        change.Click+=(_,_)=>{
            if(lifetime.IsCancellationRequested)return;
            if(editor.Visibility==Visibility.Visible){Collapse();return;}
            var savedOrigin=ReadConnectionOrigin();
            bool managed=ManagedOrigin(savedOrigin);
            var choice=new ComboBox{
                HorizontalAlignment=HorizontalAlignment.Stretch,
                ItemsSource=new[]{"自动 · 免账号公网（推荐）","固定公网地址（自有域名）","免域名固定公网（workers.dev）"},
                SelectedIndex=savedOrigin==""?0:WorkerSetup.IsWorker(savedOrigin)?2:1
            };
            Name(choice,"公网连接方式");
            var guide=new StackPanel{Spacing=7};
            var worker=new StackPanel{Spacing=7};
            Action? stopWorker=null;
            var quick=Text("不用域名或 Cloudflare 账号。点击「一键连接」，首次扫码后可自动重连。每台电脑单独建立公网入口。",13);
            bool confirmRemoval=false;
            if(savedOrigin!="")quick.Text="仅作备用请开启「临时公网热备」，无需切换连接方式。"+(managed?
                "\n切换后会停用内置固定隧道并移除本机保存的令牌，不删除 Cloudflare 账号里的隧道。":
                "\n切换将移除本机固定地址，不删除外部服务。");
            var dashboardButton=new Button{Content="打开 Cloudflare 控制台"};
            var copyButton=new Button{Content="复制服务地址"};
            var secret=new PasswordBox{
                PlaceholderText="隧道令牌或 Windows 安装命令",
                PasswordRevealMode=PasswordRevealMode.Hidden,
                MaxLength=4096,HorizontalAlignment=HorizontalAlignment.Stretch
            };
            Name(secret,"Cloudflare 隧道令牌或 Windows 安装命令");
            var connect=new Button{Content="连接隧道"};
            var previewNote=Text("",13);
            var addressBox=new TextBox{
                Header="固定域名",PlaceholderText="tide.example.com",MaxLength=264,
                IsSpellCheckEnabled=false,IsTextPredictionEnabled=false,
                Text=WorkerSetup.IsWorker(savedOrigin)?"":savedOrigin??"",HorizontalAlignment=HorizontalAlignment.Stretch
            };
            Name(addressBox,"固定公网域名");
            var localAddress=Text(FixedLink.Local,14);
            localAddress.IsTextSelectionEnabled=true;
            foreach(var child in new UIElement[]{
                Text("1   用托管域名的账号登录 Cloudflare，在 Networking → Tunnels 创建隧道，选择 Windows，复制安装命令。",13),
                dashboardButton,
                Text("2   内置连接，无需安装。只提取令牌，不执行命令。应用后仅在当前 Windows 用户下加密保存，请勿发到聊天中。",13),
                secret,connect,previewNote,
                Text("3   待控制台显示 Healthy，在 Routes → Add route → Published application 选择空闲一级子域名，服务类型选 HTTP。保存后为该域名绕过缓存。",13),
                localAddress,copyButton,
                Text("4   输入上一步的域名，验证到本机后才会保存。要在登录后自动连接，请开启「连接维护 → 随潮汐恢复服务」。",13),
                addressBox
            })guide.Children.Add(child);
            var result=Text("",13);
            var apply=new Button{MinWidth=96};
            var cancel=new Button{Content="取消"};
            var buttons=new Grid{ColumnSpacing=8,HorizontalAlignment=HorizontalAlignment.Left};
            buttons.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
            buttons.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            buttons.Children.Add(apply);Grid.SetColumn(cancel,1);buttons.Children.Add(cancel);

            CancellationTokenSource? pending=null;
            NamedLink? preview=null;
            bool disposed=false,attempted=false;
            void Note(string message){
                result.Text=message;
                result.Visibility=message==""?Visibility.Collapsed:Visibility.Visible;
            }
            void ResetTrial(){
                preview?.Dispose();
                preview=null;attempted=false;
                secret.Password="";
                previewNote.Text=managed?
                    "已使用内置隧道。验证原域名可留空；更换令牌请重新连接。":
                    "已在本机运行外部隧道？留空并直接验证域名即可。";
            }
            discard=()=>{
                disposed=true;
                stopWorker?.Invoke();stopWorker=null;
                pending?.Cancel();
                ResetTrial();
            };
            void Update(){
                if(disposed)return;
                bool useWorker=choice.SelectedIndex==2;
                worker.Visibility=useWorker?Visibility.Visible:Visibility.Collapsed;
                buttons.Visibility=useWorker?Visibility.Collapsed:Visibility.Visible;
                if(useWorker){
                    quick.Visibility=guide.Visibility=Visibility.Collapsed;
                    stopWorker??=WorkerGuide(worker,choice,change,Collapse,savedOrigin,commit,lifetime);
                    return;
                }
                stopWorker?.Invoke();stopWorker=null;
                bool idle=pending==null,fixedMode=choice.SelectedIndex==1;
                bool typed=secret.Password.Length>0;
                choice.IsEnabled=dashboardButton.IsEnabled=copyButton.IsEnabled=addressBox.IsEnabled=idle;
                secret.IsEnabled=idle&&preview==null;
                connect.Content=preview!=null?"停止试连":"连接隧道";
                connect.IsEnabled=idle&&(preview!=null||typed);
                quick.Visibility=fixedMode?Visibility.Collapsed:Visibility.Visible;
                guide.Visibility=fixedMode?Visibility.Visible:Visibility.Collapsed;
                apply.Content=fixedMode?"验证并保存":savedOrigin==""?"使用中":confirmRemoval?"确认移除固定绑定":"永久切换为临时公网";
                apply.IsEnabled=idle&&(fixedMode?preview!=null||(!attempted&&!typed):savedOrigin!="");
                Name(apply,fixedMode?"验证并应用固定地址":"使用免账号公网");
            }
            choice.SelectionChanged+=(_,_)=>{confirmRemoval=false;ResetTrial();Note("");Update();};
            secret.PasswordChanged+=(_,_)=>Update();
            addressBox.TextChanged+=(_,_)=>Note("");
            dashboardButton.Click+=async (_,_)=>{
                try{
                    if(!await Windows.System.Launcher.LaunchUriAsync(new Uri(dashboard)))
                        Note("请在浏览器打开 dash.cloudflare.com → Networking → Tunnels。");
                }catch{Note("未能打开浏览器，请手动访问 dash.cloudflare.com。");}
            };
            copyButton.Click+=(_,_)=>{
                try{
                    var content=new DataPackage();
                    content.SetText(FixedLink.Local);
                    Clipboard.SetContent(content);
                    copyButton.Content="已复制服务地址";
                }catch{Note("复制失败，请选中上面的服务地址手动复制。");}
            };
            connect.Click+=async (_,_)=>{
                if(disposed||pending!=null||!change.IsEnabled)return;
                if(preview!=null){ResetTrial();Note("");Update();return;}
                using var operation=CancellationTokenSource.CreateLinkedTokenSource(lifetime);
                pending=operation;attempted=true;
                Update();Note("");previewNote.Text="正在启动内置连接…";
                NamedLink? candidate=null;
                try{
                    var request=NamedLink.BeginAsync(WakeHome,secret.Password,operation.Token);
                    secret.Password="";
                    candidate=await request;
                    if(disposed||operation.IsCancellationRequested)return;
                    if(!candidate.Running){previewNote.Text="试连已停止，请核对令牌后重试。";return;}
                    preview=candidate;candidate=null;
                    previewNote.Text="正在试连，尚未保存。请完成下方验证，离开本页或切换方式会停止试连。";
                }catch(OperationCanceledException)when(operation.IsCancellationRequested){}
                catch(InvalidOperationException ex){previewNote.Text=ex.Message;}
                catch{previewNote.Text="试连失败，请检查隧道令牌和内置组件。";}
                finally{
                    candidate?.Dispose();
                    secret.Password="";
                    pending=null;Update();
                }
            };
            cancel.Click+=(_,_)=>Collapse();
            apply.Click+=async (_,_)=>{
                if(disposed||pending!=null||lifetime.IsCancellationRequested)return;
                if(!change.IsEnabled){Note("请等待当前操作结束。");return;}
                bool useFixed=choice.SelectedIndex==1;
                if(choice.SelectedIndex is not (0 or 1))return;
                if(!useFixed&&savedOrigin!=""&&!confirmRemoval){
                    confirmRemoval=true;
                    Note("这是永久移除固定绑定，不是故障切换。只需要备用时请取消并开启热备。");
                    Update();return;
                }
                confirmRemoval=false;
                string next="";
                if(useFixed&&!FixedLink.TryNormalize(addressBox.Text,out next)){
                    Note("仅输入公网域名，例如 tide.example.com。不要填写本机地址、端口、路径或令牌。");
                    return;
                }
                if(useFixed&&(next=="https://workers.dev"||next.EndsWith(".workers.dev",StringComparison.Ordinal))&&!WorkerSetup.IsWorker(next)){
                    Note("请使用正式的 名称.账号.workers.dev 地址，不要使用预览地址。");return;
                }
                if(useFixed&&preview==null&&(attempted||secret.Password.Length!=0)){
                    Note("请先连接隧道。");return;
                }
                if(useFixed&&preview==null&&managed&&next!=savedOrigin){
                    Note("更换内置连接的域名时，请先输入对应隧道的令牌并试连。");return;
                }
                if(preview!=null&&!preview.Running){ResetTrial();Note("试连已停止，请重新输入令牌。");Update();return;}
                using var operation=CancellationTokenSource.CreateLinkedTokenSource(lifetime);
                pending=operation;Update();
                Note(useFixed?"正在验证固定入口是否指向这台电脑…":"正在切换到临时地址…");
                try{
                    string error=await commit(savedOrigin,next,preview,operation.Token);
                    if(disposed)return;
                    if(error==""){pending=null;Collapse();return;}
                    Note(error);
                }catch(OperationCanceledException)when(operation.IsCancellationRequested){}
                catch{Note("未完成切换，请检查本机服务和配置权限后再试。");}
                finally{pending=null;Update();}
            };
            ResetTrial();Note("");Update();
            foreach(var child in new UIElement[]{choice,quick,guide,worker,result,buttons})editor.Children.Add(child);
            change.Content="收起";Name(change,"收起连接方式，放弃修改");
            editor.Visibility=Visibility.Visible;
        };
    }
}
