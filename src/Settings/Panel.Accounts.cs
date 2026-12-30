using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TideAccounts;

namespace TidePanel;
sealed partial class Panel {
    BalanceOptions layout=new();
    readonly NavigationViewItem accountsPage=new(){Icon=Glyph("\uE77B"),Content="账户管理中心",Tag=titles.Length+3};
    Action? accountView;
    string planStates="";
    string? pendingLogin;
    long loginAt;
    bool loginLeft;
    void ShowAccounts(){
        nav.SelectedItem=accountsPage;
        scroll.ChangeView(null,0,null,true);
    }
    void AccountActivation(WindowActivationState state){
        if(pendingLogin==null || closed)return;
        if(state==WindowActivationState.Deactivated){loginLeft=true;return;}
        if(!loginLeft)return;
        string id=pendingLogin;pendingLogin=null;
        if(ready && Environment.TickCount64-loginAt<600000)Send("planCheck",id);
    }
    void SubscriptionGuide(){
        var body=new StackPanel{Spacing=9};
        var choice=new ComboBox{HorizontalAlignment=HorizontalAlignment.Stretch};
        Name(choice,"选择智能体客户端");
        foreach(var c in AccountGuide.Clients)choice.Items.Add(c.Name);
        choice.SelectedIndex=0;
        var hint=Text("",13);
        var status=Text("",13);
        var result=Text("",12);
        var launch=new Button{Content="登录并连接"};
        var detect=new Button{Content="识别当前"};
        var view=new Button{Content="查看额度"};
        var manage=ActionButton("管理账号","plans");
        islandButtons.Add(manage);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,Spacing=6};
        foreach(var b in new[]{launch,detect,view})buttons.Children.Add(b);
        AccountGuide.Client Client()=>AccountGuide.Clients[Math.Max(0,choice.SelectedIndex)];
        void Refresh(){
            var client=Client();
            int i=choice.SelectedIndex;
            char code=i>=0 && i<planStates.Length?planStates[i]:'0';
            hint.Text=client.Help;
            status.Text=ready?AccountGuide.StateText(code):"智能岛未连接";
            launch.Visibility=client.AppId==null?Visibility.Collapsed:Visibility.Visible;
            launch.Content=code is '2' or '3' or '5'?"打开客户端":"登录并连接";
            launch.IsEnabled=view.IsEnabled=ready;
            detect.IsEnabled=ready && code!='1';
            detect.Content=code is '2' or '3' or '5'?"重新识别":"识别当前";
            if(!ready)result.Text="请开启上方的「顶部智能岛」，连接后即可识别。";
            else if(code=='1')result.Text="正在读取当前客户端的额度…";
            else if(code=='3')result.Text="已同步。点击「查看额度」核对余量、重置时间和首页显示设置。";
            else if(code=='5')result.Text="当前显示上次记录。请打开客户端的积分详情刷新。";
            else if(code=='2')result.Text="已找到账号，客户端暂未返回剩余额度。";
            else if(pendingLogin==null)result.Text="登录后点「识别当前」。无自动数据时可在「管理账号」中手动新增。";
        }
        accountView+=Refresh;
        choice.SelectionChanged+=(_,_)=>{pendingLogin=null;Refresh();};
        detect.Click+=(_,_)=>{pendingLogin=null;Send("planCheck",Client().Id);};
        view.Click+=(_,_)=>Send("planView",Client().Id);
        launch.Click+=(_,_)=>{
            var c=Client();
            if(!ready || c.AppId==null)return;
            pendingLogin=c.Id;loginAt=Environment.TickCount64;loginLeft=false;
            try{
                // Only an explicitly selected, registered client. No account tokens, login
                // commands, or browser callbacks are handled by the settings process.
                using var client=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    @"shell:AppsFolder\"+c.AppId){UseShellExecute=true});
                Send("planCheck",c.Id);
                result.Text="请在官方客户端完成登录。返回此页后会再次识别。";
            }catch{
                pendingLogin=null;
                result.Text="未能打开 "+c.Name+"。请手动启动客户端并登录，再点「识别当前」。";
            }
        };
        var line=new Grid{ColumnSpacing=12};
        line.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        line.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        line.Children.Add(choice);Grid.SetColumn(status,1);line.Children.Add(status);
        foreach(var el in new UIElement[]{line,hint,buttons,result})body.Children.Add(el);
        Card("\uE77B","智能体套餐","在官方客户端登录，无需把账号或密码交给潮汐桌面。",manage,body);
    }
    void Accounts(){
        layout=BalanceOptions.Load();
        heading.Text="账户管理中心";
        sub.Text="智能体订阅和 API 余额分开管理。可跳过，不影响其他桌面功能。";
        AccountGuide.Seen(AccountGuide.Folder);
        Option("\uE7F4","顶部智能岛","在首页查看已连接的套餐和余额。");
        SubscriptionGuide();
        Option("\uE9CA","云账户余额","开启后自动查询本机已启用的账户。仅查询余额，不会开启云端截图识别。");
        page.Children.Add(Text("自动查询",18));
        page.Children.Add(Text("验证会向对应服务查询余额。密钥只保存在当前 Windows 用户的凭据管理器，不随设置导出。",12.5));
        foreach(var provider in Vault.Catalog.Keys.Where(k=>!Vault.Manual(k)))Account(provider);
        page.Children.Add(Text("手动记录",18));
        page.Children.Add(Text("从官方账单页查看后填写金额。这里不是订阅额度，不会自动扣减。",12.5));
        foreach(var provider in Vault.Catalog.Keys.Where(Vault.Manual))Account(provider);
        page.Children.Add(Text("显示与提醒",18));
        var area=new StackPanel{Spacing=5};
        var msg=Text("修改后点击保存，下次打开首页生效。",12);
        var save=new Button{Content="保存布局"};
        void Num(string title,int val,int min,int max,Action<int> change){
            var box=new NumberBox{Header=title,Value=val,Minimum=min,Maximum=max,SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Inline};
            box.ValueChanged+=(_,a)=>{if(double.IsFinite(a.NewValue))change((int)Math.Clamp(Math.Round(a.NewValue),min,max));};
            area.Children.Add(box);
        }
        Num("首页宽度 · DIP",layout.Width,380,600,x=>layout.Width=x);
        Num("首页高度 · DIP",layout.Height,600,1050,x=>layout.Height=x);
        Num("同时显示的余额 / 套餐栏 · 超出后局部滚动",layout.Slots,1,3,x=>layout.Slots=x);
        var plans=new CheckBox{Content="在智能岛首页显示套餐额度栏",IsChecked=layout.ShowPlans};
        plans.Click+=(_,_)=>layout.ShowPlans=plans.IsChecked==true;
        area.Children.Add(plans);
        Num("低余额重复提醒间隔 · 分钟",layout.Cooldown,15,1440,x=>layout.Cooldown=x);
        area.Children.Add(msg);
        save.Click+=(_,_)=>{try{layout.Save();msg.Text="已保存";}catch{msg.Text="保存失败";}};
        Card("\uE9CA","余额栏布局","在各账户的管理中选择显示顺序和提醒阈值。",save,area);
    }
    void Account(string provider){
        var title=Vault.Catalog[provider].title;
        bool ali=provider=="Aliyun",manual=Vault.Manual(provider);
        var toggle=new Button{Content="管理"};
        var body=new StackPanel{Spacing=8,Visibility=Visibility.Collapsed};
        var status=Text("",13);
        var id=new PasswordBox{PlaceholderText="AccessKey ID",PasswordRevealMode=PasswordRevealMode.Hidden,MaxLength=256};
        var key=new PasswordBox{PlaceholderText=ali?"AccessKey Secret":"API Key",PasswordRevealMode=PasswordRevealMode.Hidden,MaxLength=512};
        var amountBox=new TextBox{PlaceholderText="仅填美元余额，例如 12.50，不填密钥",MaxLength=15};
        Name(amountBox,title+" 手填美元余额");
        Name(id,title+" AccessKey ID");Name(key,title+" 密钥");
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,Spacing=6};
        var save=new Button{Content=manual?"保存余额":"验证并保存"};
        var test=new Button{Content="验证",Visibility=manual?Visibility.Collapsed:Visibility.Visible};
        var enable=new Button();
        var remove=new Button{Content="移除"};
        foreach(var b in new[]{save,test,enable,remove})buttons.Children.Add(b);
        var tools=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};
        var badge=Text("",12);
        tools.Children.Add(badge);
        tools.Children.Add(toggle);
        var portal=new HyperlinkButton{Content=manual?"登录官方账单页  ↗":"登录官方平台  ↗",NavigateUri=new Uri(Vault.Catalog[provider].link)};
        Name(portal,title+" 官方入口");
        var consent=Text("",12);
        const string cloud="云账户余额";
        bool CloudOn()=>states.GetValueOrDefault(cloud);
        void Consent(){
            bool start=!CloudOn() && !manual;
            save.Content=manual?"保存余额":start?"验证并开启余额":"验证并连接";
            consent.Text=start?"验证成功后将开启「云账户余额」，查询本机所有已启用账户。仅验证不会保存或开启。":
                manual && !CloudOn()?"保存仅记录金额。如需在岛上显示，请打开「云账户余额」。":"";
            consent.Visibility=consent.Text==""?Visibility.Collapsed:Visibility.Visible;
        }
        accountView+=Consent;
        var rule=layout.For(provider);
        var show=new CheckBox{Content="在首页显示",IsChecked=rule.Visible};
        var warn=new CheckBox{Content="低余额弹窗提醒",IsChecked=rule.Warn};
        var limit=new NumberBox{Header="低于此值提醒 · "+Vault.Catalog[provider].unit,Minimum=0,Maximum=100000000,Value=rule.Limit};
        var budget=new NumberBox{Header="每日预算提醒 · "+Vault.Catalog[provider].unit+"（0 关闭，不自动停用）",Minimum=0,Maximum=100000000,Value=rule.Budget};
        var spike=new NumberBox{Header="单次余额下降提醒 · "+Vault.Catalog[provider].unit+"（0 关闭）",Minimum=0,Maximum=100000000,Value=rule.Spike};
        if(manual)budget.Visibility=spike.Visibility=Visibility.Collapsed;
        var order=new NumberBox{Header="显示顺序 · 数字小的优先",Minimum=1,Maximum=99,Value=rule.Order,SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Inline};
        var apply=new Button{Content="保存显示和提醒"};
        var hint=Text("",12);
        apply.Click+=(_,_)=>{
            if(!double.IsFinite(budget.Value)||!double.IsFinite(spike.Value)||!double.IsFinite(limit.Value)||!double.IsFinite(order.Value)){hint.Text="请填写阈值和顺序";return;}
            rule.Budget=budget.Value;rule.Spike=spike.Value;rule.Visible=show.IsChecked==true;rule.Warn=warn.IsChecked==true;rule.Limit=limit.Value;rule.Order=(int)order.Value;
            try{layout.Save();hint.Text="已保存，下次查询时检查提醒。";}catch{hint.Text="保存失败";}
        };
        body.Children.Add(portal);
        body.Children.Add(Text(manual?"查看账单后填写美元金额，无需密钥。":ali?"登录后填写具有余额查询权限的 AccessKey ID 和 Secret，不要填写登录密码。":"在官方平台获取 API Key，填入下方验证。网页登录不会自动授权潮汐桌面，请勿填写登录密码。",13));
        body.Children.Add(status);
        if(ali)body.Children.Add(id);
        body.Children.Add(manual?amountBox:key);
        body.Children.Add(consent);body.Children.Add(buttons);
        body.Children.Add(Text(manual?"手动记录，不自动扣减。充值后请重新填写。":"重新填写可替换账户并开始新账本。移除会清空保存的密钥，不删除历史账本，也不会自动改用环境变量。",12));
        foreach(var x in new UIElement[]{show,warn,limit,budget,spike,order,apply,hint})body.Children.Add(x);
        Card("\uE77B",title,manual?"手动余额 · 官方账单入口，不需要密钥。":ali?"仅需账户余额查询权限。":provider=="DeepSeek"?"用于余额查询；云端截图识别另有独立开关。":"通过官方 API 查询剩余额度。",tools,body);
        void Clear(){id.Password=key.Password="";amountBox.Text="";}
        void Update(){
            var e=Vault.Safe(provider);
            bool has=e?.Secret.Length>0;
            badge.Text=has?(e!.Enabled?(manual?"已记录":"已配置"):"已停用"):(manual?"未填写":"未连接");
            toggle.Content=body.Visibility==Visibility.Visible?"收起":has?"管理":manual?"填写余额":"登录并连接";
            Name(toggle,title+" · "+toggle.Content);
            status.Text=has?(e!.Enabled?"已保存 · 已启用":"已保存 · 已停用"):manual?"尚未记录余额":"等待配置";
            if(has && manual && Vault.Verify(provider,e!) is double n)status.Text+=" · "+Vault.Display(provider,n);
            enable.Content=e?.Ready==true?"停用":"启用";
            enable.IsEnabled=remove.IsEnabled=has;
            Consent();
        }
        Update();
        bool armed=false;
        void Reset(){armed=false;remove.Content="移除";}
        toggle.Click+=(_,_)=>{
            Clear();Reset();
            body.Visibility=body.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;
            Update();
            if(body.Visibility==Visibility.Visible)DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>{
                if(!toggle.IsLoaded || body.Visibility!=Visibility.Visible || closed)return;
                // An expanding item at the bottom of a short window otherwise leaves
                // the actual connect button below the viewport, even after focus moves.
                scroll.UpdateLayout();
                var top=toggle.TransformToVisual(page).TransformPoint(new Windows.Foundation.Point(0,0)).Y;
                scroll.ChangeView(null,Math.Max(0,top-26),null,true);
            });
        };
        body.Unloaded+=(_,_)=>Clear();
        async Task Check(bool persist){
            Reset();
            bool consentToEnable=persist && !manual && !CloudOn();
            if(manual && !System.Text.RegularExpressions.Regex.IsMatch(amountBox.Text.Trim(),@"^[0-9]{1,10}(\.[0-9]{1,4})?$")){status.Text="请输入非负美元金额。";return;}
            var entry=new Entry{Enabled=true,Id=ali?id.Password.Trim():"",Secret=manual?amountBox.Text.Trim():key.Password.Trim()};
            if(!persist&&entry.Id==""&&entry.Secret==""){
                entry=Vault.Safe(provider)??new Entry();
                entry.Enabled=true;
            }
            if(!entry.Ready||(ali&&entry.Id=="")){status.Text="请填写完整密钥。";return;}
            Clear();var controls=new Control[]{toggle,save,test,enable,remove,key,id,amountBox};
            foreach(var control in controls)control.IsEnabled=false;status.Text="正在验证…";
            try{
                var amount=await Task.Run(()=>Vault.Verify(provider,entry));if(!amount.HasValue||!double.IsFinite(amount.Value)){
                    status.Text="未能验证，请检查凭据和余额查询权限。未修改配置。";return;
                }
                if(persist && body.IsLoaded && !closed){
                    Vault.Write(provider,entry);
                    if(consentToEnable && !CloudOn())toggles[cloud].IsOn=true;
                    else if(CloudOn())Send("accountSaved",provider);
                    Update();
                    status.Text=(manual?"已记录 · ":"已连接 · ")+Vault.Display(provider,amount.Value)+
                        (!ready?" · 请开启智能岛":!CloudOn()?" · 云账户余额未开启":!rule.Visible?" · 首页已隐藏":"");
                }
                else status.Text="验证通过 · "+Vault.Display(provider,amount.Value);
            }catch{status.Text="操作失败，请检查网络、密钥、权限或 Windows 凭据管理器。";}
            finally{foreach(var control in controls)control.IsEnabled=true;var state=Vault.Safe(provider);enable.IsEnabled=remove.IsEnabled=state?.Secret.Length>0;}
        }
        save.Click+=async(_,_)=>await Check(true);
        test.Click+=async(_,_)=>await Check(false);
        enable.Click+=(_,_)=>{
            Clear();Reset();
            try{var e=Vault.Read(provider);if(e==null)return;e.Enabled=!e.Enabled;Vault.Write(provider,e);Update();Send("accountSaved",provider);}
            catch{status.Text="未能更新凭据。";}
        };
        remove.Click+=(_,_)=>{
            if(!armed){armed=true;remove.Content="确认移除";status.Text="再次点击确认移除本机凭据。";return;}
            try{Vault.Write(provider,new Entry());Clear();Reset();Update();Send("accountSaved",provider);}
            catch{status.Text="移除失败，请检查凭据管理器。";}
        };
    }
}
