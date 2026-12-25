using System.Buffers;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace Qinghe.Core;

public sealed class ReadFailure(string code) : Exception(code)
{
    public string Code { get; } = code;
    public string Display => Code switch
    {
        "DENIED" => "手机未授权此项读取，请检查手机端的连接权限。",
        "RANGE" => "统计区间过长，请缩短日期范围。",
        "LIMIT" => "手机返回的内容过大，请缩短日期范围。",
        "INCONSISTENT" => "账单与同一时段的统计不一致，已停止显示。请重新读取或缩短日期范围。",
        "TIMEOUT" => "手机响应超时，请保持手机在前台并重试。",
        "STALE" => "账本已更新，正在重新读取。",
        _ => "手机返回的数据格式异常，请检查手机版本后重试。"
    };
}

internal sealed class WireChannel(WebSocket socket)
{
    private readonly SemaphoreSlim _send = new(1);
    private Task<JsonElement?>? _pendingInput;
    // Once proof has been submitted a temporary channel can only be closed by
    // the phone. Continue receiving control frames while a person checks the code.
    public Task<JsonElement?> WatchPendingAsync(CancellationToken token) =>
        _pendingInput ??= ReceiveAsync(4096,token);
    public async Task SendAsync(object value, CancellationToken token, Func<bool>? permitted = null)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        if (bytes.Length > 4096) throw new InvalidDataException();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        await _send.WaitAsync(timeout.Token);
        try
        {
            timeout.Token.ThrowIfCancellationRequested();
            if (permitted != null && !permitted()) throw new OperationCanceledException();
            // Cancelling a WSS send after it starts can abort the entire socket.
            // A page change cancels the wait for that read, not a frame already on its way.
            using var writing = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            await socket.SendAsync(bytes.AsMemory(), WebSocketMessageType.Text, true, writing.Token);
        }
        finally { _send.Release(); }
    }

    public async Task CloseAsync(WebSocketCloseStatus status = WebSocketCloseStatus.NormalClosure)
    {
        using var timeout = new CancellationTokenSource(1500);
        try
        {
            await _send.WaitAsync(timeout.Token);
            try
            {
                if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                    await socket.CloseOutputAsync(status, "", timeout.Token);
            }
            finally { _send.Release(); }
            if (_pendingInput!=null) await _pendingInput.WaitAsync(timeout.Token);
        }
        catch (Exception) { socket.Abort(); }
    }

    public async Task<JsonElement?> ReceiveAsync(int limit, CancellationToken token)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(Math.Min(limit,16384));
        using var data = new MemoryStream();
        try
        {
            while (true)
            {
                var result = await socket.ReceiveAsync(buffer.AsMemory(0,Math.Min(buffer.Length,16384)),token);
                if (result.MessageType == WebSocketMessageType.Close) return null;
                if (result.MessageType != WebSocketMessageType.Text || data.Length+result.Count > limit)
                    throw new InvalidDataException();
                data.Write(buffer,0,result.Count);
                if (result.EndOfMessage) break;
            }
            // UTF-8 input only. Reject duplicate keys at any depth.
            using var doc = JsonDocument.Parse(data.GetBuffer().AsMemory(0,(int)data.Length),
                new JsonDocumentOptions { MaxDepth = 24, AllowDuplicateProperties = false });
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
            return doc.RootElement.Clone();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer,clearArray:true);
            data.GetBuffer().AsSpan(0,(int)data.Length).Clear();
        }
    }
}

public sealed record LedgerVersion(string Value, long Generation);
public interface ILedgerSession
{
    string DeviceId { get; }
    LedgerVersion? Version { get; }
    bool Online { get; }
    Task<JsonElement> ReadAsync(string method, object parameters, LedgerVersion version, CancellationToken token);
}

