using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AI_Island.Services;

namespace AI_Island.Views;
public partial class PopupPageWindow
{
    readonly DispatcherTimer _plansTimer=new(){Interval=TimeSpan.FromSeconds(30)};
    static bool plansFirst=true;
    void OpenAccounts(object sender,RoutedEventArgs e){
        if(SuiteLink.Managed)SuiteLink.OpenAccounts();else PlanWindow.Open();
        Retract();
    }
    void EditPlans(object sender,RoutedEventArgs e){
        PlanWindow.Open();Retract();
    }
    void TogglePlanTab(object sender,RoutedEventArgs e){
        plansFirst=sender==PlanTab;
        LayoutBooks();
        BalanceScroll.ScrollToTop();
    }
    void LayoutBooks(){
        int n=PlanRows.Children.Count,m=ExtraBalances.Children.Count;
        bool plans=prefs.ShowPlans && (m==0 || plansFirst && n>0);
        PlanHead.Visibility=prefs.ShowPlans || SuiteLink.Managed || m>0?Visibility.Visible:Visibility.Collapsed;
        AccountEntry.Visibility=SuiteLink.Managed?Visibility.Visible:Visibility.Collapsed;
        AccountEntry.Content=m+n==0?"登录并连接":"账户中心";
        EditPlanEntry.Visibility=prefs.ShowPlans?Visibility.Visible:Visibility.Collapsed;
        PlanTab.Visibility=prefs.ShowPlans?Visibility.Visible:Visibility.Collapsed;
        MoneyTab.Visibility=m==0?Visibility.Collapsed:Visibility.Visible;
        MoneyTab.Content=$"账户余额  {m}";
        PlanTab.Content=$"套餐额度  {n}";
        PlanTab.FontWeight=plans?FontWeights.Bold:FontWeights.Normal;
        MoneyTab.FontWeight=plans?FontWeights.Normal:FontWeights.Bold;
        ExtraBalances.Visibility=plans?Visibility.Collapsed:Visibility.Visible;
        PlanRows.Visibility=plans?Visibility.Visible:Visibility.Collapsed;
        int count=plans?n:m;
        int slots=Math.Min(Math.Clamp(prefs.Slots,1,3),count);
        BalanceScroll.Height=98*slots;
        BalanceScroll.Visibility=count>0?Visibility.Visible:Visibility.Collapsed;
    }
    void PlansChanged(){
        if(_retracting)return;
        PlanRows.Children.Clear();
        if(prefs.ShowPlans){
            var accounts=AccountResetService.Providers.SelectMany(s=>PlanBook.List(s)
                .Where(a=>PlanBook.Profile(s,a.AccountKey).Visible).Select(a=>(source:s,account:a)))
                .OrderByDescending(p=>p.source.CurrentKey==p.account.AccountKey)
                .ThenByDescending(p=>p.account.Manual);
            var now=DateTimeOffset.UtcNow;
            foreach(var (s,a) in accounts){
                var grid=new Grid{Width=Math.Max(196,Width-98)};
                grid.RowDefinitions.Add(new(){Height=new GridLength(20)});
                grid.RowDefinitions.Add(new(){Height=new GridLength(26)});
                grid.RowDefinitions.Add(new(){Height=new GridLength(20)});
                var top=new DockPanel();
                var state=PlanWindow.Line(PlanBook.State(s,a)+"  ›",12,"InkAccent");
                DockPanel.SetDock(state,Dock.Right);top.Children.Add(state);
                string fullName=s.Title+"  ·  "+PlanBook.Label(s,a);
                top.Children.Add(PlanWindow.Line(fullName,12,"InkDim"));grid.Children.Add(top);
                var main=PlanWindow.Line(a.Credits!=null?PlanBook.Metric(a,now):string.Join("    ",a.Windows.Where(w=>w.ResetsAt>now)
                    .Select(w=>PlanBook.Kind(w)+" "+PlanBook.Remaining(w,now))
                    .Take(2).DefaultIfEmpty(PlanBook.Metric(a,now))),15);
                main.FontWeight=FontWeights.SemiBold;Grid.SetRow(main,1);grid.Children.Add(main);
                var next=a.Windows.Where(w=>w.ResetsAt>now).OrderBy(w=>w.ResetsAt).FirstOrDefault();
                var when=next==null?"":(s.IsBuddy?"基础重置 ":"重置 ")+PlanBook.Stamp(next.ResetsAt);
                string detail=string.Join(" · ",new[]{a.Plan,when,"记录 "+PlanBook.Stamp(a.CheckedAt)}.Where(x=>!string.IsNullOrWhiteSpace(x)));
                var bottom=PlanWindow.Line(detail,12,"InkDim");
                Grid.SetRow(bottom,2);grid.Children.Add(bottom);
                var b=new Button{Content=grid,Style=(Style)FindResource("MacButtonStyle"),Height=90,
                    Padding=new Thickness(10,6,10,6),Margin=new Thickness(0,8,10,0),
                    ToolTip=fullName+" · 北京时间\n"+detail+"\n"+PlanBook.Details(a,now)+"\n点击查看该账号重置日历"};
                b.Click+=(_,_)=>{ResetCalendarWindow.OpenAccount(this,s,a.AccountKey);Retract();};
                System.Windows.Automation.AutomationProperties.SetName(b,fullName+" "+main.Text+" 重置日历");
                PlanRows.Children.Add(b);
            }
        }
        LayoutBooks();
    }
}
