using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Qinghe.Core;

public enum LinkStage
{
    Received, WaitingProof, Pending, Approved, Refused, Expired, Unknown, AwaitingQuery,
    WaitingReady, Ready, Disconnected, Revoked, TimedOut, Invalid, StorageError
}
public sealed record LinkStatus(LinkStage Stage, DateTime Time);

// No network addresses, IDs, raw frames or exceptions. The help panel reads
// only the newest attempt, so an older socket cannot overwrite its state.
internal sealed class LinkAttempt
{
    public volatile LinkStatus Latest=new(LinkStage.Received,DateTime.Now);
    public void Mark(LinkStage stage)=>Latest=new(stage,DateTime.Now);
    public void Disconnected()
    {
        if(Latest.Stage==LinkStage.Revoked)return;
        Mark(Latest.Stage==LinkStage.Pending?LinkStage.AwaitingQuery:LinkStage.Disconnected);
    }
}

public sealed class SessionHub(IdentityStore identity, DeviceRepository devices)
{
    private readonly object _sync = new();
    private readonly Dictionary<string,PhoneSession> _sessions = new();
    private readonly SemaphoreSlim _capacity = new(16);
    private TaskCompletionSource _decision = NewSignal();
    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private PendingRequest? _pending;
    private int _waitingChannels;
    private bool _awaitingQuery;
    private Invitation? _invitation;
    private volatile LinkAttempt? _latest;
    public LinkStatus? LastConnection => _latest?.Latest;
    private bool _running;
    public PendingRequest? Pending { get { lock (_sync) return _pending; } }
    public bool AwaitingQuery { get { lock (_sync) return _awaitingQuery; } }
    public Invitation? ShareableInvitation { get { lock (_sync) return _pending==null && !_awaitingQuery ? _invitation : null; } }
    public Invitation? Invitation { get { lock (_sync) return _invitation; } }
    public ILedgerSession? Current(string? deviceId)
    {
        lock (_sync) return deviceId != null && _sessions.TryGetValue(deviceId,out var s) && s.Online ? s : null;
    }
    public event Action? StateChanged;
    public event Action<ILedgerSession>? RevisionChanged;
    public event Action<string>? Notice;
    internal void NotifyState() => StateChanged?.Invoke();
    internal void NotifyRevision(ILedgerSession session) => RevisionChanged?.Invoke(session);

    internal void Started() { lock (_sync) _running = true; }
    private void ResetPending()
    {
        _decision.TrySetResult();
        _decision = NewSignal();
        _pending = null;
        _waitingChannels = 0;
        _awaitingQuery = false;
        _invitation = null;
    }
    internal Invitation CreateInvite(string label, IPAddress address)
    {
        Invitation result;
        lock (_sync)
        {
            if (!_running) throw new InvalidOperationException();
            result = devices.Invite(label,address);
            ResetPending();
            _latest = null;
            _invitation = result;
        }
        NotifyState();
        return result;
    }
    public void CancelInvitation()
    {
        lock (_sync)
        {
            devices.CancelInvites();
            ResetPending();
        }
        NotifyState();
    }
    public string? Decide(string requestId, string? approvedAlias)
    {
        Decision decision;
        lock (_sync)
        {
            if (_pending?.Request != requestId) return null;
            decision = devices.Decide(requestId,approvedAlias);
            ResetPending();
        }
        NotifyState();
        return decision.DeviceId;
    }
    public async Task<bool> RevokeAsync(string deviceId)
    {
        PhoneSession? session;
        lock (_sync)
        {
            if (!devices.Revoke(deviceId)) return false;
            _sessions.Remove(deviceId,out session);
            session?.Invalidate();
        }
        NotifyState();
        if (session != null) await session.DisconnectAsync(true);
        return true;
    }

    internal async Task StopAsync()
    {
        PhoneSession[] active;
        lock (_sync)
        {
            _running = false;
            _latest = null;
            active = _sessions.Values.ToArray();
            _sessions.Clear();
            foreach (var item in active) item.Invalidate();
            ResetPending();
            try { devices.CancelInvites(); }
            catch (Exception) { Notice?.Invoke("邀请已关闭，设备库暂时不可用。"); }
        }
        NotifyState();
        await Task.WhenAll(active.Select(x => x.DisconnectAsync(false)));
    }

