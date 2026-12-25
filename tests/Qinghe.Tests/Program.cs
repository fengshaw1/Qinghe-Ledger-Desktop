using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Qinghe.Core;
using System.Buffers.Text;
using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Qinghe.Tests;

internal static class Program
{
    private static int _checks;
    public static void Check(bool ok,string what)
    {
        if (!ok) throw new InvalidOperationException("FAIL " + what);
        _checks++;
    }
    private static async Task Until(Func<bool> test)
    {
        for(int n=0;n<100;n++){ if(test()) return; await Task.Delay(25); }
        throw new TimeoutException("Condition not met");
    }
    private static string Extract(Invitation invitation)
    {
        var raw=Encoding.UTF8.GetString(Base64Url.DecodeFromChars(invitation.Code));
        var json=JsonSerializer.Deserialize<JsonElement>(raw);
        Check(!invitation.Code.Contains('=') && invitation.Link=="qinghe://pair?code="+invitation.Code &&
            invitation.Link.Length<=2048 && !raw.Contains('\\') && !raw.Contains(": ") &&
            json.EnumerateObject().Count()==8 && json.Str("aud")=="qinghe.mobile" && json.GetProperty("v").GetInt32()==1 &&
            json.Str("hostPin")==invitation.Pin && json.Str("label")==invitation.Label && !json.GetProperty("relay").GetBoolean()
            && json.Str("direct")=="wss://192.168.23.12:48631" && Base64Url.DecodeFromChars(json.Str("inviteId")).Length==16,
            "invite encoding");
        return json.Str("inviteId");
    }
    private static async Task Answer(ClientWebSocket phone,SampleLedger sample,int times,string revision="v1")
    {
        for(int i=0;i<times;i++)
        {
            var m=await phone.Next("read");
            Check(m.Str("revision")==revision && m.Str("id").Length<=64,"versioned request");
            var data=sample.Reply(m.Str("method"),m.GetProperty("params"));
            await phone.Send(new { op="result",id=m.Str("id"),revision,data });
        }
    }
    public static async Task Main(string[] args)
    {
        Console.OutputEncoding=Encoding.UTF8;
        if (args is ["--reopen",var id] && Guid.TryParseExact(id,"N",out var reopenedId))
        {
            await ServeRecoveredAsync(reopenedId);
            return;
        }
        var run=Guid.NewGuid();
        var name="Qinghe.Test."+run.ToString("N");
        var file=Path.Combine(Path.GetTempPath(),name+".db");
        try
        {
            var ip=IPAddress.Parse("192.168.23.12");
            var network=new NetworkChoice("1","Wi-Fi",ip,IPAddress.Parse("255.255.255.0"),true);
            Check(network.IsNeighbour(IPAddress.Parse("192.168.23.20")) && !network.IsNeighbour(ip) &&
                !network.IsNeighbour(IPAddress.Parse("192.168.22.2")) && !NetworkChoice.IsPrivate(IPAddress.Loopback)
                && !NetworkChoice.IsPrivate(IPAddress.Parse("172.32.1.1")) && !NetworkChoice.IsPrivate(IPAddress.Parse("10.0.0.255"))
                && NetworkChoice.IsPrivate(IPAddress.Parse("172.31.0.1")),"local route");
            Check(Protocol.ValidLabel("青禾 (Home)_1.0") && !Protocol.ValidLabel(" 电脑") && !Protocol.ValidLabel("A:B"),"name");
            string pin;
            using (var old = new IdentityStore(name)) pin=old.HostPin;
            using var identity=new IdentityStore(name);
            using var newIpCert=identity.Issue(ip);
            Check(pin==identity.HostPin && pin==Protocol.Hash(newIpCert.PublicKey.ExportSubjectPublicKeyInfo()) &&
                newIpCert.Extensions.OfType<X509SubjectAlternativeNameExtension>().Single().EnumerateIPAddresses().Single().Equals(ip),
                "CNG persistent pin + IP SAN");
            using var key=CngKey.Open(name);
            Check(key.ExportPolicy==CngExportPolicies.None && !key.IsMachineKey,"CNG current user");
            Console.WriteLine("PASS network / CNG identity / IP certificate");
            var clock=Protocol.Now;
            using var db=new DeviceRepository(file,pin,()=>clock);
            var hub=new SessionHub(identity,db);
            using var cert=identity.Issue(IPAddress.Loopback);
            await using var app=LanServer.Build(IPAddress.Loopback,0,cert,IPAddress.IsLoopback,hub);
            await app.StartAsync();
            hub.Started();
            var address=app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            var uri=new Uri(address.Replace("https://","wss://")+"/qinghe/v1");
            await using (var collision=LanServer.Build(IPAddress.Loopback,uri.Port,cert,IPAddress.IsLoopback,hub))
            {
                try{await collision.StartAsync();throw new Exception("occupied port should fail");}
                catch(IOException ex) when(ex.GetBaseException() is System.Net.Sockets.SocketException)
                {Check(true,"busy port reported");}
            }
            Check(hub.Invitation==null,"no automatic invitation");
            using(var badDocument=JsonDocument.Parse("""{"op":"hello","v":1,"mode":"pair","scope":"ledger.write","client":"c"}"""))
            {
                try {Protocol.Hello(badDocument.RootElement,out _,out _);throw new Exception("scope");}
                catch(InvalidDataException){Check(true,"read-only scope");}
            }
            Console.WriteLine("PASS loopback port conflict / manual invitation / read-only scope");
            Invitation New() => hub.CreateInvite("青禾 (Home)_1.0",ip);
            var invite=New();
            Check(invite.ExpiresAt==clock+120000,"120 seconds");
            var first=Extract(invite);
            var second=Extract(New());
            using var phone=new TestPhone();
            using(var expired=await phone.Open(uri,pin,"pair",first)) await expired.Next("expired");
            using(var unknown=await phone.Open(uri,pin,"query")) await unknown.Next("unknown");
            using(var pending=await phone.Open(uri,pin,"pair",second))
            {
                await pending.Next("pending");
                Check(db.Devices().Count==0 && hub.Pending?.Number.Replace(" ","")==phone.Code,"manual approval");
                hub.Decide(phone.Request,null);
                await pending.Next("refused");
            }
            using(var refused=await phone.Open(uri,pin,"query")) await refused.Next("refused");
            using var timedOut=new TestPhone();
            using(var pending=await timedOut.Open(uri,pin,"pair",Extract(New())))
            {
                await pending.Next("pending");
                clock+=120001;
                Check(hub.Decide(timedOut.Request,"过期手机")==null,"expired cannot approve");
                await pending.Next("expired");
            }
            Console.WriteLine("PASS real WSS / invite rotation / manual refusal / expiry / query");
            using(var leaving=new TestPhone())
            {
                using var pair=await leaving.Open(uri,pin,"pair",Extract(New()));
                await pair.Next("pending");
                using var query=await leaving.Open(uri,pin,"query");
                await query.Next("pending");
                await pair.End();
                Check(hub.Pending?.Request==leaving.Request && !hub.AwaitingQuery,"other channel still waiting");
                await query.End();
                await Until(()=>hub.AwaitingQuery);
                Check(hub.Decide(leaving.Request,"已离线")==null && db.Devices().Count==0 &&
                    hub.ShareableInvitation==null,"no disconnected approval or reusable QR");
                using var restore=await leaving.Open(uri,pin,"query");
                await restore.Next("pending");
                Check(!hub.AwaitingQuery && hub.Pending?.Request==leaving.Request,"query resumes pending");
                New();
                await restore.Next("expired");
                Check(hub.ShareableInvitation!=null,"old channel cannot displace next invitation");
                using var retry=await leaving.Open(uri,pin,"query");
                await retry.Next("expired");
            }
            Console.WriteLine("PASS disconnected approval / live query channel / superseded request");
            using var active=new TestPhone();
            var current=Extract(New());
            using(var pair=await active.Open(uri,pin,"pair",current))
            {
                await pair.Next("pending");
                using var concurrent=new TestPhone();
                using(var request=await concurrent.Open(uri,pin,"pair",current))
                    Check((await request.Next("refused")).Str("requestId")==concurrent.Request,"second pending request");
                using var check=await active.Open(uri,pin,"query");
                await check.Next("pending");
                Check(hub.Pending?.Number.Replace(" ","")==active.Code,"approval number");
                active.Id=hub.Decide(active.Request,"我的手机")!;
                Check((await pair.Next("approved")).Str("deviceId")==active.Id &&
                    (await check.Next("approved")).Str("deviceId")==active.Id,"approval same id");
            }
            clock+=120001;
            using(var again=await active.Open(uri,pin,"query"))
                Check((await again.Next("approved")).Str("deviceId")==active.Id,"query after expiry");
            using(var duplicate=await active.Open(uri,pin,"pair",current))
                Check((await duplicate.Next("approved")).Str("deviceId")==active.Id && db.Devices().Count==1,"idempotent");
            using(var wrongKey=await phone.Open(uri,pin,"query","",active.Request))
                await wrongKey.Next("refused");
            using var other=new TestPhone();
            using(var used=await other.Open(uri,pin,"pair",current)) await used.Next("expired");
            Console.WriteLine("PASS approval / independent client signature / duplicate recovery / stored key binding");
            using(var ws=await active.Open(uri,pin,"session"))
            {
                await ws.Next("authenticated");
                Check(hub.Current(active.Id)==null,"not online until ready");
                await ws.Send(new{op="ping",id="hello-1"});
                Check((await ws.Next("pong")).Str("id")=="hello-1","pong");
                await ws.Send(new{op="ready",revision="v1"});
                await Until(()=>hub.Current(active.Id)!=null);
                var session=hub.Current(active.Id)!;
                await VerifyReadLifecycle(ws,session);
                var reads=new ReadClient(session);
                var month=Period.Month(new(2026,12,1));
                var sample=new SampleLedger();
                var load=reads.LoadAsync(month,default);
                await Answer(ws,sample,3);
                var view=await load;
                Check(sample.Reads.First()=="ledger.meta" && view.Bills.Count==30 && view.Next==30 &&
                    view.Stats.Overall.Count==63 && view.Stats.Daily.Count==31 && view.Stats.Daily[month.End].Count==0,"page 1 + stats");
                var all=reads.MoreAsync(view,true,null,default);
                await Answer(ws,sample,2);
                var full=await all;
                Check(full.Bills.Count==63 && full.Complete && full.Bills[0].PhotoCount==2 &&
                    Totals.For(full.Bills).Expense==full.Stats.Overall.Expense &&
                    full.Stats.Tags.Values.Sum(x=>x.Expense)>full.Stats.Overall.Expense &&
                    new BillFilter(Search:"<交通>").Apply(full).Count==1,"pagination / sums / tags / notes");
                var cancelled=reads.MoreAsync(view,false,null,default);
                var late=await ws.Next("read");
                await ws.Send(new{op="changed",revision="v2"});
                try { await cancelled; throw new Exception("expected stale"); }
                catch(ReadFailure ex) when(ex.Code=="STALE") { }
                await ws.Send(new {op="result",id=late.Str("id"),revision="v1",error="STALE"});
                var restart=reads.LoadAsync(month,default);
                var meta=await ws.Next("read");
                Check(meta.Str("method")=="ledger.meta" && meta.Str("revision")=="v2","revision restart");
                await ws.Send(new {op="result",id=meta.Str("id"),revision="v3",error="STALE"});
                try {await restart;throw new Exception("expected stale");}
                catch(ReadFailure ex) when(ex.Code=="STALE") { }
                sample.Empty=true;
                var empty=reads.LoadAsync(month,default);
                await Answer(ws,sample,3,"v3");
                var cleared=await empty;
                Check(cleared.Meta.Count==0 && cleared.Complete && cleared.Bills.Count==0 &&
                    cleared.Stats.Overall==default && cleared.Meta.Range==null,"empty ledger");
                await ws.End();
                await Until(()=>hub.Current(active.Id)==null);
                Check(!session.Online,"offline cleanup");
            }
            Console.WriteLine("PASS ready / ping / metadata / 63 rows / totals / empty ledger / changed / stale / offline");
            using(var ws=await active.Open(uri,pin,"session"))
            {
                await ws.Next("authenticated");
                await ws.Send(new{op="ready",revision="v4"});
                await Until(()=>hub.Current(active.Id)!=null);
                Check(await hub.RevokeAsync(active.Id),"revoke");
                await ws.Next("revoked");
            }
            using(var reconnected=await active.Open(uri,pin,"session")) await reconnected.Next("revoked");
            using(var query=await active.Open(uri,pin,"query")) await query.Next("refused");
            using var recovery=new TestPhone();
            using(var pairing=await recovery.Open(uri,pin,"pair",Extract(New())))
            {
                await pairing.Next("pending");
                recovery.Id=hub.Decide(recovery.Request,"重启测试")!;
                // Drop the reply just after the commit, before the phone saves the ID.
            }
            await hub.StopAsync();
            await app.StopAsync();
            db.Dispose();
            await CheckRestartAsync(run,pin,recovery,active);
            using (var reopened=new DeviceRepository(file,pin))
                Check(reopened.Devices().Single(d=>d.Id==active.Id) is { RevokedAt:not null,LastSeen:not null } &&
                    reopened.Devices().Single(d=>d.Id==recovery.Id) is { Active:true,LastSeen:not null },"persist decisions");
            var contents=Encoding.UTF8.GetString(File.ReadAllBytes(file));
            Check(!contents.Contains(current) && !contents.Contains("最后一笔") && !contents.Contains("午餐"),"no invite id / bills in DB");
            var wide=new Period(new(2024,1,1),new(2026,12,31));
            var large=new SampleLedger();
            var stats=await new ReadClient(large).Statistics(wide,large.Version!,default);
            Check(stats.Daily.Count==1096 && stats.Overall.Count==63 && large.Reads.Count==3,"leap year / nonoverlap");
            foreach(int days in new[]{1,30,365,366,367,732,733,1100})
            {
                var p=new Period(wide.Start,wide.Start.AddDays(days-1));
                var parts=p.Chunks().ToArray();
                Check(parts[0].Start==p.Start && parts[^1].End==p.End && parts.Sum(x=>x.Days)==days &&
                    parts.All(x=>x.Days<=366) && parts.Zip(parts.Skip(1)).All(z=>z.First.End.AddDays(1)==z.Second.Start),
                    "contiguous 366 day split");
            }
            var maxDay=new Period(DateOnly.MaxValue.AddDays(-365),DateOnly.MaxValue);
            Check(maxDay.Chunks().Single()==maxDay,"calendar upper bound");
            Check(new Totals(8_000_000_000_000_031L,700_000_000_000L,2).Balance==7_999_300_000_000_031L,"64-bit cents");
            var metaSameId=ReadClient.ParseMeta(JsonSerializer.SerializeToElement(new {
                count=2,range=new{min="2026-12-01",max="2026-12-02"},
                categories=new[]{new{id=0,kind="income",name="收入其他",historical=true},new{id=0,kind="expense",name="支出其他",historical=false}},
                tags=Array.Empty<object>()}));
            Check(metaSameId.CategoryName("0","income")=="收入其他" && metaSameId.CategoryName("0","expense")=="支出其他"
                && metaSameId.Range?.Days==2,"distinct categories sharing an ID");
            Console.WriteLine("PASS online + offline revocation / durable state / multi-year totals");
            await VerifyRowsAsync();
            if(args is ["--node-phone",var node])await VerifyNodeAsync(node,identity,ip);
            Console.WriteLine($"All {_checks} assertions passed.");
        }
        finally
        {
            IdentityStore.Delete(name);
            File.Delete(file);
        }
    }