internal sealed class PhoneSession(WireChannel channel, Proof proof, DeviceRepository devices, SessionHub hub, LinkAttempt attempt)
    : ILedgerSession
{
    private sealed record Request(LedgerVersion Version, CancellationToken Caller, TaskCompletionSource<JsonElement> Reply);
    private readonly ConcurrentDictionary<string,Request> _requests = new();
    private readonly SemaphoreSlim _slots = new(4);
    private readonly CancellationTokenSource _closed = new();
    private long _counter;
    private volatile LedgerVersion? _version;
    public string DeviceId => proof.Device;
    public LedgerVersion? Version => _version;
    public bool Online => _version != null && !_closed.IsCancellationRequested;
    private static string ReadRevision(JsonElement obj)
    {
        var value = obj.Field("revision",256);
        return value.Length != 0 && !value.Any(char.IsControl) ? value : throw new InvalidDataException();
    }

    private void NewVersion(string revision, bool first)
    {
        var next = new LedgerVersion(revision,(_version?.Generation??0)+1);
        _version = next;
        foreach (var pair in _requests)
            if (pair.Value.Version != next) pair.Value.Reply.TrySetException(new ReadFailure("STALE"));
        if (first)
        {
            if (!devices.Seen(DeviceId)) throw new OperationCanceledException();
            attempt.Mark(LinkStage.Ready);
            hub.NotifyState();
        }
        else hub.NotifyRevision(this);
    }

    public async Task RunAsync(CancellationToken token)
    {
        using var readyTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        readyTimeout.CancelAfter(TimeSpan.FromSeconds(25));
        await channel.SendAsync(new { op="authenticated", deviceId=DeviceId, scope=Protocol.Scope },
            token, () => !_closed.IsCancellationRequested && devices.Check(proof)==Authorization.Active);
        attempt.Mark(LinkStage.WaitingReady);
        while (!_closed.IsCancellationRequested)
        {
            var message = await channel.ReceiveAsync(Online ? Protocol.MaxReceive : 4096,
                Online ? token : readyTimeout.Token);
            if (message is not { } obj || _closed.IsCancellationRequested) return;
            switch (obj.Field("op"))
            {
                case "ping":
                    await channel.SendAsync(new { op="pong", id=obj.Field("id",512) },token);
                    break;
                case "ready" when !Online:
                    NewVersion(ReadRevision(obj),true);
                    break;
                case "changed" when Online:
                    NewVersion(ReadRevision(obj),false);
                    break;
                case "result" when Online:
                    Result(obj);
                    break;
                default: throw new InvalidDataException();
            }
        }
    }

    private void Result(JsonElement obj)
    {
        var id = obj.Field("id",64);
        if (!_requests.TryGetValue(id,out var request) || request.Reply.Task.IsCompleted || request.Version != _version)
            return; // A cancelled or superseded read. It must never change the current revision.
        if(request.Caller.IsCancellationRequested)
        {
            request.Reply.TrySetCanceled(request.Caller);
            return;
        }
        string? error = obj.TryGetProperty("error",out var err) && err.ValueKind == JsonValueKind.String ? err.GetString() : null;
        if (error == "STALE")
        {
            NewVersion(ReadRevision(obj),false);
            return;
        }
        if (error != null)
        {
            request.Reply.TrySetException(new ReadFailure(error is "DENIED" or "RANGE" or "LIMIT" ? error : "INVALID"));
            return;
        }
        if (ReadRevision(obj) != request.Version.Value || !obj.TryGetProperty("data",out var payload)
            || payload.ValueKind != JsonValueKind.Object)
        {
            request.Reply.TrySetException(new ReadFailure("INVALID"));
            return;
        }
        request.Reply.TrySetResult(payload);
    }

    public async Task<JsonElement> ReadAsync(string method, object parameters, LedgerVersion version, CancellationToken token)
    {
        if (method is not ("ledger.meta" or "ledger.bills" or "ledger.stats")) throw new ReadFailure("DENIED");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token,_closed.Token);
        await _slots.WaitAsync(linked.Token);
        // Keep the slot for a sent frame until the phone acknowledges it, even if
        // the view has moved on. Rapid date switches must not fill the phone queue.
        var dispatch=DispatchAsync(method,parameters,version,token);
        try { return await dispatch.WaitAsync(linked.Token); }
        catch(OperationCanceledException) when(linked.IsCancellationRequested)
        {
            _=dispatch.ContinueWith(t=>{_=t.Exception;},CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            throw;
        }
    }

    private async Task<JsonElement> DispatchAsync(string method,object parameters,LedgerVersion version,CancellationToken caller)
    {
        string id = $"r{Interlocked.Increment(ref _counter)}";
        try
        {
            using var linked=CancellationTokenSource.CreateLinkedTokenSource(caller,_closed.Token);
            if (!Online) throw new OperationCanceledException();
            if (version != _version) throw new ReadFailure("STALE");
            var request = new Request(version,caller,new(TaskCreationOptions.RunContinuationsAsynchronously));
            _requests[id] = request;
            await channel.SendAsync(new { op="read", id, revision=version.Value, method, @params=parameters },
                linked.Token, () => Online && version == _version && devices.Check(proof)==Authorization.Active);
            return await request.Reply.Task.WaitAsync(TimeSpan.FromSeconds(22),_closed.Token);
        }
        catch (TimeoutException) { throw new ReadFailure("TIMEOUT"); }
        finally { _requests.TryRemove(id,out _); _slots.Release(); }
    }

    public void Invalidate()
    {
        _closed.Cancel();
        _version = null;
        foreach (var request in _requests.Values) request.Reply.TrySetCanceled();
    }

    public async Task DisconnectAsync(bool revoked)
    {
        if(revoked)attempt.Mark(LinkStage.Revoked);
        Invalidate();
        try
        {
            if (revoked) await channel.SendAsync(new { op="revoked" }, CancellationToken.None);
        }
        catch (Exception) { }
        await channel.CloseAsync();
    }
}
