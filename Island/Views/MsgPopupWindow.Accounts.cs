using AI_Island.Services;
using TideAccounts;

namespace AI_Island.Views;

public partial class MsgPopupWindow
{
    static bool guideWaiting,guideDone;
    internal static Bubble LoginNotice()=>new("accounts","登录并连接账户",
        "点这里连接智能体套餐或云账户，在岛上查看余量和重置时间。","\uE77B",
        SuiteLink.OpenAccounts,Key:AccountGuide.GuideKey,Duration:11000);
    internal static void OfferAccounts(){
        if(guideWaiting || guideDone || !SuiteLink.Managed || SuiteLink.Parked || App.ShuttingDown || island==null)return;
        guideWaiting=true;
        // Schedule against the island UI dispatcher, including the embedded host
        // where startup can precede installation of the synchronization context.
        var timer=new System.Windows.Threading.DispatcherTimer(
            System.Windows.Threading.DispatcherPriority.Background,island.Dispatcher){Interval=TimeSpan.FromSeconds(6.5)};
        timer.Tick+=(_,_)=>{
            timer.Stop();guideWaiting=false;
            if(Quiet || HasKey(AccountGuide.GuideKey))return;
            if(!AccountGuide.ShouldOffer(AccountGuide.Folder,SuiteLink.Balances)){
                guideDone=true;return;
            }
            Post(LoginNotice());
        };
        timer.Start();
    }
    static void GuideLanded(){
        guideDone=true;
        AccountGuide.Seen(AccountGuide.Folder);
    }
}
