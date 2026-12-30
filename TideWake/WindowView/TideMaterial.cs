using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using Microsoft.Win32;

internal sealed class TideButton:Button {
    bool over,down;
    internal TideButton(){
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
    }
    protected override void OnMouseEnter(EventArgs e){over=true;Invalidate();base.OnMouseEnter(e);}
    protected override void OnMouseLeave(EventArgs e){over=down=false;Invalidate();base.OnMouseLeave(e);}
    protected override void OnMouseDown(MouseEventArgs e){down=true;Invalidate();base.OnMouseDown(e);}
    protected override void OnMouseUp(MouseEventArgs e){down=false;Invalidate();base.OnMouseUp(e);}
    protected override void OnPaintBackground(PaintEventArgs e){
        if(Parent==null||SystemInformation.HighContrast){base.OnPaintBackground(e);return;}
        e.Graphics.Clear(Parent.BackColor);
    }
    protected override void OnPaint(PaintEventArgs e){
        if(SystemInformation.HighContrast||Width<10||Height<10){base.OnPaint(e);return;}
        var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
        float d=Math.Min(Height-3,Math.Min(Width-3,TideMaterial.Px(29)));
        float x=Width-1.5f-d,y=Height-1.5f-d;
        using(var outline=new GraphicsPath()){
            outline.AddArc(1,1,d,d,180,90);outline.AddArc(x,1,d,d,270,90);
            outline.AddArc(x,y,d,d,0,90);outline.AddArc(1,y,d,d,90,90);outline.CloseFigure();
            var fill=down?FlatAppearance.MouseDownBackColor:over?FlatAppearance.MouseOverBackColor:BackColor;
            using(var surface=new LinearGradientBrush(ClientRectangle,ControlPaint.Light(fill,.07f),fill,90f))
            using(var edge=new Pen(Focused&&ShowFocusCues?ForeColor:FlatAppearance.BorderColor,Focused&&ShowFocusCues?2:1)){
                g.FillPath(surface,outline);g.DrawPath(edge,outline);
            }
        }
        TextRenderer.DrawText(g,Text,Font,ClientRectangle,Enabled?ForeColor:SystemColors.GrayText,
            TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis);
    }
}

// Scoped to Tide's own top-level forms. No global accent, color key or window opacity.
internal static class TideMaterial {
    [DllImport("user32")] static extern uint GetDpiForSystem();
    internal static int Px(int n){
        try{return (int)Math.Round(n*GetDpiForSystem()/96.0);}catch(EntryPointNotFoundException){return n;}
    }
    internal static void Layout(Control c,int x,int y,int w,int h){c.SetBounds(Px(x),Px(y),Px(w),Px(h));}
    [StructLayout(LayoutKind.Sequential)]
    struct Margins {public int Left,Right,Top,Bottom;}
    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(IntPtr hwnd,int key,ref int value,int bytes);
    [DllImport("dwmapi")] static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd,ref Margins margins);
    static bool Setting(string key,bool fallback){
        try{return (int)Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",key,fallback?1:0)!=0;}
        catch{return fallback;}
    }
    static void Apply(Form f){
        if(!f.IsHandleCreated||f.IsDisposed)return;
        bool dark=!Setting("AppsUseLightTheme",true),contrast=SystemInformation.HighContrast;
        Color fg=contrast?SystemColors.WindowText:dark?Color.FromArgb(248,249,252):Color.FromArgb(22,27,34);
        Color bg=contrast?SystemColors.Window:dark?Color.FromArgb(32,35,40):Color.FromArgb(242,245,250);
        Color surface=contrast?SystemColors.Control:dark?Color.FromArgb(53,57,64):Color.FromArgb(249,250,253);
        Color border=dark?Color.FromArgb(83,89,98):Color.FromArgb(209,215,224);
        Color accent=contrast?SystemColors.Highlight:dark?Color.FromArgb(160,207,255):Color.FromArgb(26,90,173);
        bool glass=false;
        try{
            int theme=dark?1:0,corner=2;
            DwmSetWindowAttribute(f.Handle,20,ref theme,4);
            DwmSetWindowAttribute(f.Handle,33,ref corner,4);
            bool allow=!contrast&&Setting("EnableTransparency",true)&&!SystemInformation.TerminalServerSession;
            int backdrop=allow?3:1; // TRANSIENTWINDOW, same desktop acrylic family as TideDock.Settings
            int ok=DwmSetWindowAttribute(f.Handle,38,ref backdrop,4);
            int pad=allow&&ok==0?-1:0;
            var margins=new Margins{Left=pad,Right=pad,Top=pad,Bottom=pad};
            glass=DwmExtendFrameIntoClientArea(f.Handle,ref margins)==0&&pad<0;
        }catch(EntryPointNotFoundException){}catch(DllNotFoundException){}
        f.BackColor=glass?Color.Black:bg;f.ForeColor=fg;
        foreach(Control c in f.Controls){
            c.ForeColor=fg;
            if(c is Label||c is CheckBox)c.BackColor=Color.Transparent;
            if(c is Label)((Label)c).UseCompatibleTextRendering=true;
            if(c is ComboBox){c.BackColor=surface;((ComboBox)c).FlatStyle=FlatStyle.Flat;}
            var b=c as Button;
            if(b==null)continue;
            bool active=object.Equals(b.Tag,"selected");
            b.UseVisualStyleBackColor=false;b.FlatStyle=contrast?FlatStyle.System:FlatStyle.Flat;
            b.BackColor=active?accent:surface;
            b.ForeColor=active?(contrast?SystemColors.HighlightText:dark?Color.FromArgb(12,30,55):Color.White):fg;
            b.FlatAppearance.BorderSize=1;
            b.FlatAppearance.BorderColor=active?accent:border;
            b.FlatAppearance.MouseOverBackColor=active?accent:dark?Color.FromArgb(71,76,85):Color.FromArgb(225,235,249);
            b.FlatAppearance.MouseDownBackColor=active?accent:dark?Color.FromArgb(89,98,110):Color.FromArgb(192,214,241);
            b.TextAlign=ContentAlignment.MiddleCenter;
        }
        f.Invalidate(true);
    }
    internal static void Attach(Form f){
        f.AutoScaleMode=AutoScaleMode.None;
        var target=f.ClientSize;
        f.SuspendLayout();
        f.ClientSize=new Size(Px(target.Width),Px(target.Height));
        foreach(Control c in f.Controls)Layout(c,c.Left,c.Top,c.Width,c.Height);
        f.ResumeLayout(false);
        f.HandleCreated+=delegate{Apply(f);};
        f.Load+=delegate{Apply(f);};
        f.Activated+=delegate{Apply(f);};
        UserPreferenceChangedEventHandler changed=delegate{
            try{if(f.IsHandleCreated&&!f.IsDisposed)f.BeginInvoke(new Action(delegate{Apply(f);}));}catch(InvalidOperationException){}
        };
        SystemEvents.UserPreferenceChanged+=changed;
        f.Disposed+=delegate{SystemEvents.UserPreferenceChanged-=changed;};
    }
    internal static void Refresh(Form form){Apply(form);}
}
