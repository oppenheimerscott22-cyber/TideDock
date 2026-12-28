using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.DataProtection;

namespace TidePanel;

sealed partial class Panel {
    // Set to the verified CloudBase HTTPS endpoint at deployment; never ship admin credentials.
    static readonly string TicketEndpoint="https://tide-tickets-d0g4mheg4e1cc7c5b-1584520296.ap-shanghai.app.tcloudbase.com/tickets";
    static readonly HttpClient TicketHttp=new(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){Timeout=TimeSpan.FromSeconds(16)};
    static readonly SemaphoreSlim TicketLock=new(1,1);
    static async Task<string> TicketKey(){
        await TicketLock.WaitAsync();
        try{
            var dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TideDesktop","Support");
            Directory.CreateDirectory(dir);
            var path=Path.Combine(dir,"identity.bin");
            if(!File.Exists(path)){
                var key=CryptographicBuffer.GenerateRandom(32);
                var sealedKey=await new DataProtectionProvider("LOCAL=user").ProtectAsync(key);
                CryptographicBuffer.CopyToByteArray(sealedKey,out var bytes);
                var tmp=path+Guid.NewGuid().ToString("N");
                File.WriteAllBytes(tmp,bytes);
                try{File.Move(tmp,path);}catch(IOException) when(File.Exists(path)){File.Delete(tmp);}
            }
            var raw=await new DataProtectionProvider().UnprotectAsync(CryptographicBuffer.CreateFromByteArray(File.ReadAllBytes(path)));
            if(raw.Length!=32)throw new InvalidDataException();
            return CryptographicBuffer.EncodeToHexString(raw).ToLowerInvariant();
        }finally{TicketLock.Release();}
    }
    static async Task<JsonElement> TicketRequest(object payload){
        if(!TicketEndpoint.StartsWith("https://",StringComparison.Ordinal))throw new InvalidOperationException();
        using var res=await TicketHttp.PostAsJsonAsync(TicketEndpoint,payload);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }
    static string TicketError(Exception ex)=>ex switch{
        HttpRequestException{StatusCode:System.Net.HttpStatusCode.TooManyRequests}=>"请求较多，请稍后再试。",
        InvalidOperationException when TicketEndpoint.Length==0=>"工单服务尚未启用。",
        TaskCanceledException=>"连接超时，请先刷新工单确认结果。",
        _=>"暂时无法确认结果，请稍后刷新或重试。"
    };
    string? pendingTicket,pendingContent;
    bool ticketBusy;
    string ticketTitle="",ticketBody="",ticketSteps="";
    int ticketArea;
    void TicketPage(){
        heading.Text="问题工单";
        sub.Text="无需注册。用本机匿名凭据查看进度，清除凭据后将失去查询权限。";
        string version=ProductVersion;
        try{
            var exe=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","TideDock.exe"));
            var hostInfo=FileVersionInfo.GetVersionInfo(exe);
            if(hostInfo.FileMajorPart>0)version=$"{hostInfo.FileMajorPart}.{hostInfo.FileMinorPart}.{hostInfo.FileBuildPart}";
        }catch{}
        var area=new ComboBox{Header="涉及功能",HorizontalAlignment=HorizontalAlignment.Stretch};
        foreach(var item in new[]{"其他 / 不确定","智能岛与 AI 任务","通知与消息","应用坞与托盘","黑胶与歌词","玻璃与面板","多屏布局","安装与更新","性能与稳定性"})area.Items.Add(item);
        area.SelectedIndex=ticketArea;
        area.SelectionChanged+=(_,_)=>{if(area.SelectedIndex>=0)ticketArea=area.SelectedIndex;};
        TextBox Field(string label,string hint,string value,int limit,Action<string> save,bool multi=true){
            var box=new TextBox{Header=label,PlaceholderText=hint,MaxLength=limit,Text=value,
                AcceptsReturn=multi,TextWrapping=multi?TextWrapping.Wrap:TextWrapping.NoWrap,
                MinHeight=multi?96:32,MaxHeight=multi?180:72};
            box.TextChanged+=(_,_)=>save(box.Text);return box;
        }
        var fields=new StackPanel{Spacing=12};
        fields.Children.Add(area);
        var title=Field("标题（必填）","例如：切换标签页时系统任务栏短暂出现",ticketTitle,60,v=>ticketTitle=v,false);
        var body=Field("实际情况与预期（必填）","发生了什么？希望看到什么？",ticketBody,800,v=>ticketBody=v);
        fields.Children.Add(title);fields.Children.Add(body);
        var steps=Field("复现步骤（选填）","写下操作顺序和出现频率",ticketSteps,400,v=>ticketSteps=v);
        fields.Children.Add(steps);
        var ack=new CheckBox{Content=Text("同意将以上内容、软件版本及匿名凭据发送到国内工单服务。请勿填写密码、密钥或聊天记录。",14)};
        fields.Children.Add(ack);
        var status=Text("",13);
        var send=new Button{Content="提交工单",Style=(Style)Application.Current.Resources["AccentButtonStyle"]};
        fields.Children.Add(send);fields.Children.Add(status);
        var refresh=new Button{Content="刷新进度"};
        var history=new StackPanel{Spacing=10};
        var info=Text("点击刷新查看本机最近 50 条工单。",13);
        history.Children.Add(info);
        async Task Load(){
            if(ticketBusy)return;
            ticketBusy=true;refresh.IsEnabled=false;info.Text="正在查询…";
            try{
                var result=await TicketRequest(new{action="list",key=await TicketKey()});
                history.Children.Clear();history.Children.Add(info);
                foreach(var row in result.GetProperty("tickets").EnumerateArray()){
                    string FieldValue(string key)=>row.GetProperty(key).GetString()??"";
                    var date=DateTimeOffset.FromUnixTimeMilliseconds(row.GetProperty("created").GetInt64()).LocalDateTime;
                    var answer=FieldValue("answer");
                    var details=new StackPanel{Spacing=8};
                    details.Children.Add(Text($"编号：{FieldValue("id")}  ·  {date:g}",12));
                    details.Children.Add(Text(FieldValue("details")+"\n"+FieldValue("steps"),14));
                    details.Children.Add(Text(answer.Length==0?"暂无回复":"处理回复："+answer,14));
                    history.Children.Add(new Expander{Header=Text($"【{FieldValue("status")}】 {FieldValue("title")}",15),
                        Content=details,HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch});
                }
                info.Text=history.Children.Count==1?"暂无工单。":"点击工单查看详情和处理回复。";
            }catch(Exception ex){info.Text=TicketError(ex);}
            finally{refresh.IsEnabled=true;ticketBusy=false;}
        }
        refresh.Click+=async(_,_)=>await Load();
        send.Click+=async(_,_)=>{
            if(ticketBusy)return;
            if(string.IsNullOrWhiteSpace(ticketTitle)||string.IsNullOrWhiteSpace(ticketBody)){status.Text="请填写标题和问题描述。";return;}
            if(ack.IsChecked!=true){status.Text="请先确认提交内容。";return;}
            var content=JsonSerializer.Serialize(new{ticketArea,ticketTitle,ticketBody,ticketSteps});
            if(pendingContent!=content){pendingContent=content;pendingTicket=Guid.NewGuid().ToString("N");}
            ticketBusy=true;fields.IsHitTestVisible=false;send.IsEnabled=false;
            foreach(var input in new Control[]{title,body,steps,area,ack})input.IsEnabled=false;
            status.Text="正在提交…";
            try{
                var result=await TicketRequest(new{action="create",key=await TicketKey(),requestId=pendingTicket,
                    title=ticketTitle,details=ticketBody,steps=ticketSteps,area=area.SelectedItem?.ToString(),version});
                var number=result.GetProperty("ticket").GetProperty("id").GetString();
                if(string.IsNullOrWhiteSpace(number))throw new InvalidDataException();
                status.Text="已提交，编号："+number;
                pendingContent=null;if(content==JsonSerializer.Serialize(new{ticketArea,ticketTitle,ticketBody,ticketSteps}))title.Text=body.Text=steps.Text="";ack.IsChecked=false;
            }catch(Exception ex){status.Text=TicketError(ex);return;}
            finally{
                ticketBusy=false;fields.IsHitTestVisible=true;send.IsEnabled=true;
                foreach(var input in new Control[]{title,body,steps,area,ack})input.IsEnabled=true;
            }
            await Load();
        };
        Card("\uE8BC","我的工单","在此查看处理状态及回复。",refresh,history);
        Card("\uE939","新建工单  ·  "+version,"仅向维护者反馈，不公开发布。不自动采集日志或截图。",new TextBlock(),fields);
        if(TicketEndpoint.Length==0){send.IsEnabled=refresh.IsEnabled=false;info.Text="工单服务尚未启用。";}
    }
}
