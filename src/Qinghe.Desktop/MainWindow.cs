using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Qinghe.Core;
using static Qinghe.Desktop.Ui;
using Forms=System.Windows.Forms;
using Screen=Qinghe.Desktop.Screen;

namespace Qinghe.Desktop;

internal sealed partial class MainWindow : Window
{
    private readonly DesktopModel _vm;
    private readonly Grid _root=GridOf();
    private readonly Grid _frame=GridOf([0,-1],[66,-1]);
    private readonly Border _body=new();
    private readonly Border _nav=new();
    private readonly Border _header=new();
    private readonly Grid _overlay=GridOf();
    private readonly Border _toast=new();
    private readonly DispatcherTimer _toastTimer=new(){Interval=TimeSpan.FromSeconds(4)};
    private Forms.NotifyIcon? _tray;
    private System.Drawing.Icon? _trayIcon;
    private TextBlock? _clockText;
    private TextBlock? _largeClock;
    private TextBlock? _progressText;
    private Action? _refreshHelp;
    private DateTime _lastCopied;
    private uint _copySequence;
    private bool _compact;
    private bool _exiting;
    private bool _close;
    private bool _modalSensitive;
    private string? _dialogRequest;
    private bool _largeQr;
    private string? _lastInvite;
    private double _ledgerOffset;
    private ListBox? _billList;
    private string? _lastSearch;
    private bool _wasMaximized;
    private readonly bool _test;
    private Preferences P=>_vm.Pref;
    private double Gap=>_compact?16:26;
    private static readonly HorizontalAlignment LeftX=HorizontalAlignment.Left;
    private static readonly HorizontalAlignment RightX=HorizontalAlignment.Right;
    private static readonly HorizontalAlignment CenterX=HorizontalAlignment.Center;
    private static readonly VerticalAlignment TopY=VerticalAlignment.Top;

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(nint handle,uint affinity);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    public MainWindow(DesktopModel vm)
    {
        _vm=vm;_test=vm.InTest;
        Title="青禾记账电脑版";
        Icon=BitmapFrame.Create(new Uri("pack://application:,,,/Qinghe.Desktop;component/Assets/Qinghe.ico"));
        Width=Math.Min(1280,SystemParameters.WorkArea.Width-24);
        Height=Math.Min(820,SystemParameters.WorkArea.Height-24);
        MinWidth=960;MinHeight=640;
        _compact=Width<1140 || Height<745;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        WindowStyle=WindowStyle.None;
        WindowChrome.SetWindowChrome(this,new WindowChrome{
            CaptionHeight=0,ResizeBorderThickness=new Thickness(6),GlassFrameThickness=Zero,
            CornerRadius=new CornerRadius(0),UseAeroCaptionButtons=false});
        UseLayoutRounding=true;
        SnapsToDevicePixels=true;
        TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this,TextRenderingMode.ClearType);
        FontFamily=Chinese;FontSize=14;
        DataContext=vm;Content=_root;
        _frame.At(_root);
        _nav.At(_frame);
        Grid.SetRowSpan(_nav,2);
        _header.At(_frame,1);
        _body.At(_frame,1,1);
        _overlay.At(_root);
        _overlay.Background=Solid("#710B2223");
        _overlay.Visibility=Visibility.Collapsed;
        _toast.At(_root).Align(CenterX,VerticalAlignment.Bottom).Place(bottom:30);
        _toast.Padding=new Thickness(19,12,19,12);
        _toast.CornerRadius=new CornerRadius(10);
        _toast.IsHitTestVisible=false;
        _toast.MaxWidth=680;
        _toast.Visibility=Visibility.Collapsed;
        _toastTimer.Tick+=(_,_)=>DismissToast();
        vm.Changed+=Render;
        vm.Tick+=UpdateClock;
        vm.Attention+=()=>{if(!_test)Restore();};
        vm.Feedback+=Toast;
        vm.Cleared+=ClearSensitive;
        SizeChanged+=(_,_)=>{
            var compact=ActualWidth<1140 || ActualHeight<745;
            if(compact!=_compact){_compact=compact;Render();}
        };
        StateChanged+=(_,_)=>{ if(WindowState!=WindowState.Minimized) { _wasMaximized=WindowState==WindowState.Maximized;Render(); } };
        PreviewKeyDown+=KeyPressed;
        if(!_test)
        {
            SourceInitialized+=(_,_)=>CapturePolicy();
            Loaded+=async (_,_)=>{
                SystemEvents.SessionSwitch+=SessionSwitch;
                SystemEvents.PowerModeChanged+=Power;
                Tray();
                await vm.InitializeAsync();
            };
            Closing+=async (_,args)=>
            {
                if(_close)return;
                args.Cancel=true;
                if(_exiting)return;
                _exiting=true;
                SystemEvents.SessionSwitch-=SessionSwitch;
                SystemEvents.PowerModeChanged-=Power;
                if(_tray!=null){ _tray.Visible=false;_tray.Dispose();_trayIcon?.Dispose(); }
                _toastTimer.Stop();ClearClipboard();Hide();
                try{await vm.DisposeAsync();}
                finally
                {
                    _close=true;
                    _=Dispatcher.BeginInvoke(new Action(()=>{ Close();Application.Current.Shutdown(); }));
                }
            };
        }
        Render();
    }
    private void Tray()
    {
        using var res=Application.GetResourceStream(new Uri("pack://application:,,,/Qinghe.Desktop;component/Assets/Qinghe.ico")).Stream;
        _trayIcon=new System.Drawing.Icon(res,32,32);
        _tray=new Forms.NotifyIcon{ Icon=_trayIcon,Visible=true,ContextMenuStrip=new Forms.ContextMenuStrip() };
        _tray.DoubleClick+=(_,_)=>Dispatcher.Invoke(Restore);
        _tray.ContextMenuStrip.Items.Add("打开青禾记账",null,(_,_)=>Dispatcher.Invoke(Restore));
        _tray.ContextMenuStrip.Items.Add("关闭局域网监听",null,(_,_)=>Dispatcher.Invoke(()=>_=_vm.StopAsync()));
        _tray.ContextMenuStrip.Items.Add("退出",null,(_,_)=>Dispatcher.Invoke(Close));
        UpdateTray();
    }
    private void UpdateTray()
    {
        if(_tray==null || _exiting)return;
        _tray.Text="青禾记账 · "+(_vm.Paused?"已锁定":_vm.Hub.Pending!=null?"等待审批":_vm.Online?"在线，只读":_vm.Listening?"等待手机连接":"监听已关闭");
        _tray.ContextMenuStrip!.Items[1].Enabled=_vm.Listening;
    }
    private void SessionSwitch(object s,SessionSwitchEventArgs e)
    {
        if(e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock or
            SessionSwitchReason.RemoteDisconnect or SessionSwitchReason.RemoteConnect or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.ConsoleConnect)
            Dispatcher.BeginInvoke(new Action(()=>_= _vm.PauseAsync(e.Reason is SessionSwitchReason.SessionLock or
                SessionSwitchReason.RemoteDisconnect or SessionSwitchReason.ConsoleDisconnect,
                disconnected:e.Reason is not (SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock))),DispatcherPriority.Send);
    }
    private void Power(object s,PowerModeChangedEventArgs e)
    {
        if(e.Mode is PowerModes.Suspend or PowerModes.Resume)
            Dispatcher.BeginInvoke(new Action(()=>_=_vm.PauseAsync(e.Mode==PowerModes.Suspend,true)),DispatcherPriority.Send);
    }
    private void CapturePolicy()
    {
        if(_test)return;
        if(!SetWindowDisplayAffinity(new WindowInteropHelper(this).Handle,P.ScreenPrivacy ? 0x11u : 0u) && P.ScreenPrivacy)
            Toast("系统未能开启截屏保护，请注意屏幕隐私。");
    }
    public void Restore()
    {
        if(_exiting)return;
        if(WindowState==WindowState.Minimized)WindowState=_wasMaximized?WindowState.Maximized:WindowState.Normal;
        Show();Activate();
    }
    private void Maximize()=>WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;
    private void Drag(object sender,MouseButtonEventArgs e)
    {
        if(e.ChangedButton!=MouseButton.Left || e.ButtonState!=MouseButtonState.Pressed)return;
        if(e.ClickCount==2)Maximize();
        else if(WindowState!=WindowState.Maximized)DragMove();
    }
    private void ClearSensitive()
    {
        _lastSearch=null;_billList=null;_ledgerOffset=0;
        _body.Child=null;
        DismissToast();
        if(_modalSensitive || _vm.Paused)CloseModal();
        if(_vm.Paused)ClearClipboard();
        Keyboard.ClearFocus();
    }
    private void KeyPressed(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Escape && _overlay.Visibility==Visibility.Visible)
        {
            if(_dialogRequest==null)CloseModal();
            e.Handled=true;
        }
        else if(e.Key==Key.Escape && _vm.SelectedBill!=null){_vm.SelectedBill=null;Render();}
        else if(e.Key==Key.F5 && _vm.Online && _overlay.Visibility!=Visibility.Visible)_=_vm.LoadAsync();
    }
    private void Render()
    {
        if(_exiting)return;
        var code=_vm.Hub.ShareableInvitation?.Code;
        if(_lastInvite!=code)
        {
            ClearClipboard();
            if(_largeQr)CloseModal();
            _lastInvite=code;
        }
        if(_dialogRequest!=null && _dialogRequest!=_vm.Hub.Pending?.Request)CloseModal();
        if(_vm.Paused)
        {
            _frame.Visibility=Visibility.Hidden;CloseModal();
            _body.Child=_header.Child=_nav.Child=null;
            UpdateTray();return;
        }
        _frame.Visibility=Visibility.Visible;
        Background=_root.Background=B("Background");Foreground=B("Ink");
        _frame.Margin=WindowState==WindowState.Maximized?new Thickness(8):new Thickness(1);
        _frame.ColumnDefinitions[0].Width=new GridLength(_compact?158:194);
        _frame.RowDefinitions[0].Height=new GridLength(_compact?58:68);
        _nav.Child=Navigation();
        _header.Child=Header();
        _clockText=_progressText=null;
        _billList=null;
        _body.Child=_vm.Page switch
        {
            Screen.Pair=>PairPage(),
            Screen.Devices=>DevicesPage(),
            Screen.Settings=>SettingsPage(),
            Screen.Stats or Screen.Bills when !_vm.Online=>OfflinePage(),
            Screen.Bills=>BillsPage(),
            _=>StatsPage()
        };
        if(_vm.Hub.Pending is { } request && _dialogRequest!=request.Request)Approval(request);
        UpdateClock();
        UpdateTray();
    }
    private UIElement Navigation()
    {
        var area=GridOf(rows:[_compact?68:84,0,-1,0,0]);
        area.Background=B("Sidebar");
        var brand=Row(Art("Brand",36,36),Txt("青禾记账",21,"Ink",true).Place(left:10)).Place(left:_compact?14:24).At(area);
        brand.MouseLeftButtonDown+=Drag;
        var list=Stack().Place(13,16,13).At(area,0,1);
        var entries=new[]{(Screen.Bills,"bills","账单"),(Screen.Stats,"stats","统计"),(Screen.Devices,"devices","设备"),(Screen.Settings,"settings","设置")};
        foreach(var (page,icon,label) in entries)
        {
            bool selected=_vm.Page==page || page==Screen.Devices && _vm.Page==Screen.Pair;
            string fg=selected?"AccentInk":"Muted";
            var btn=Btn(label,()=>{_ledgerOffset=0;_vm.Navigate(page);},"ghost",height:_compact?44:48).Place(bottom:7).Into(list);
            var line=GridOf([24,-1,0]);
            Ico(icon,fg,21).At(line);
            Txt(label,15,fg,selected).Place(left:12).At(line,1);
            if(selected)Dot("Accent",6).At(line,2);
            btn.Content=line;btn.Background=B(selected?"Mint":Clear);
            btn.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            btn.Padding=new Thickness(_compact?14:19,0,17,0);
        }
        var status=Stack().Place(19,0,10,12).At(area,0,3);
        Row(Dot(_vm.Listening?"Green":"Faint",7),Txt(_vm.Listening?"局域网监听中":"监听未开启",13,"Muted").Place(left:8)).Into(status);
        if(_vm.Listening)Num(_vm.Server.Network!.Endpoint,12,"Muted").Place(top:4).Into(status);
        Art("Meadow",double.NaN,_compact?76:103).At(area,0,4);
        var edge=Box(area,"Sidebar",0);
        edge.BorderBrush=B("Line");edge.BorderThickness=new Thickness(0,0,1,0);
        return edge;
    }
    private UIElement Header()
    {
        var h=GridOf([0,-1,0,0,0]);
        h.Background=B("Surface");
        h.MouseLeftButtonDown+=Drag;
        var device=_vm.Device;
        var current=Row(Ico("phone","Muted",19),
            Txt(device?.Alias??"未连接手机",14,"Ink",true).Place(left:8,right:12)).Place(left:Gap).At(h);
        ((TextBlock)current.Children[1]).MaxWidth=_compact?104:165;
        var state=Row(Dot(_vm.Online?"Green":"Faint",6),
            Txt(_vm.Online?"在线 · 只读":device!=null?"离线":"等待连接",12,_vm.Online?"AccentInk":"Muted").Place(left:6));
        var chip=Box(state,_vm.Online?"Mint":"Subtle",12).Align(LeftX);
        chip.Padding=new Thickness(10,4,10,4);
        chip.Into(current);
        if(_vm.Data is { } view && !_compact)Txt("上次读取  "+view.ReadTime.ToString("HH:mm:ss"),13,"Muted").Place(right:12).At(h,2);
        var actions=Row().Place(right:12).At(h,3);
        Btn(P.Hidden?"显示金额":"隐藏金额",()=>{P.Hidden=!P.Hidden;_vm.Save();CloseModal();Render();},"ghost",P.Hidden?"hide":"eye",34).Into(actions);
        IconBtn(P.Dark?"sun":"moon",P.Dark?"切换浅色模式":"切换深色模式",SwitchTheme).Place(left:6).Into(actions);
        var controls=Row().Place(right:10).At(h,4);
        new Border{Background=B("Line"),Width=1,Height=20}.Place(right:12).Into(controls);
        IconBtn("min","最小化",()=>WindowState=WindowState.Minimized).Into(controls);
        IconBtn(WindowState==WindowState.Maximized?"restore":"max","最大化或还原",Maximize).Into(controls);
        IconBtn("close","关闭并停止监听",Close).Into(controls);
        var line=Box(h,"Surface",0);
        line.BorderBrush=B("Line");line.BorderThickness=new Thickness(0,0,0,1);
        return line;
    }
    private void SwitchTheme()
    {
        P.Dark=!P.Dark;_vm.Save();Theme(P.Dark);CloseModal();Render();
    }
    private void Toast(string text)
    {
        _toastTimer.Stop();_toast.Background=B("Ink");
        _toast.Child=Txt(text,14,"Surface",false,true);
        _toast.Visibility=Visibility.Visible;
        _toastTimer.Start();
    }
    private void DismissToast()
    {
        _toastTimer.Stop();_toast.Visibility=Visibility.Collapsed;_toast.Child=null;
    }
    private void Modal(string title,UIElement inner,double width=450,bool dismiss=true,bool sensitive=false)
    {
        _largeQr=false;_largeClock=null;_dialogRequest=null;_refreshHelp=null;
        _overlay.Children.Clear();_frame.IsEnabled=false;_modalSensitive=sensitive;
        var grid=GridOf(rows:[0,0]);
        var head=GridOf([-1,0]).At(grid);
        Txt(title,19,"Ink",true).At(head);
        if(dismiss)IconBtn("close","关闭",CloseModal).At(head,1);
        inner.At(grid,0,1);
        var panel=Box(Scroll(grid),"Surface",18,26).Align(CenterX).At(_overlay);
        panel.Width=width;
        panel.MaxHeight=Math.Max(380,(ActualHeight>0?ActualHeight:Height)-60);
        _overlay.Visibility=Visibility.Visible;
        KeyboardNavigation.SetTabNavigation(panel,KeyboardNavigationMode.Cycle);
        panel.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }
    private void CloseModal()
    {
        _frame.IsEnabled=true;
        _overlay.Children.Clear();_overlay.Visibility=Visibility.Collapsed;
        _dialogRequest=null;_modalSensitive=false;_largeQr=false;_largeClock=null;_refreshHelp=null;
    }
    private void Confirm(string title,string text,string action,Action yes,bool danger=false)
    {
        var buttons=GridOf([-1,12,-1]).Place(top:24);
        Btn("取消",CloseModal).At(buttons);
        Btn(action,()=>{CloseModal();yes();},danger?"danger":"primary").At(buttons,2);
        Modal(title,Stack(Txt(text,14,"Muted",false,true).Place(top:16),buttons));
    }
    private Grid PageTitle(string title,string subtitle,UIElement? action=null)
    {
        var head=GridOf([-1,0]);
        Stack(Txt(title,_compact?23:26,"Ink",true),Txt(subtitle,13,"Muted").Place(top:6)).At(head);
        if(action!=null)action.At(head,1);
        return head;
    }
    private Grid PageShell(UIElement head)
    {
        var shell=GridOf(rows:[0,-1]).Place(Gap,_compact?15:22,Gap,_compact?14:22);
        head.At(shell);return shell;
    }
}
