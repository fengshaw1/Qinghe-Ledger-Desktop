using System.Net.NetworkInformation;
using System.Windows.Threading;
using Qinghe.Core;

namespace Qinghe.Desktop;

internal enum Screen { Bills, Stats, Devices, Settings, Pair }
internal sealed class DesktopModel : IAsyncDisposable
{
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private CancellationTokenSource? _read;
    private CancellationTokenSource? _merge;
    private bool _closing;
    private bool _resume;
    private bool _suspended;
    private bool _locked;
    private bool _disconnected;
    private Task? _activeStop;
    private bool _changing;
    private bool _stopping;
    private bool _ipDirty;
    private string? _seenRequest;
    private long _epoch;
    private int _scanTicks;
    private ILedgerSession? _phone;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    public Preferences Pref { get; }
    public IdentityStore Identity { get; }
    public DeviceRepository Repository { get; }
    public LanServer Server { get; }
    public SessionHub Hub => Server.Hub;
    public event Action? Changed;
    public event Action? Tick;
    public event Action<string>? Feedback;
    public event Action? Cleared;
    public event Action? Attention;
    public bool Listening => Server.Listening;
    public bool Online => _phone?.Online == true && !Paused;
    public bool Paused => _locked || _suspended || _disconnected || _closing;
    public bool Connecting => _changing;
    public bool Reading { get; private set; }
    public string? ReadError { get; private set; }
    public string? NetworkError { get; private set; }
    private const string PortWarning="端口 48631 已被占用。请先关闭其他青禾记账程序的监听，或退出占用该端口的程序后重试。";
    public bool PortBusy { get; private set; }
    public string? NetworkWarning => PortBusy && !Listening ? PortWarning : NetworkError;
    public bool InviteExpired { get; private set; }
    public int Progress { get; private set; }
    public bool? PublicNetwork { get; private set; }
    public NetworkProfile? Profile { get; private set; }
    public IReadOnlyList<NetworkChoice> Networks { get; private set; }=[];
    public NetworkChoice? Adapter { get; private set; }
    public IReadOnlyList<Device> Devices { get; private set; }=[];
    public Device? Device => Devices.FirstOrDefault(x=>x.Active && x.Id==Pref.DeviceId);
    public bool HasDevices => Devices.Any(x=>x.Active);
    public Screen Page { get; private set; }
    public Period Range { get; private set; }=Period.Month(DateOnly.FromDateTime(DateTime.Today));
    public LedgerSnapshot? Data { get; private set; }
    public BillFilter Filters { get; private set; }=new();
    public string? SelectedBill { get; set; }
    public bool IncomeStats { get; set; }
    public bool InTest { get; }

