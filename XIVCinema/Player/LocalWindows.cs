using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace XIVCinema.Player;

internal enum LocalWindow { None, SignIn, Quality, Manage }

/// <summary>
/// Sign-in is a dedicated, interactive WebView2 controller in the local player's own
/// browser environment. It is NEVER passed to the control script, preview pump or chat.
/// Uses the normal browser profile; no credential fields, session import/export or token API.
/// </summary>
internal static class LocalWindows
{
    public const string SignIn = "https://passport.bilibili.com/login";
    public const string Manage = "https://account.bilibili.com/account/home";
    public static bool IsAccountPage(string? address) =>
        Uri.TryCreate(address,UriKind.Absolute,out var uri) && uri.Scheme==Uri.UriSchemeHttps &&
        uri.IsDefaultPort && uri.UserInfo.Length==0 &&
        uri.IdnHost is "passport.bilibili.com" or "www.bilibili.com" or "account.bilibili.com" or "security.bilibili.com";

    public static void Restrict(CoreWebView2 view)
    {
        view.IsMuted=true;
        view.Settings.AreDevToolsEnabled=false;
        view.Settings.AreDefaultContextMenusEnabled=false;
        view.Settings.AreDefaultScriptDialogsEnabled=false;
        view.Settings.IsStatusBarEnabled=false;
        view.Settings.IsGeneralAutofillEnabled=false;
        view.Settings.IsPasswordAutosaveEnabled=false;
        view.Settings.AreHostObjectsAllowed=false;
        view.Settings.IsWebMessageEnabled=false;
        view.Settings.IsZoomControlEnabled=false;
        view.Settings.AreBrowserAcceleratorKeysEnabled=false;
        view.NewWindowRequested+=(_,e)=>e.Handled=true;
        view.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
        view.DownloadStarting+=(_,e)=>{e.Cancel=true;e.Handled=true;};
        view.LaunchingExternalUriScheme+=(_,e)=>e.Cancel=true;
    }
}

internal sealed class Portal : Form
{
    private readonly Panel container;
    private readonly Label description;
    private readonly Label siteLabel;
    private readonly Button apply;
    private readonly Font normal=new("Microsoft YaHei UI",10f,FontStyle.Regular,GraphicsUnit.Point);
    private readonly Font bold=new("Microsoft YaHei UI",10f,FontStyle.Bold,GraphicsUnit.Point);
    private CoreWebView2Controller? embedded;
    private Action? detach;
    private bool closing;
    public LocalWindow Kind {get;}
    public bool ApplyRequested {get;private set;}
    public bool ClosedOrClosing=>IsDisposed||Disposing||closing;
    public bool Attached=>embedded!=null;
    public string HostText=>siteLabel.Text;

    public Portal(LocalWindow kind)
    {
        Kind=kind;
        bool quality=kind==LocalWindow.Quality;
        Text=quality?"XIVCinema  /  官方播放器 · 本机画质和弹幕":"XIVCinema  /  哔哩哔哩 · 本机账号";
        AutoScaleMode=AutoScaleMode.None;
        ShowIcon=false;
        FormBorderStyle=FormBorderStyle.Sizable;
        BackColor=Color.FromArgb(13,25,36);
        ForeColor=Color.WhiteSmoke;
        Font=normal;
        StartPosition=FormStartPosition.CenterScreen;
        ShowInTaskbar=true;
        var desktop=Screen.PrimaryScreen?.WorkingArea??new Rectangle(0,0,1280,800);
        MinimumSize=new Size(680,500);
        var width=Math.Clamp(desktop.Width-84,680,quality?1140:1050);
        var height=Math.Clamp(desktop.Height-95,500,quality?795:750);
        ClientSize=new Size(width,height);
#if CINEMA_OFFLINE_TEST
        StartPosition=FormStartPosition.Manual;
        Location=new Point(-28500,-28300);
        ShowInTaskbar=false;
#endif
        var top=new Panel{Dock=DockStyle.Top,Height=58,Padding=new Padding(20,0,20,0)};
        var bottom=new Panel{Dock=DockStyle.Bottom,Height=72,Padding=new Padding(18,14,18,14)};
        var brand=new Label {Dock=DockStyle.Left,Width=163,Font=bold,Text="XIV   CINEMA",TextAlign=ContentAlignment.MiddleLeft,
            ForeColor=Color.FromArgb(119,226,211)};
        siteLabel=new Label{Dock=DockStyle.Fill,Text="正在打开 B 站官方页面…",TextAlign=ContentAlignment.MiddleLeft};
        top.Controls.Add(siteLabel);top.Controls.Add(brand);
        apply=new Button{Dock=DockStyle.Right,Width=quality?154:204,Text=quality?"返回银幕":"我已完成，刷新本机",FlatStyle=FlatStyle.Flat,
            ForeColor=Color.FromArgb(10,38,41),BackColor=Color.FromArgb(123,227,210),Enabled=quality,Font=bold,UseVisualStyleBackColor=false};
        apply.FlatAppearance.BorderSize=0;
        apply.Click+=(_,_)=>{ ApplyRequested=true; Close(); };
        description=new Label{Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,ForeColor=Color.FromArgb(201,215,225),
            Text=quality?"可在官方底栏选画质或开关弹幕。银幕暂时定格，小队计时继续。":
            "请仅在上方官方网页操作，推荐使用手机哔哩哔哩扫码。登录留在此电脑；关闭窗口可取消刷新。"};
        bottom.Controls.Add(description);bottom.Controls.Add(apply);
        container=new Panel{Dock=DockStyle.Fill,BackColor=Color.Black};
        Controls.Add(container); Controls.Add(bottom); Controls.Add(top);
        container.Resize+=(_,_)=>Fit();
        Move+=(_,_)=>{if(!ClosedOrClosing)embedded?.NotifyParentWindowPositionChanged();};
    }
#if CINEMA_OFFLINE_TEST
    protected override bool ShowWithoutActivation=>true;
    internal void TestApply(){if(apply.Enabled)apply.PerformClick();}
#endif
    private void Fit()
    {
        if(ClosedOrClosing||embedded==null||container.Width<=1||container.Height<=1)return;
        int w=container.Width,h=container.Height;
        if(Kind==LocalWindow.Quality)
        {
            w=Math.Min(w,h*16/9);
            h=w*9/16;
        }
        var bounds=new Rectangle((container.Width-w)/2,(container.Height-h)/2,Math.Max(w,1),Math.Max(h,1));
        embedded.Bounds=bounds;
    }

