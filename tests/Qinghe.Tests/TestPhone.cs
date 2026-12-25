using System.Buffers.Text;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace Qinghe.Tests;

// Independent phone-side v1 implementation. All connections use an ephemeral local listener.
internal sealed class TestPhone(IPAddress? expectedHost=null) : IDisposable
{
    private readonly ECDsa _signer=ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public string PublicKey => Base64Url.EncodeToString(_signer.ExportSubjectPublicKeyInfo());
    public string Request { get; } = Random(16);
    public string Id = "";
    public string Code => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Request+"\n"+PublicKey)))[..8];
    private static string Random(int n)=>Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(n));
    public async Task<ClientWebSocket> Open(Uri endpoint, string hostPin, string mode, string invite="",string? request=null)
    {
        if(endpoint.Scheme!="wss" || endpoint.Host!="127.0.0.1" || endpoint.AbsolutePath!="/qinghe/v1")
            throw new InvalidOperationException("Test connections must stay on the loopback listener.");
        var ws=new ClientWebSocket();
        ws.Options.Proxy=null;
        ws.Options.RemoteCertificateValidationCallback=(_,cert,_,_)=>{
            if(cert is not X509Certificate2 x || x.NotAfter<DateTime.Now || x.NotBefore>DateTime.Now) return false;
            var san=x.Extensions.OfType<X509SubjectAlternativeNameExtension>().Single();
            return san.EnumerateIPAddresses().Contains(expectedHost??IPAddress.Loopback) &&
                Convert.ToHexString(SHA256.HashData(x.PublicKey.ExportSubjectPublicKeyInfo())) == hostPin;
        };
        using var timeout=new CancellationTokenSource(7000);
        try { await ws.ConnectAsync(endpoint,timeout.Token); }
        catch { ws.Dispose();throw; }
        var client=Random(32);
        const string scope="ledger.read";
        await ws.Send(new { op="hello",v=1,mode,client,scope });
        var challenge=await ws.Next("challenge");
        Program.Check(challenge.Str("client")==client && challenge.Str("scope")==scope
            && challenge.GetProperty("v").GetInt32()==1,"challenge");
        var nonce=challenge.Str("nonce");
        Program.Check(Base64Url.DecodeFromChars(nonce).Length==32,"challenge length");
        var deviceId=mode=="session"?Id:"";
        var requestId=mode=="session"?"":request??Request;
        var publicKey=PublicKey;
        var raw=$"qinghe-ledger-v1\n{mode}\n{hostPin}\n{client}\n{nonce}\n{requestId}\n{invite}\n{deviceId}\nledger.read\n{publicKey}";
        var signature=Base64Url.EncodeToString(_signer.SignData(Encoding.UTF8.GetBytes(raw),
            HashAlgorithmName.SHA256,DSASignatureFormat.Rfc3279DerSequence));
        await ws.Send(new {op="proof",mode,scope,client,nonce,requestId,inviteId=invite,deviceId,publicKey,signature});
        return ws;
    }
    public void Dispose()=>_signer.Dispose();
}

internal static class PhoneWire
{
    public static string Str(this JsonElement j,string name)=>j.GetProperty(name).GetString()!;
    public static async Task Send(this ClientWebSocket ws,object msg)
    {
        var buffer=JsonSerializer.SerializeToUtf8Bytes(msg);
        await ws.SendAsync(buffer.AsMemory(),WebSocketMessageType.Text,true,new CancellationTokenSource(5000).Token);
    }
    public static async Task<JsonElement> Next(this ClientWebSocket ws,string op)
    {
        var buffer=new byte[8192];
        var r=await ws.ReceiveAsync(buffer.AsMemory(),new CancellationTokenSource(8000).Token);
        if(r.MessageType!=WebSocketMessageType.Text || !r.EndOfMessage || r.Count>4096)
            throw new Exception("Expected "+op+", received "+r.MessageType+" "+ws.CloseStatus);
        var json=JsonSerializer.Deserialize<JsonElement>(buffer.AsSpan(0,r.Count));
        Program.Check(json.Str("op")==op,"wanted "+op+" received "+json.Str("op"));
        return json;
    }
    public static async Task End(this ClientWebSocket ws)
    {
        using var cts=new CancellationTokenSource(5000);
        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure,"",cts.Token);
    }
}