    public DesktopModel(Preferences prefs,IdentityStore identity,DeviceRepository repository,bool inTest=false)
    {
        InTest=inTest;Pref=prefs;Identity=identity;Repository=repository;
        Server=new(identity,repository);
        ReloadDevices();
        Page=HasDevices?Screen.Bills:Screen.Pair;
        ScanAdapters();
        Hub.StateChanged+=StateNotification;
        Hub.Notice+=s=>Post(()=>Feedback?.Invoke(s));
        Hub.RevisionChanged+=newVersion=>Post(()=>
        {
            if(_phone!=newVersion || !Online) return;
            QueueRefresh();
        });
        _clock.Tick+=Clock;
    }
    public async Task InitializeAsync()
    {
        if(InTest)return;
        NetworkChange.NetworkAddressChanged+=AddressChanged;
        NetworkChange.NetworkAvailabilityChanged+=AvailabilityChanged;
        _clock.Start();
        if(Pref.Resume)
        {
            if(Pref.Matches(Adapter,Profile)) await StartAsync(false);
            else
            {
                _resume=Pref.AdapterId!=null && (Adapter==null || Profile==null);
                Page=Screen.Pair;
                NetworkError=Pref.AdapterId==null?"请选择可信网卡并手动开启一次，之后可在同一网络自动监听。":
                    "未识别到上次确认的网络。请核对当前网络后手动开启监听。";
                Render();
            }
        }
    }
    private void AddressChanged(object? s,EventArgs e)=>Post(()=>_ipDirty=true);
    private void AvailabilityChanged(object? s,NetworkAvailabilityEventArgs e)=>Post(()=>_ipDirty=true);
    private void Clock(object? sender,EventArgs e)=>OnTick(Protocol.Now);
    internal void OnTick(long now)
    {
        if(Paused)return;
        if(Hub.Invitation is { } invite && now>=invite.ExpiresAt)
        {
            Hub.CancelInvitation();
            InviteExpired=true;
            Render();
        }
        if(!_changing && (_ipDirty || ++_scanTicks>=12)) RecheckNetwork();
        Tick?.Invoke();
    }
    public void RecheckNetwork(bool manual=false)
    {
        if(Paused || _changing)return;
        var changed=_ipDirty;
        _ipDirty=false;_scanTicks=0;
        var old=Adapter;
        var list=Networks;
        var previous=Profile;
        var wasBusy=PortBusy;
        ScanAdapters();
        if(Server.Network is { } bound && (!Networks.Contains(bound) ||
           (Pref.NetworkId!=null ? Pref.NetworkId!=Profile?.Id : changed || Profile!=previous)))
            _=LostNetworkAsync(bound);
        else if(_resume && !Listening && Pref.Matches(Adapter,Profile))
        {
            _resume=false;
            _=StartAsync(false);
        }
        else if(manual || !Networks.SequenceEqual(list) || previous!=Profile || old!=Adapter || wasBusy!=PortBusy) Render();
    }
    private async Task LostNetworkAsync(NetworkChoice old)
    {
        await StopAsync(false);
        if(!Paused && Adapter!=null && Adapter.Id==old.Id && Pref.Matches(Adapter,Profile))
        {
            await StartAsync(false);
            if(Listening)
            {
                Page=Screen.Pair;
                Feedback?.Invoke("电脑地址已变化，身份指纹不变。请重新生成邀请并扫码。");
            }
        }
        else
        {
            _resume=Pref.NetworkId!=null && (Adapter==null || Profile==null);
            NetworkError="原网络已断开或发生变化，监听已停止。请重新选择可信网络。";
        }
        Render();
    }
    private void Post(Action action)
    {
        if(!_closing && !_ui.HasShutdownStarted) _ui.BeginInvoke(new Action(()=>{ if(!_closing) action(); }));
    }
    public void Save()
    {
        if(InTest)return;
        try{ Pref.Save(); }
        catch(Exception) { Feedback?.Invoke("偏好设置未能保存，请检查用户目录权限。"); }
    }
    public void Render() { if(!_closing) Changed?.Invoke(); }
    public void Toast(string text)=>Feedback?.Invoke(text);
    public void ScanAdapters()
    {
        try{ Networks=NetworkChoice.Discover(); }
        catch(Exception) { Networks=[]; }
        Adapter=Networks.FirstOrDefault(n=>n==Server.Network)
            ??Networks.FirstOrDefault(n=>n==Adapter)
            ??Networks.FirstOrDefault(n=>n.Id==Pref.AdapterId && n.Address.ToString()==Pref.Address)
            ??Networks.FirstOrDefault(n=>n.Id==Pref.AdapterId)??Networks.FirstOrDefault();
        Profile=WindowsOptions.Profile(Adapter?.Id);
        PublicNetwork=Profile?.IsPublic;
        UpdateEndpoint();
    }
    public void ChooseNetwork(int index)
    {
        if(Listening || _changing || index<0 || index>=Networks.Count)return;
        Adapter=Networks[index];
        _resume=false;
        NetworkError=null;
        Profile=WindowsOptions.Profile(Adapter.Id);
        PublicNetwork=Profile?.IsPublic;
        UpdateEndpoint();
        Render();
    }
    private void UpdateEndpoint()
    {
        PortBusy=!InTest && !Listening && Adapter?.IsEndpointBusy()==true;
        if(!PortBusy && NetworkError==PortWarning)NetworkError=null;
    }
    public async Task StartAsync(bool invite)
    {
        if(Paused || _changing || Adapter==null)return;
        _resume=false;NetworkError=null;
        _changing=true;Render();
        try
        {
            var first=Adapter;
            UpdateEndpoint();
            if(PortBusy){Toast(PortWarning);return;}
            var profile=WindowsOptions.Profile(first.Id);
            if(profile!=Profile)
            {
                ScanAdapters();
                NetworkError="当前网络已更改，请核对后重新开启。";
                return;
            }
            if(!Listening) await Server.StartAsync(first);
            if(Paused || _stopping || _closing)return;
            if(profile!=WindowsOptions.Profile(first.Id) || Adapter!=first)
            {
                await Server.StopAsync();
                ScanAdapters();
                NetworkError="开启期间网络发生变化，已停止监听。请核对后重试。";
                return;
            }
            var newIp=Pref.Address!=null && Pref.Address!=first.Address.ToString();
            Pref.RememberNetwork(first,profile);
            if(Pref.Resume && profile==null)
            {
                Pref.Resume=false;
                Toast("Windows 暂时无法识别这个网络，仅本次手动监听。");
            }
            Save();
            if(invite) Generate();
            else if(newIp) {Page=Screen.Pair;Toast("电脑地址已更新，请重新扫码配对。");}
        }
        catch(Exception ex)
        {
            var cause=ex.GetBaseException();
            NetworkError=cause is System.Net.Sockets.SocketException se && se.SocketErrorCode==System.Net.Sockets.SocketError.AddressAlreadyInUse
                ?PortWarning
                :cause is System.Security.Cryptography.CryptographicException?"无法签发电脑证书，请检查系统时间和当前用户密钥。"
                :"监听启动失败，请检查网卡、端口 48631 和 Windows 防火墙。";
            Toast(NetworkError);ScanAdapters();
        }
        finally { _changing=_stopping;Render(); }
    }
    public void Generate()
    {
        if(!Listening || Paused || _stopping)return;
        if(!InTest && (Server.Network!=Adapter || WindowsOptions.Profile(Adapter?.Id)!=Profile || _ipDirty))
        {
            if(!_changing)RecheckNetwork(true);
            Toast("网络信息已更新，请确认网卡后重新生成。");
            return;
        }
        try{ Server.Invite(Pref.Name);InviteExpired=false;NetworkError=null; }
        catch(Exception){NetworkError="生成邀请失败，请检查设备库和电脑名称。";}
        Render();
    }
    public Task StopAsync(bool manual=true)
    {
        if(manual) { _resume=false;Pref.Resume=false;Save(); }
        if(_activeStop is { IsCompleted:false }) return _activeStop;
        return _activeStop=StopCoreAsync();
    }
    private async Task StopCoreAsync()
    {
        _changing=true;_stopping=true;
        _phone=null;
        ClearView();
        InviteExpired=false;
        Render();
        try { await Server.StopAsync(); }
        finally { _stopping=false;_changing=false; Render(); }
    }
    public async Task PauseAsync(bool locked,bool power=false,bool disconnected=false)
    {
        var before=Paused;
        if(power)_suspended=locked;
        else if(disconnected)_disconnected=locked;
        else _locked=locked;
        if(Paused && !before)
        {
            _resume=_resume || Listening && !_stopping;
            await StopAsync(false);
        }
        else if(!Paused && before)
        {
            if(_activeStop is { IsCompleted:false } stop)await stop;
            if(Paused)return;
            ScanAdapters();
            Render();
            if(_resume && Pref.Matches(Adapter,Profile)) await StartAsync(false);
            else if(_resume && Adapter!=null && (Profile!=null || Pref.NetworkId==null))
            { _resume=false;NetworkError="无法确认原网络，请核对后重新开启监听。";Render(); }
        }
    }
    public void Navigate(Screen page)
    {
        if(Paused || Hub.Pending!=null)return;
        if(Page==Screen.Pair && page!=Screen.Pair && Hub.Invitation!=null) Hub.CancelInvitation();
        if(page!=Screen.Pair)InviteExpired=false;
        Page=page;
        SelectedBill=null;
        Render();
        if(page is Screen.Bills or Screen.Stats && Online && Data==null && !Reading) _=LoadAsync();
    }
    public void SwitchDevice(string id)
    {
        if(!Devices.Any(d=>d.Active && d.Id==id))return;
        Pref.DeviceId=id;Save();
        Page=Screen.Bills;
        RefreshState();
    }
    public void Approve(string request,string? alias)
    {
        var id=Hub.Decide(request,alias);
        if(id!=null)
        {
            Pref.DeviceId=id;Save();
            Page=Screen.Bills;
            Toast("已批准配对，等待手机建立只读会话。");
        }
        else
        {
            Page=HasDevices?Screen.Devices:Screen.Pair;
            Toast(alias==null?"已拒绝这次配对。":"申请已失效，请重新生成邀请。");
        }
        RefreshState();
    }
    public async Task RevokeAsync(string id)
    {
        try
        {
            var ok=await Hub.RevokeAsync(id);
            RefreshState();
            Toast(ok?"已撤销授权，手机再次连接时会收到通知。":"设备已撤销。");
        }
        catch(Exception){Toast("未能确认撤销结果，请检查设备列表并重试。");}
    }
    public void ReloadDevices()
    {
        Devices=Repository.Devices();
        if(Device==null)Pref.DeviceId=Devices.FirstOrDefault(x=>x.Active)?.Id;
    }
    private void StateNotification()=>Post(RefreshState);
    private void RefreshState()
    {
        ReloadDevices();
        var current=Paused || _stopping?null:Hub.Current(Pref.DeviceId);
        bool changed=current!=_phone;
        if(changed)
        {
            ClearView();
            _phone=current;
        }
        if(Hub.Pending is { } req && !Paused)
        {
            if(_seenRequest!=req.Request)
            {
                Page=Screen.Pair;
                _seenRequest=req.Request;
                Attention?.Invoke();
            }
        }
        else _seenRequest=null;
        Render();
        if(changed && Online) _=LoadAsync();
    }
    public void SelectRange(Period period)
    {
        if(period.Days<1)return;
        Range=period;Filters=new();SelectedBill=null;
        _=LoadAsync();
    }
    public void ApplyFilter(BillFilter filter)
    {
        Filters=filter;SelectedBill=null;
        if(filter.Active && Data is {Complete:false}) _=LoadAsync(more:true,all:true);
        else Render();
    }
    public void InspectBills(BillFilter filter)
    {
        if(!Online || Data==null || Hub.Pending!=null)return;
        Page=Screen.Bills;
        ApplyFilter(filter);
    }
    private void CancelRead()
    {
        _epoch++;
        _read?.Cancel();_read?.Dispose();_read=null;
        _merge?.Cancel();_merge?.Dispose();_merge=null;
        Reading=false;Progress=0;
    }
    private void ClearView()
    {
        CancelRead();
        Data=null;ReadError=null;Filters=new();SelectedBill=null;
        Range=Period.Month(DateOnly.FromDateTime(DateTime.Today));
        Cleared?.Invoke();
    }
    private async void QueueRefresh()
    {
        CancelRead();
        Data=null;SelectedBill=null;ReadError=null;Reading=true;
        Cleared?.Invoke();
        Render();
        _merge=new();
        try{ await Task.Delay(230,_merge.Token); }
        catch (OperationCanceledException){return;}
        await LoadAsync();
    }

