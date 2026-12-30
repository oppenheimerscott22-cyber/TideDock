using System.Windows;
using System.Windows.Controls;
using Row=(long Id,string App,string Title,string Body,string Clock,bool Unread,bool Important,bool Masked);
namespace TideDock.Panels;

public sealed partial class DesktopPanel {
    Row[] noticeData=[];
    Action<long,string>? noticeAction;
    StackPanel? noticeRows;
    TextBlock? noticeTitle;
    public void SetNotices(Row[] data,Action<long,string> action){
        noticeAction=action;
        if(ReferenceEquals(data,noticeData))return;
        noticeData=data;RenderNotices();
    }
    void RenderNotices(){
        if(noticeRows==null || noticeTitle==null)return;
        int count=noticeData.Count(r=>r.Unread);
        noticeTitle.Text=count>0?$"通知 · {count}":"通知";
        noticeRows.Children.Clear();
        if(noticeData.Length==0){
            Put(noticeRows,Pad(Txt("本次运行暂无消息",13,Soft),20,4,20,6));
            if(visited.Count>0)Put(noticeRows,Pad(Txt("最近打开 · "+visited[0].Name,13,Ink),20,3,20,4));
        }
        foreach(var r in noticeData){
            var layout=Box("* 58");
            bool urgent=r.Unread && r.Important;
            var copy=Box("* a","22 22");
            var title=Put(copy,Txt("",13.5,urgent?Accent:Ink,r.Unread));
            Put(copy,Pad(Txt(r.Clock,12,Soft),6,0,0,0),1);
            var summary=Put(copy,Txt("",12.5,Soft),0,1);
            Grid.SetColumnSpan(summary,2);
            void Reveal(bool open){
                bool hide=r.Masked && !open;
                title.Text=(urgent?"待确认 · ":r.Unread?"● ":"")+(hide?r.App:r.Title);
                summary.Text=hide?"悬停查看内容":r.Body.Replace('\r',' ').Replace('\n',' ');
            }
            Reveal(false);
            var button=Btn(Pad(copy,10,0,6,0),"查看消息来源",()=>{
                Dismiss();noticeAction?.Invoke(r.Id,"open");
            },0,52,Card);
            button.ToolTip=null;
            button.MouseEnter+=(_,_)=>{
                Reveal(true);
                // Multiline detail lives in the glass, never a public tooltip HWND.
                if(r.Body.Length>24 || r.Body.Contains('\n')){
                    summary.Text=r.Body;summary.TextWrapping=TextWrapping.Wrap;
                    summary.MaxHeight=120;copy.RowDefinitions[1].Height=GridLength.Auto;
                    button.Height=double.NaN;copy.Margin=new Thickness(10,6,6,8);
                }
            };
            button.MouseLeave+=(_,_)=>{
                Reveal(false);summary.TextWrapping=TextWrapping.NoWrap;
                copy.RowDefinitions[1].Height=new GridLength(22);
                button.Height=52;copy.Margin=new Thickness(10,0,6,0);
            };
            Put(layout,button);
            if(r.Unread)Put(layout,Btn(Txt(urgent?"确认":"已读",12,urgent?Accent:Ink),
                urgent?"确认这条重要提醒":"标记这条消息已读",()=>noticeAction?.Invoke(r.Id,"confirm"),52,32,Card),1);
            Put(noticeRows,Pad(layout,12,1,8,4));
        }
    }
}
