using Qinghe.Core;
using Qinghe.Desktop;
using Qinghe.Tests;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using System.Net.WebSockets;
using System.Diagnostics;
using System.Text.Json;

internal static class Program
{
    private static MainWindow _window=null!;
    private static DesktopModel _vm=null!;
    private static string _target="";
    public static void Check(bool ok,string message)
    {
        if(!ok) throw new InvalidOperationException(message);
    }
    private static void RunWithDispatcher(Func<Task> run)
    {
        var task=run();
        var frame=new DispatcherFrame();
        _=task.ContinueWith(t=>_window.Dispatcher.BeginInvoke(new Action(()=>frame.Continue=false)),TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
    }
    private static async Task Until(Func<bool> condition)
    {
        for(int i=0;i<240;i++){if(condition())return;await Task.Delay(25);}
        throw new TimeoutException("WPF state did not arrive.");
    }
    private static void ClearNotice()
    {
        typeof(MainWindow).GetMethod("DismissToast",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(_window,null);
        Drain();
    }
    private static void Assign(object instance,string name,object? value)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        if(instance.GetType().GetProperty(name,flags) is { } prop)prop.SetValue(instance,value);
        else instance.GetType().GetField(name,flags)!.SetValue(instance,value);
    }
    private static IEnumerable<T> Visuals<T>(DependencyObject item)
    {
        if(item is T value)yield return value;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(item);i++)
            foreach(var ch in Visuals<T>(VisualTreeHelper.GetChild(item,i))) yield return ch;
    }
    private static Button Button(string name)=>Visuals<Button>(_window).FirstOrDefault(x=>AutomationProperties.GetName(x)==name)
        ??throw new Exception("Missing button: "+name);
    private static void Click(string name)
    {
        var btn=Button(name);
        if(!btn.IsEnabled)throw new Exception("Disabled button: "+name);
        btn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Drain();
    }
    private static void Drain()
    {
        _window.UpdateLayout();
        _window.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
        _window.UpdateLayout();
    }
    private static void Size(int w,int h)
    {
        _window.Width=w;_window.Height=h;
        Drain();
    }
    private static PngBitmapEncoder Capture()
    {
        Drain();
        var content=(FrameworkElement)_window.Content;
        int w=(int)Math.Round(content.ActualWidth);
        int h=(int)Math.Round(content.ActualHeight);
        var bmp=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
        bmp.Render(content);
        var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bmp));
        return enc;
    }
    private static void Snap(string name)
    {
        var enc=Capture();
        using var stream=File.Create(Path.Combine(_target,name+".png"));enc.Save(stream);
        Console.WriteLine($"Rendered {name} {enc.Frames[0].PixelWidth} x {enc.Frames[0].PixelHeight}");
    }
    private static async Task<JsonElement> ScanAsync(string python,string script)
    {
        // The simulated phone sees the same pixels as the QR on the display.
        // No direct access to the desktop invitation object in this path.
        using var png=new MemoryStream();
        Capture().Save(png);
        var config=new ProcessStartInfo(python)
        {
            CreateNoWindow=true,UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true
        };
        config.ArgumentList.Add(script);
        config.ArgumentList.Add("--scan-test-window");
        using var scanner=Process.Start(config)??throw new IOException("Could not start QR decoder.");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var reading=scanner.StandardOutput.ReadToEndAsync(timeout.Token);
        await scanner.StandardInput.BaseStream.WriteAsync(png.ToArray(),timeout.Token);
        scanner.StandardInput.Close();
        await scanner.WaitForExitAsync(timeout.Token);
        Check(scanner.ExitCode==0,"independent live screen QR decode failed");
        return JsonSerializer.Deserialize<JsonElement>(await reading);
    }
    [STAThread]
    public static int Main(string[] args)
    {
        var name="Qinghe.Visual."+Guid.NewGuid().ToString("N");
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        app.DispatcherUnhandledException+=(_,e)=>{Console.Error.WriteLine(e.Exception);Environment.ExitCode=1;};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Qinghe.Desktop;component/Assets/Art.xaml")});
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Qinghe.Desktop;component/Assets/Styles.xaml")});
        _target=Path.GetFullPath(args.Length>0?args[0]:"artifacts");
        Directory.CreateDirectory(_target);
        try
        {
            var identity=new IdentityStore(name);
            var db=new DeviceRepository(":memory:",identity.HostPin);
            var prefs=new Preferences{Name="青禾的电脑"};
            Ui.Theme(false);
            _vm=new DesktopModel(prefs,identity,db,true);
            Console.WriteLine("Network discovery: count="+_vm.Networks.Count+", public="+_vm.PublicNetwork+
                ", local endpoint already in use="+(_vm.Adapter?.IsEndpointBusy()??false));
            var lan=new NetworkChoice("sample","WLAN",IPAddress.Parse("192.168.1.108"),IPAddress.Parse("255.255.255.0"),true);
            var sampleProfile=new NetworkProfile("test-A",false);
            var networkPrefs=new Preferences();
            networkPrefs.RememberNetwork(lan,sampleProfile);
            Check(networkPrefs.Matches(lan,sampleProfile) && !networkPrefs.Matches(lan,null) &&
                !networkPrefs.Matches(lan,new("test-B",false)) && !networkPrefs.Matches(lan with{Id="wired"},sampleProfile),
                "automatic listening must be bound to the selected Windows network");
            Assign(_vm,"Networks",new[]{lan});Assign(_vm,"Adapter",lan);Assign(_vm,"PublicNetwork",true);
            _window=new MainWindow(_vm){ShowInTaskbar=false,ShowActivated=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=-10000,Top=-10000,
                Width=1280,Height=820};
            _window.Show();
            Snap("connect");
            Size(960,640);Snap("connect-small");
            Assign(_vm,"PortBusy",true);_vm.Render();Snap("port-busy");Click("连接帮助");Snap("help");Click("知道了");
            Assign(_vm,"PortBusy",false);
            Assign(_vm,"Adapter",null);Assign(_vm,"Networks",Array.Empty<NetworkChoice>());Assign(_vm,"PublicNetwork",null);
            _vm.Render();Snap("no-network");
            Check(!Button("开启监听并生成二维码").IsEnabled,"no network button");
            Assign(_vm,"Adapter",lan);Assign(_vm,"Networks",new[]{lan});Assign(_vm,"PublicNetwork",false);
            _vm.Hub.Started();
            Assign(_vm.Server,"Network",lan);
            var invite=_vm.Hub.CreateInvite(prefs.Name,lan.Address);
            _vm.Render();
            Snap("qr-small");
            Size(1280,820);Snap("qr");
            Click("放大二维码");Snap("qr-large");
            _vm.OnTick(invite.ExpiresAt);
            Drain();
            Check(_vm.InviteExpired && _vm.Hub.Invitation==null &&
                !Visuals<Image>(_window).Any(im=>AutomationProperties.GetName(im)=="青禾记账配对二维码") &&
                Button("生成配对二维码").IsEnabled,"expanded QR discarded on expiry");
            Snap("expired");
            var originalName=prefs.Name;
            prefs.Name=new string('禾',48);
            Click("生成配对二维码");
            Size(960,640);Snap("qr-long");
            prefs.Name=originalName;
            Size(1280,820);
            Click("重新生成");
            invite=_vm.Hub.Invitation!;
            Click("放大二维码");Click("关闭");_vm.OnTick(Protocol.Now);
            string id=System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(
                System.Buffers.Text.Base64Url.DecodeFromChars(invite.Code)).GetProperty("inviteId").GetString()!;
            using var phoneKey=System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
            var proof=new Proof("pair",Protocol.Token(16),id,"",phoneKey.ExportSubjectPublicKeyInfo());
            var decision=db.Register(proof);
            Assign(_vm.Hub,"_pending",decision.Pending);
            _vm.Render();Snap("approval");
            if(Button("允许只读访问").IsEnabled)throw new Exception("unexpected auto approval");
            Visuals<CheckBox>(_window).Single().IsChecked=true;
            Click("允许只读访问");
            ClearNotice();
            Snap("offline");
            Click("管理设备");Snap("devices");
            Click("撤销授权");Snap("revoke");Click("取消");
            Click("设置");Snap("settings");
            _vm.Navigate(Screen.Bills);
            var sample=new SampleLedger();
            var snapshot=new ReadClient(sample).LoadAsync(Period.Month(sample.Month),default).GetAwaiter().GetResult();
            Assign(_vm,"_phone",sample);Assign(_vm,"Range",snapshot.Period);
            Assign(_vm,"Data",snapshot);_vm.Render();
            Snap("bills");
            Visuals<ListBox>(_window).Single(x=>x.GetType().Name=="BillList").SelectedIndex=0;
            Snap("details");
            Size(960,640);Snap("details-small");
            Click("关闭详情");Snap("bills-small");
            Click("统计");Snap("stats-small");
            Size(1280,820);Snap("stats");
            Click("切换深色模式");Snap("stats-dark");
            Click("账单");Snap("bills-dark");Click("隐藏金额");Snap("hidden");
            if(Visuals<TextBlock>(_window).Any(t=>t.Text.Contains("8,522") || t.Text.Contains("26.50")))
                throw new Exception("masked value visible");
            Click("显示金额");
            Click("设备");Click("添加手机");Snap("pair-dark");
            Click("切换浅色模式");
            _vm.Hub.CancelInvitation();Drain();
            Assign(_vm.Server,"Network",null);
            _vm.Navigate(Screen.Bills);
            Assign(_vm,"_phone",sample);Assign(_vm,"Range",snapshot.Period);
            Assign(_vm,"Data",snapshot);_vm.Render();
            var field=Visuals<TextBox>(_window).Single(x=>AutomationProperties.GetName(x)=="搜索备注");
            field.Text="最后一笔";Click("搜索所选日期范围内的备注");
            for(int i=0;_vm.Reading && i<200;i++){ Thread.Sleep(4);Drain(); }
            if(_vm.Data?.Bills.Count!=63 || _vm.Filters.Apply(_vm.Data).Count!=1)throw new Exception("Cross-page search");
            Snap("search");
            Click("清除筛选");
            Click("统计");
            Click("查看分类「居家」的账单");
            Check(_vm.Page==Screen.Bills && _vm.Filters.CategoryId=="c4" && _vm.Filters.Kind=="expense" &&
                _vm.Filters.Apply(_vm.Data).All(x=>x.Category=="c4"),"category navigation");
            Click("统计");
            Click("查看标签「朋友」的账单");
            Check(_vm.Page==Screen.Bills && _vm.Filters.TagId=="t2" && _vm.Filters.CategoryId==null &&
                _vm.Filters.Apply(_vm.Data).All(x=>x.Tags.Contains("t2")),"tag navigation");
            Click("统计");
            Click("按日查看");
            Check(Visuals<TextBox>(_window).Any(x=>AutomationProperties.GetName(x)=="日期"),"day picker missing");
            Click("取消");
            Click("隐藏金额");
            Check(!Visuals<TextBlock>(_window).Any(t=>t.Text.Contains("5,599") || t.Text.Contains("8,946")),"stats mask");
            Click("显示金额");
            _vm.Navigate(Screen.Bills);
            Assign(_vm,"_phone",sample);
            _vm.ApplyFilter(new(Search:"最后一笔"));
            _vm.PauseAsync(true).GetAwaiter().GetResult();Drain();
            if(_vm.Data!=null || _vm.Filters.Active || Visuals<TextBlock>(_window).Any(t=>t.Text.Contains("最后一笔")))
                throw new Exception("lock cleanup");
            Console.WriteLine("PASS network binding / offline / large QR expiry / approval gate / filter across 3 pages / masking / lock cleanup");
            RunWithDispatcher(()=>ConnectedDashboardAsync(lan,args));
            _window.Close();_vm.DisposeAsync().AsTask().GetAwaiter().GetResult();
            return 0;
        }
        catch(Exception ex){ Console.Error.WriteLine(ex);return 1; }
        finally {IdentityStore.Delete(name);app.Shutdown();}
    }

    private static async Task ConnectedDashboardAsync(NetworkChoice fakeAdapter,string[] args)
    {
        await _vm.PauseAsync(false);
        var hub=_vm.Hub;
        using var certificate=_vm.Identity.Issue(fakeAdapter.Address);
        var host=LanServer.Build(IPAddress.Loopback,0,certificate,IPAddress.IsLoopback,hub);
        await host.StartAsync();
        Assign(_vm.Server,"_app",host);
        Assign(_vm.Server,"Network",fakeAdapter);
        Assign(_vm,"Adapter",fakeAdapter);
        Assign(_vm,"Networks",new[]{fakeAdapter});
        hub.Started();
        var address=host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        var uri=new Uri(address.Replace("https://","wss://")+Protocol.Path);
        var original=_vm.Device!.Id;
        _vm.Navigate(Screen.Pair);
        Click("生成配对二维码");
        var offer=args is [_, "--scan",var python,var script] ? await ScanAsync(python,script) :
            JsonSerializer.Deserialize<JsonElement>(System.Buffers.Text.Base64Url.DecodeFromChars(hub.Invitation!.Code));
        var advertised=new Uri(offer.Str("direct"));
        var expectedHost=IPAddress.Parse(advertised.Host);
        var expectedPin=offer.Str("hostPin");
        var id=offer.Str("inviteId");
        Check(advertised.Scheme=="wss" && advertised.Port==48631 && expectedHost.Equals(fakeAdapter.Address),
            "QR should advertise the selected interface");
        // Route the test to loopback while checking the IP SAN and pin from
        // the invitation. A mismatch must stop at TLS, before any app messages.
        async Task CheckMismatch(IPAddress hostIp,string pin)
        {
            using var probe=new TestPhone(hostIp);
            try
            {
                using var unexpected=await probe.Open(uri,pin,"pair",id);
                throw new Exception("mismatched server identity accepted");
            }
            catch(WebSocketException)
            {
                Check(hub.LastConnection==null && hub.Pending==null,"mismatch reached the application layer");
            }
        }
        await CheckMismatch(expectedHost,new string('0',64));
        await CheckMismatch(IPAddress.Parse("192.168.1.109"),expectedPin);
        Check(hub.LastConnection==null,"new invitation cannot inherit a status");
        static string StageText()=>Visuals<TextBlock>(_window).Single(t=>AutomationProperties.GetName(t)=="连接进度").Text;
        Click("连接帮助");
        Check(StageText().Contains("尚未收到手机的加密连接"),"diagnostics before any incoming session");
        Click("知道了");
        using var phone=new TestPhone(expectedHost);
        using(var wire=await phone.Open(uri,expectedPin,"pair",id))
        {
            await wire.Next("pending");
            await Until(()=>Visuals<CheckBox>(_window).Any());
            Check(Visuals<TextBlock>(_window).Any(t=>t.Text.Replace(" ","")==phone.Code),"wrong number in approval dialog");
            Check(!Button("允许只读访问").IsEnabled,"approval should require confirmation");
            Visuals<CheckBox>(_window).Single().IsChecked=true;
            await wire.End();
            await Until(()=>hub.AwaitingQuery && !Visuals<CheckBox>(_window).Any());
            Check(hub.Pending==null && hub.ShareableInvitation==null && _vm.Device?.Id==original &&
                !Visuals<Image>(_window).Any(im=>AutomationProperties.GetName(im)=="青禾记账配对二维码"),
                "leaving phone must release dialog, approval, and QR");
            Snap("waiting-query");
        }
        using(var wire=await phone.Open(uri,expectedPin,"query"))
        {
            await wire.Next("pending");
            await Until(()=>Visuals<CheckBox>(_window).Any());
            Check(!hub.AwaitingQuery && !Button("允许只读访问").IsEnabled &&
                Visuals<TextBlock>(_window).Any(t=>t.Text.Replace(" ","")==phone.Code),
                "query must restore same number without retaining confirmation");
            Visuals<CheckBox>(_window).Single().IsChecked=true;
            Click("允许只读访问");
            phone.Id=(await wire.Next("approved")).Str("deviceId");
            Check(!_vm.Online && _vm.Device?.Id==phone.Id,"pair must not expose ledger");
        }
        var sample=new SampleLedger{Month=Period.Month(DateOnly.FromDateTime(DateTime.Today)).Start};
        async Task Respond(ClientWebSocket connection,string version)
        {
            for(int i=0;i<3;i++)
            {
                var m=await connection.Next("read");
                Check(m.Str("revision")==version && (i>0||m.Str("method")=="ledger.meta"),"dashboard read order");
                var data=sample.Reply(m.Str("method"),m.GetProperty("params"));
                await connection.Send(new {op="result",id=m.Str("id"),revision=version,data});
            }
            await Until(()=>_vm.Data?.Version.Value==version && !_vm.Reading);
        }
        Click("连接帮助");
        Check(StageText().Contains("配对已批准"),"help must distinguish approval from a session");
        using var socket=await phone.Open(uri,expectedPin,"session");
        await socket.Next("authenticated");
        await Until(()=>hub.LastConnection?.Stage==LinkStage.WaitingReady);
        _vm.OnTick(Protocol.Now);
        Check(StageText().Contains("等待手机确认账本就绪"),"help should update without reopening");
        Check(!_vm.Online,"before ready");
        await socket.Send(new{op="ready",revision="1"});
        await Respond(socket,"1");
        Check(_vm.Online && _vm.Data?.Bills.Count==30,"automatic read in WPF");
        if(args.Length>1)Console.WriteLine("PASS live WPF QR scan to TLS / exact advertised IP SAN and SPKI / mismatch before handshake / 30 rows");
        Check(StageText().Contains("手机已就绪"),"help observes ready");
        Snap("help-linked");
        Click("知道了");
        Visuals<ListBox>(_window).Single(x=>x.GetType().Name=="BillList").SelectedIndex=0;
        Check(_vm.SelectedBill!=null,"bill detail");
        await socket.Send(new {op="changed",revision="2"});
        await socket.Send(new {op="changed",revision="3"});
        sample.Empty=true;
        await Respond(socket,"3");
        Check(_vm.Data!.Bills.Count==0 && _vm.SelectedBill==null && !Visuals<TextBlock>(_window).Any(x=>x.Text.Contains("午餐")),
            "cleared ledger must clear UI");
        Snap("empty");
        _vm.SwitchDevice(original);
        Check(!_vm.Online && _vm.Data==null,"other phone must not show previous ledger");
        _vm.SwitchDevice(phone.Id);
        sample.Empty=false;
        await Respond(socket,"3");
        Click("加载更多");
        var pending=await socket.Next("read");
        Check(pending.Str("method")=="ledger.bills","next page");
        using var replacement=await phone.Open(uri,expectedPin,"session");
        await replacement.Next("authenticated");
        await Until(()=>!_vm.Online && _vm.Data==null);
        await replacement.Send(new{op="ready",revision="4"});
        await Respond(replacement,"4");
        Check(_vm.Data!.Bills.Count==30 && _vm.Data.Version.Value=="4","discard old session");
        Click("加载更多");
        await replacement.Next("read");
        await replacement.End();
        await Until(()=>!_vm.Online && _vm.Data==null && !_vm.Reading);
        using var resumed=await phone.Open(uri,expectedPin,"session");
        await resumed.Next("authenticated");
        await resumed.Send(new{op="ready",revision="5"});
        await Respond(resumed,"5");
        _vm.Pref.RememberNetwork(fakeAdapter,new NetworkProfile("synthetic-wifi",false));
        var paused=_vm.PauseAsync(true);
        await _vm.PauseAsync(true,power:true);
        await _vm.PauseAsync(true,disconnected:true);
        await _vm.PauseAsync(false,power:true);
        await _vm.PauseAsync(false,disconnected:true);
        Check(_vm.Paused && !_vm.Online && _vm.Data==null &&
            !Visuals<TextBlock>(_window).Any(t=>t.Text.Contains("午餐")),"resume or reconnect cannot unlock a locked session");
        var unlocked=_vm.PauseAsync(false);
        await Task.WhenAll(paused,unlocked);
        Check(!_vm.Paused && !_vm.Connecting && !_vm.Listening && !_vm.Online && _vm.Data==null &&
            hub.Invitation==null && hub.Pending==null && hub.LastConnection==null,
            "rapid unlock on a different network must clear connection diagnostics and not resume the listener");
        await _vm.PauseAsync(true,power:true);
        await _vm.PauseAsync(true);
        await _vm.PauseAsync(false);
        Check(_vm.Paused && !_vm.Listening,"unlock while suspended");
        await _vm.PauseAsync(false,power:true);
        Check(!_vm.Paused && !_vm.Listening,"resume without a previously active listener");
        Console.WriteLine("PASS WSS to WPF approval / ready / hot updates / device isolation / interrupted reads / replacement / reconnect");
        Console.WriteLine("PASS rapid lock and unlock / overlapping sleep and session changes / no listening on a different network");
    }
}
