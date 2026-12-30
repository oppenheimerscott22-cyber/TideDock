using TideDock.Services;
using System.Windows;
using Row=(long Id,string App,string Title,string Body,string Clock,bool Unread,bool Important,bool Masked);

namespace TideDock;

internal sealed partial class App {
    Row[] messages=[];
    static string AppKey(string app)=>DockLayout.Canon(app) switch{
        "qqnt" or "tim"=>"qq","deepseek harness"=>"dsh","飞书"=>"feishu","钉钉"=>"dingtalk",
        "资源管理器"=>"explorer","microsoft teams"=>"ms-teams",var name=>name
    };
    internal static bool Belongs(DockApp app,string key)=>
        key.Length>0 && (AppKey(app.Key)==key || AppKey(app.Label)==key);
    readonly Dictionary<string,int> unread=new(StringComparer.OrdinalIgnoreCase);
    internal static int Badge(DockApp app){
        if(Current is not App a || a.unread.Count==0)return 0;
        return Math.Max(a.unread.GetValueOrDefault(AppKey(app.Key)),a.unread.GetValueOrDefault(AppKey(app.Label)));
    }
    internal static void ReadNotices(DockApp app){
        if(Current is not App a || Badge(app)==0)return;
        foreach(var row in a.messages.Where(r=>r.Unread && !r.Important && Belongs(app,AppKey(r.App))).DistinctBy(x=>x.App).ToArray())
            a.ActOnNotice(row.Id,"source");
    }
    void UpdateNotices(Row[] rows){
        messages=rows;
        unread.Clear();
        foreach(var row in rows)if(row.Unread){
            string key=AppKey(row.App);
            unread[key]=unread.GetValueOrDefault(key)+1;
        }
        dock?.NoticesChanged();
        if(surfaces[2] is {IsVisible:true} panel)panel.SetNotices(rows,ActOnNotice);
    }
    void ActOnNotice(long id,string action)=>island?.NoticeAction?.Invoke(id,action);
    public static bool ActivateNoticeSource(string name)=>Current is App a && a.dock?.GoToApp(AppKey(name))==true;
}