    internal async Task AcceptAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest || !context.Request.IsHttps ||
            context.Features.Get<IHttpRequestFeature>()?.RawTarget != Protocol.Path ||
            context.Request.Headers.ContainsKey("Origin"))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        if (!await _capacity.WaitAsync(0))
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }
        try
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            var wire = new WireChannel(socket);
            var status = WebSocketCloseStatus.NormalClosure;
            var attempt = new LinkAttempt();
            lock(_sync)
            {
                if(!_running)return;
                _latest=attempt;
            }
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                var token = timeout.Token;
                if (await wire.ReceiveAsync(4096,token) is not { } hello) {attempt.Disconnected();return;}
                Protocol.Hello(hello,out var mode,out var client);
                var nonce = Protocol.Token(32);
                await wire.SendAsync(new { op="challenge", v=1, scope=Protocol.Scope, client, nonce },token);
                attempt.Mark(LinkStage.WaitingProof);
                if (await wire.ReceiveAsync(4096,token) is not { } response) {attempt.Disconnected();return;}
                var proof = Proof.Verify(response,mode,identity.HostPin,client,nonce);
                token.ThrowIfCancellationRequested();
                if (mode == "session") await ConnectAsync(wire,proof,attempt,context.RequestAborted);
                else await PairAsync(wire,proof,attempt,context.RequestAborted);
            }
            catch (OperationCanceledException)
            {
                if(context.RequestAborted.IsCancellationRequested || attempt.Latest.Stage is LinkStage.Ready or LinkStage.Pending or LinkStage.Revoked)
                    attempt.Disconnected();
                else attempt.Mark(LinkStage.TimedOut);
            }
            catch (WebSocketException) { attempt.Disconnected(); }
            catch (Microsoft.Data.Sqlite.SqliteException)
            {
                attempt.Mark(LinkStage.StorageError);
                status = WebSocketCloseStatus.InternalServerError;
                Notice?.Invoke("设备库暂时不可用，请稍后在手机上查询原申请。");
            }
            catch (Exception) { attempt.Mark(LinkStage.Invalid);status = WebSocketCloseStatus.PolicyViolation; }
            finally { await wire.CloseAsync(status); }
        }
        finally { _capacity.Release(); }
    }

    private async Task PairAsync(WireChannel wire, Proof proof, LinkAttempt attempt, CancellationToken token)
    {
        Decision decision;
        Task signal;
        lock (_sync)
        {
            if (!_running) return;
            decision = devices.Register(proof);
            signal = _decision.Task;
            if (decision.Pending != null)
            {
                _pending = decision.Pending;
                _waitingChannels++;
                _awaitingQuery = false;
            }
        }
        var requestId = proof.Request;
        if (decision.Pending is { } pending)
        {
            try
            {
                attempt.Mark(LinkStage.Pending);
                NotifyState();
                await wire.SendAsync(new { op="pending",requestId },token);
                var input = wire.WatchPendingAsync(token);
                var wake = Task.WhenAny(signal,input);
                while (decision.Status == "pending")
                {
                    var remaining = Math.Clamp(pending.ExpiresAt-Protocol.Now,1,120000);
                    try { await wake.WaitAsync(TimeSpan.FromMilliseconds(remaining),token); }
                    catch (TimeoutException) { }
                    if (input.IsCompleted)
                    {
                        if (await input != null) throw new InvalidDataException();
                        attempt.Disconnected();
                        return;
                    }
                    lock (_sync)
                    {
                        if (!_running) return;
                        decision = devices.Status(proof);
                        if (_decision.Task==signal && decision.Status != "pending") ResetPending();
                    }
                }
            }
            finally
            {
                // A phone may query on another channel while the first one is
                // closing. Only the last channel can dismiss its own dialog.
                lock (_sync)
                {
                    if (_decision.Task==signal && --_waitingChannels==0)
                    {
                        _pending = null;
                        _awaitingQuery = true;
                    }
                }
                NotifyState();
            }
        }
        attempt.Mark(decision.Status switch
        {
            "approved"=>LinkStage.Approved,"refused"=>LinkStage.Refused,
            "expired"=>LinkStage.Expired,_=>LinkStage.Unknown
        });
        if (decision.Status == "approved")
            await wire.SendAsync(new { op="approved", requestId, scope=Protocol.Scope, deviceId=decision.DeviceId },token);
        else await wire.SendAsync(new { op=decision.Status,requestId },token);
    }

    private async Task ConnectAsync(WireChannel wire, Proof proof, LinkAttempt attempt, CancellationToken token)
    {
        PhoneSession? session = null, old = null;
        Authorization state;
        lock (_sync)
        {
            if (!_running) return;
            state = devices.Check(proof);
            if (state == Authorization.Active)
            {
                _sessions.Remove(proof.Device,out old);
                old?.Invalidate();
                _sessions[proof.Device] = session = new(wire,proof,devices,this,attempt);
            }
        }
        if (state == Authorization.Revoked)
        {
            attempt.Mark(LinkStage.Revoked);
            await wire.SendAsync(new { op="revoked" },token);
        }
        else if (state == Authorization.Invalid) attempt.Mark(LinkStage.Invalid);
        if (session == null) return;
        try
        {
            if (old != null)
            {
                NotifyState();
                await old.DisconnectAsync(false);
            }
            await session.RunAsync(token);
            attempt.Disconnected();
        }
        finally
        {
            session.Invalidate();
            lock (_sync)
                if (_sessions.GetValueOrDefault(proof.Device) == session) _sessions.Remove(proof.Device);
            NotifyState();
        }
    }
}

