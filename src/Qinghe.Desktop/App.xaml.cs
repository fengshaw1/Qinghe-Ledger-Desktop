using System.Windows;
using System.Windows.Threading;
using System.Threading;
using Qinghe.Core;

namespace Qinghe.Desktop;
public partial class App : Application
{
    private Mutex? _mutex;
    private EventWaitHandle? _wake;
    private RegisteredWaitHandle? _registered;
    private DesktopModel? _model;
    private MainWindow? _window;
    private bool _handlingError;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            _mutex=new Mutex(true,@"Local\Qinghe.NoteMoney.Desktop.v1",out bool first);
            _wake=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\Qinghe.NoteMoney.Desktop.wake");
            if(!first){_wake.Set();Shutdown();return;}
            if(e.Args.Contains("--reset-identity") || e.Args.Contains("--prepare-install") || e.Args.Contains("--prepare-uninstall"))
            {
                Dispatcher.BeginInvoke(new Action(async ()=>await ConfigureInstallation(e.Args)));
                return;
            }
            DispatcherUnhandledException+=Error;
            var prefs = Preferences.Load();
            Directory.CreateDirectory(Preferences.Folder);
            Ui.Theme(prefs.Dark);
            var identity=new IdentityStore();
            var devices=new DeviceRepository(Path.Combine(Preferences.Folder,"devices.db"),identity.HostPin);
            _model=new(prefs,identity,devices);
            _window=new MainWindow(_model);
            MainWindow=_window;
            _registered=ThreadPool.RegisterWaitForSingleObject(_wake,(_,_)=>Dispatcher.BeginInvoke(_window.Restore),
                null,Timeout.Infinite,false);
            _window.Show();
            if(e.Args.Contains("--startup")) _window.WindowState=WindowState.Minimized;
        }
        catch(Exception)
        {
            MessageBox.Show("青禾记账启动失败。请检查当前用户的密钥存储及本地应用数据目录是否可用。","青禾记账",
                MessageBoxButton.OK,MessageBoxImage.Error);
            Shutdown(1);
        }
    }
    // Setup runs without elevation. Only the optional, program-scoped netsh
    // operation requests elevation. This code never starts the listener.
    private async Task ConfigureInstallation(string[] args)
    {
        const string title="青禾记账电脑版";
        try
        {
            bool installing=args.Contains("--prepare-install");
            bool uninstalling=args.Contains("--prepare-uninstall");
            if(installing || uninstalling)
            {
                var prefs=Preferences.Load();
                bool resume=installing && args.Contains("--resume-lan");
                if(prefs.Resume!=resume)
                {
                    prefs.Resume=resume;
                    if(resume){prefs.AdapterId=null;prefs.NetworkId=null;}
                    prefs.Save();
                }
                if(installing && args.Contains("--auto-start"))WindowsOptions.SetStart(true);
                else WindowsOptions.RemoveOwnStartup();
                bool rule=installing && args.Contains("--add-firewall");
                if(uninstalling && Environment.ProcessPath is { } path && await Task.Run(()=>WindowsOptions.FirewallPresent(path))==true)
                    rule=MessageBox.Show("同时移除本安装目录的专用网络防火墙规则？需要 Windows 管理员确认。",
                        title,MessageBoxButton.YesNo,MessageBoxImage.Question)==MessageBoxResult.Yes;
                if(rule)
                {
                    bool ok;
                    try{ok=await WindowsOptions.Firewall(installing);}catch(Exception){ok=false;}
                    if(!ok)MessageBox.Show("防火墙规则未更改。可稍后在「设置」或 Windows 防火墙中管理该规则。",title);
                }
            }
            if(!installing && (args.Contains("--reset-identity") || File.Exists(Preferences.FileName) ||
                File.Exists(Path.Combine(Preferences.Folder,"devices.db")) || System.Security.Cryptography.CngKey.Exists(IdentityStore.DefaultKey)) &&
                MessageBox.Show("同时删除本程序的电脑身份、全部配对记录和偏好设置？\n\n免安装版也使用这份身份。删除后所有手机都需要重新配对。手机账本不会被改动。",
                    title,MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes)
            {
                IdentityStore.Delete();
                foreach(var file in new[]{"devices.db","devices.db-wal","devices.db-shm","devices.db-journal","preferences.json","preferences.json.tmp"})
                    File.Delete(Path.Combine(Preferences.Folder,file));
            }
            Shutdown(0);
        }
        catch(Exception)
        {
            MessageBox.Show("未能完成本机设置操作。请检查用户目录和密钥存储权限。",title);
            Shutdown(1);
        }
    }
    private void Error(object sender,DispatcherUnhandledExceptionEventArgs e)
    {
        if(_handlingError)return;
        _handlingError=true;
        e.Handled=true;
        try
        {
            if(_model!=null && _window!=null && _window.IsLoaded)
                _model.Toast("本次操作未完成，请重新尝试。");
            else
            {
                MessageBox.Show("程序无法正常启动，请检查本机环境后重新打开。","青禾记账");
                Shutdown(1);
            }
        }
        finally{_handlingError=false;}
    }
    protected override void OnExit(ExitEventArgs e)
    {
        _registered?.Unregister(null);
        _wake?.Dispose();_mutex?.Dispose();
        base.OnExit(e);
    }
}