    public async Task LoadAsync(bool more=false,bool all=false)
    {
        if (_phone is not {Online:true} phone || Paused) return;
        CancelRead();
        var epoch=_epoch;
        _read=new();
        var token=_read.Token;
        var range=Range;
        var previous=more?Data:null;
        var version=phone.Version;
        if(!more)Data=null;
        Reading=true;ReadError=null;SelectedBill=null;
        Progress=previous?.Bills.Count??0;
        Render();
        try
        {
            var client=new ReadClient(phone);
            var progress=new Progress<int>(v=>Post(()=>{if(epoch==_epoch && Reading){Progress=v;Tick?.Invoke();}}));
            var filterActive=Filters.Active;
            var snapshot=await Task.Run(async()=>
            {
                var x=previous??await client.LoadAsync(range,token);
                if((more || filterActive || all) && !x.Complete)
                    x=await client.MoreAsync(x,all || filterActive,progress,token);
                return x;
            },token);
            if(epoch==_epoch && _phone==phone && phone.Online && version==phone.Version && !Paused)
            {
                Data=snapshot;
                if(Filters.CategoryId!=null && !snapshot.Meta.Categories.Any(c=>c.Id==Filters.CategoryId))Filters=Filters with { CategoryId=null };
                if(Filters.TagId!=null && !snapshot.Meta.Tags.Any(t=>t.Id==Filters.TagId))Filters=Filters with { TagId=null };
            }
        }
        catch(ReadFailure e) when (e.Code=="STALE") {if(epoch==_epoch && Online)QueueRefresh();}
        catch(OperationCanceledException)
        {
            if(epoch==_epoch && Online && !token.IsCancellationRequested)
            {
                if(version!=phone.Version) QueueRefresh();
                else { Data=null;ReadError="本次读取已中断，请重新读取。"; }
            }
        }
        catch(Exception ex)
        {
            if(epoch==_epoch)
            {
                ReadError=ex is ReadFailure failure?failure.Display:"读取失败，请确认手机版本和网络连接后再试。";
                Data=null;
            }
        }
        finally { if(epoch==_epoch){Reading=false;Progress=0;Render();} }
    }
    public async ValueTask DisposeAsync()
    {
        _closing=true;
        _clock.Stop();
        NetworkChange.NetworkAddressChanged-=AddressChanged;
        NetworkChange.NetworkAvailabilityChanged-=AvailabilityChanged;
        Hub.StateChanged-=StateNotification;
        ClearView();
        await Server.DisposeAsync();
        Repository.Dispose();
        Identity.Dispose();
    }
}