/// <summary>Only the user-selected live IPv4 adapter can be bound by the desktop application.</summary>
public sealed class LanServer(IdentityStore identity, DeviceRepository devices) : IAsyncDisposable
{
    private WebApplication? _app;
    private X509Certificate2? _cert;
    private readonly SemaphoreSlim _lifecycle = new(1);
    public SessionHub Hub { get; } = new(identity,devices);
    public NetworkChoice? Network { get; private set; }
    public bool Listening => Network != null;
    public Invitation Invite(string name) => Hub.CreateInvite(name,Network?.Address ?? throw new InvalidOperationException());

    public async Task StartAsync(NetworkChoice network)
    {
        await _lifecycle.WaitAsync();
        try
        {
            if (_app != null) throw new InvalidOperationException();
            if (!NetworkChoice.Discover().Contains(network)) throw new IOException("网卡已变化，请重新选择。");
            _cert = identity.Issue(network.Address);
            _app = Build(network.Address,Protocol.Port,_cert,network.IsNeighbour,Hub);
            try
            {
                await _app.StartAsync();
                Network = network;
                Hub.Started();
            }
            catch
            {
                await _app.DisposeAsync();
                _app = null;
                _cert.Dispose();
                _cert = null;
                throw;
            }
        }
        finally { _lifecycle.Release(); }
        Hub.NotifyState();
    }

    internal static WebApplication Build(IPAddress address, int port, X509Certificate2 certificate,
        Func<IPAddress,bool> neighbour, SessionHub hub)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
            { Args=[], ContentRootPath=AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.Services.AddRoutingCore();
        builder.WebHost.UseKestrelCore().UseKestrelHttpsConfiguration().ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxConcurrentConnections = 32;
            options.Limits.MaxConcurrentUpgradedConnections = 16;
            options.Limits.MaxRequestBodySize = 0;
            options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
            options.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(15);
            options.Listen(address,port,listen =>
            {
                listen.Protocols = HttpProtocols.Http1;
                listen.UseHttps(certificate);
            });
        });
        var app = builder.Build();
        app.UseWebSockets(new WebSocketOptions
        {
            KeepAliveInterval=TimeSpan.FromSeconds(20), KeepAliveTimeout=TimeSpan.FromSeconds(12)
        });
        app.Run(async context =>
        {
            if (context.Connection.RemoteIpAddress is not { } remote || !neighbour(remote))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            await hub.AcceptAsync(context);
        });
        return app;
    }

    public async Task StopAsync()
    {
        await _lifecycle.WaitAsync();
        try
        {
            if (_app == null) return;
            Network = null;
            await Hub.StopAsync();
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _app.StopAsync(timeout.Token);
            }
            catch (OperationCanceledException) { }
            finally
            {
                await _app.DisposeAsync();
                _app = null;
                _cert?.Dispose();
                _cert = null;
            }
        }
        finally { _lifecycle.Release(); }
    }

    public async ValueTask DisposeAsync() => await StopAsync();
}