    public void AttachPlayer(CoreWebView2Controller player, Action returnToSurface, bool site)
    {
        if(Kind!=LocalWindow.Quality||ClosedOrClosing||embedded!=null)throw new InvalidOperationException();
        siteLabel.Text=site?"www.bilibili.com    /    正片播放器":"player.bilibili.com    /    外链播放器";
        embedded=player;
        detach=returnToSurface;
        player.ParentWindow=container.Handle;
        Fit();
        player.IsVisible=true;
        player.NotifyParentWindowPositionChanged();
    }

    public async Task StartAccount(CoreWebView2Environment env
#if CINEMA_OFFLINE_TEST
        ,Action<CoreWebView2>? installFixture
#endif
        )
    {
        if(Kind is not (LocalWindow.SignIn or LocalWindow.Manage)||ClosedOrClosing) return;
        // Keep it entirely separate from the captured player, even while a video is running.
        var controller=await env.CreateCoreWebView2ControllerAsync(container.Handle);
        if(ClosedOrClosing){controller.Close();return;}
        embedded=controller;
        detach=controller.Close;
        var account=controller.CoreWebView2;
        LocalWindows.Restrict(account);
        account.NavigationStarting+=(_,e)=>
        {
            if(ClosedOrClosing||!LocalWindows.IsAccountPage(e.Uri))
            {
                e.Cancel=true;
                if(!ClosedOrClosing)description.Text="外部页面已阻止。请只在本机 B 站官方页面登录。";
                return;
            }
            // Only the public host is shown. Do not store full addresses or inspect page contents.
            siteLabel.Text="https://"+new Uri(e.Uri).IdnHost+"    /    仅本机";
            apply.Enabled=false;
        };
        account.NavigationCompleted+=(_,e)=>
        {
            if(ClosedOrClosing)return;
            if(!e.IsSuccess)
            {
                if(e.WebErrorStatus!=CoreWebView2WebErrorStatus.OperationCanceled)
                    description.Text="官方网页载入失败。请检查网络，然后关闭窗口并重新打开。";
                return;
            }
            apply.Enabled=true;
        };
        account.ProcessFailed+=(_,_)=>{if(!ClosedOrClosing)Close();};
        controller.DefaultBackgroundColor=Color.White;
        controller.IsVisible=true;Fit();
#if CINEMA_OFFLINE_TEST
        installFixture?.Invoke(account);
#endif
        account.Navigate(Kind==LocalWindow.Manage ? LocalWindows.Manage:LocalWindows.SignIn);
    }

    private void ReleaseView()
    {
        closing=true;
        var callback=detach;
        detach=null;embedded=null;
        callback?.Invoke();
    }
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if(!e.Cancel) ReleaseView();
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing)ReleaseView();
        base.Dispose(disposing);
        if(disposing){bold.Dispose();normal.Dispose();}
    }
}