    private static async Task VerifyNodeAsync(string node,IdentityStore identity,IPAddress simulatedAddress)
    {
        using var db=new DeviceRepository(":memory:",identity.HostPin);
        using var cert=identity.Issue(IPAddress.Loopback);
        var hub=new SessionHub(identity,db);
        await using var host=LanServer.Build(IPAddress.Loopback,0,cert,IPAddress.IsLoopback,hub);
        await host.StartAsync();
        hub.Started();
        var uri=host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        var port=new Uri(uri).Port;
        var config=new ProcessStartInfo(node)
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,
            StandardInputEncoding=new UTF8Encoding(false)
        };
        config.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory,"phone.cjs"));
        string pem=Path.GetTempFileName();
        try
        {
            // Public test certificate only. Never export the CNG private key.
            await File.WriteAllTextAsync(pem,cert.ExportCertificatePem());
            config.Environment["NODE_EXTRA_CA_CERTS"]=pem;
            config.Environment["NO_PROXY"]="localhost,127.0.0.1";
            config.Environment.Remove("NODE_TLS_REJECT_UNAUTHORIZED");
            config.Environment.Remove("NODE_USE_ENV_PROXY");
            using var child=Process.Start(config)!;
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));
            try
            {
                var link=hub.CreateInvite("青禾的电脑",simulatedAddress).Link;
                await child.StandardInput.WriteAsync(JsonSerializer.Serialize(new{port,link}));
                child.StandardInput.Close();
                var code=await child.StandardOutput.ReadLineAsync(deadline.Token);
                var pending=hub.Pending;
                Check(pending!=null && code==pending.Number.Replace(" ",""),"independent Node approval number");
                var id=hub.Decide(pending!.Request,"测试设备")!;
                await Until(()=>hub.Current(id)!=null);
                var reader=new ReadClient(hub.Current(id)!);
                var page=await reader.LoadAsync(Period.Month(new DateOnly(2026,12,1)),deadline.Token);
                Check(page.Complete && page.Bills.Single() is { Note:"中文备注 · 地铁", Cents:1234,PhotoCount:2 } &&
                    page.Stats.Overall.Expense==1234 && page.Stats.Tags["t"].Expense==1234 &&
                    page.Meta.CategoryName("1","expense")=="通勤","Node sample roundtrip");
                Check(await hub.RevokeAsync(id),"Node revocation");
            }
            finally
            {
                await hub.StopAsync();
                await host.StopAsync();
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(25));
            }
            Check(child.ExitCode==0,"Node client completed");
            Console.WriteLine("PASS Node / OpenSSL certificate and pin / DER / pair + query + session / Chinese data / revocation");
        }
        finally { File.Delete(pem); }
    }

    private sealed class EditedResponse(string method,int offset,Action<JsonObject> edit) : ILedgerSession
    {
        private readonly SampleLedger _sample=new();
        public string DeviceId=>_sample.DeviceId;
        public LedgerVersion? Version=>_sample.Version;
        public bool Online=>true;
        public async Task<JsonElement> ReadAsync(string requested,object parameters,LedgerVersion version,CancellationToken token)
        {
            var result=await _sample.ReadAsync(requested,parameters,version,token);
            if(requested!=method || requested=="ledger.bills" &&
                JsonSerializer.SerializeToElement(parameters).GetProperty("offset").GetInt32()!=offset)return result;
            var changed=JsonNode.Parse(result.GetRawText())!.AsObject();
            edit(changed);
            return JsonSerializer.SerializeToElement(changed);
        }
    }

    private static async Task VerifyRowsAsync()
    {
        var range=Period.Month(new DateOnly(2026,12,1));
        async Task Reject(string what,int offset,Action<JsonObject> change,string code="INVALID",string method="ledger.bills")
        {
            var read=new ReadClient(new EditedResponse(method,offset,change));
            try
            {
                var first=await read.LoadAsync(range,default);
                await read.MoreAsync(first,true,null,default);
                throw new Exception("accepted "+what);
            }
            catch(ReadFailure f){Check(f.Code==code,what);}
        }
        await Reject("non-advancing offset",30,j=>j["next"]=30);
        await Reject("skipped row",0,j=>j["next"]=31);
        await Reject("invalid end marker",60,j=>j["next"]=-2);
        await Reject("oversized page",0,j=>j["rows"]!.AsArray().Add(j["rows"]![0]!.DeepClone()));
        await Reject("duplicate ID in a page",0,j=>j["rows"]![1]!["id"]="bill-0");
        await Reject("duplicate ID on another page",30,j=>j["rows"]![1]!["id"]="bill-0");
        await Reject("wrong interval",30,j=>j["rows"]![1]!["day"]="2025-12-01");
        await Reject("overlap in page order",30,j=>j["rows"]![0]!["day"]="2026-12-31");
        await Reject("unordered first page",0,j=>j["rows"]![1]!["day"]="2026-12-31");
        await Reject("invalid sign",0,j=>j["rows"]![0]!["cents"]=-100);
        await Reject("early end",30,j=>j["next"]=-1,"INCONSISTENT");
        await Reject("missing final row",60,j=>j["rows"]!.AsArray().RemoveAt(2),"INCONSISTENT");
        await Reject("wrong totals",60,j=>j["rows"]![2]!["cents"]=1,"INCONSISTENT");
        await Reject("duplicate daily group",0,j=>j["daily"]!.AsArray().Add(j["daily"]![0]!.DeepClone()),"INVALID","ledger.stats");
        await Reject("metadata and count mismatch",0,j=>j["count"]=1,"INCONSISTENT","ledger.meta");
        var sample=new SampleLedger();
        var reader=new ReadClient(sample);
        var partial=await reader.LoadAsync(range,default);
        try {new BillFilter(Search:"最后一笔").Apply(partial);throw new Exception("search used incomplete pages");}
        catch(InvalidOperationException){Check(true,"unfiltered incomplete pages");}
        var single=await reader.LoadAsync(new Period(sample.Month,sample.Month),default);
        Check(single.Complete && single.Bills.Count>0 && single.Stats.Overall.Count==single.Bills.Count &&
            single.Meta.Count>single.Stats.Overall.Count,"validate only the selected interval, not the entire ledger");
        Console.WriteLine("PASS page bounds / ordering / no missing or duplicate rows / exact amounts for the selected period");
    }

    private static async Task ServeRecoveredAsync(Guid run)
    {
        string name="Qinghe.Test."+run.ToString("N");
        string file=Path.Combine(Path.GetTempPath(),name+".db");
        if(!File.Exists(file) || !CngKey.Exists(name))throw new InvalidOperationException("Missing temporary test identity");
        using var identity=new IdentityStore(name);
        using var cert=identity.Issue(IPAddress.Loopback);
        using var db=new DeviceRepository(file,identity.HostPin,()=>Protocol.Now+86400000);
        var hub=new SessionHub(identity,db);
        await using var server=LanServer.Build(IPAddress.Loopback,0,cert,IPAddress.IsLoopback,hub);
        await server.StartAsync();
        hub.Started();
        var address=server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        Console.WriteLine(new Uri(address).Port);
        await Console.In.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(25));
        await hub.StopAsync();
        await server.StopAsync();
        Check(db.Devices().Single(x=>x.Active).LastSeen!=null,"recovered session reached ready");
    }

    private static async Task CheckRestartAsync(Guid run,string pin,TestPhone approved,TestPhone revoked)
    {
        var config=new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true
        };
        if(Path.GetFileNameWithoutExtension(config.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
            config.ArgumentList.Add(typeof(Program).Assembly.Location);
        config.ArgumentList.Add("--reopen");
        config.ArgumentList.Add(run.ToString("N"));
        using var child=Process.Start(config)!;
        try
        {
            var port=await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
            var uri=new Uri($"wss://127.0.0.1:{int.Parse(port!)}/qinghe/v1");
            using(var ws=await approved.Open(uri,pin,"query"))
                Check((await ws.Next("approved")).Str("deviceId")==approved.Id,"recover lost approval after restart");
            using(var ws=await revoked.Open(uri,pin,"session")) await ws.Next("revoked");
            using(var ws=await approved.Open(uri,pin,"session"))
            {
                await ws.Next("authenticated");
                await ws.Send(new{op="ready",revision="restart"});
                await ws.Send(new{op="ping",id="after-restart"});
                await ws.Next("pong");
                await ws.End();
            }
        }
        finally
        {
            child.StandardInput.Close();
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        }
        Check(child.ExitCode==0,"temporary server restarted cleanly");
        Console.WriteLine("PASS fresh process / expired invitation / lost approval recovery / revoked and active sessions");
    }

    private static async Task VerifyReadLifecycle(ClientWebSocket ws,ILedgerSession session)
    {
        var version=session.Version!;
        foreach(var method in new[]{"ledger.write","ledger.photos","backup","sql"})
        {
            try{await session.ReadAsync(method,new{},version,default);throw new Exception("read method not denied");}
            catch(ReadFailure ex) when (ex.Code=="DENIED"){Check(true,"method allow-list");}
        }
        using var caller=new CancellationTokenSource();
        var pending=Enumerable.Range(0,4).Select(_=>session.ReadAsync("ledger.meta",new{},version,caller.Token)).ToArray();
        var queued=new List<string>();
        for(int i=0;i<4;i++)queued.Add((await ws.Next("read")).Str("id"));
        Check(queued.Distinct().Count()==4,"unique request IDs");
        caller.Cancel();
        try{await Task.WhenAll(pending);throw new Exception("view cancellation ignored");}
        catch(OperationCanceledException){Check(pending.All(x=>x.IsCanceled),"cancel reads without closing WSS");}
        var next=session.ReadAsync("ledger.meta",new{},version,default);
        await ws.Send(new{op="ping",id="barrier"});
        Check((await ws.Next("pong")).Str("id")=="barrier" && !next.IsCompleted,"four live reads maximum");
        foreach(var id in queued)
            await ws.Send(new {op="result",id,revision="old",error="STALE"});
        var current=await ws.Next("read");
        var now=current.Str("id");
        Check(!queued.Contains(now) && session.Version==version,"discard delayed cancellation results");
        await ws.Send(new{op="result",id=now,revision=version.Value,data=new{count=42}});
        Check((await next).GetProperty("count").GetInt32()==42,"next page after UI cancellation");
        foreach(string error in new[]{"DENIED","RANGE","INVALID","LIMIT"})
        {
            var task=session.ReadAsync("ledger.stats",new{},version,default);
            var message=await ws.Next("read");
            await ws.Send(new{op="result",id=message.Str("id"),revision=version.Value,error});
            try{await task;throw new Exception("expected "+error);}
            catch(ReadFailure ex){Check(ex.Code==error,"error surface");}
        }
        Console.WriteLine("PASS method whitelist / four-request limit / cancelled pages / late replies / error codes");
    }
}
