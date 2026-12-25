using System.Buffers.Text;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Qinghe.Core;

public sealed record NetworkChoice(string Id, string Name, IPAddress Address, IPAddress Mask, bool Wireless)
{
    public string Endpoint => $"{Address}:{Protocol.Port}";
    public string Label => $"{Name}   ·   {Address}";
    public bool IsEndpointBusy()
    {
        // Local TCP table only. No packets are sent to the LAN.
        try
        {
            return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(endpoint=>
                endpoint.Port==Protocol.Port && (endpoint.Address.Equals(Address) || endpoint.Address.Equals(IPAddress.Any)));
        }
        catch(NetworkInformationException){return false;}
    }
    public bool IsNeighbour(IPAddress remote)
    {
        if (remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();
        if (!IsPrivate(remote) || remote.Equals(Address)) return false;
        var local = Address.GetAddressBytes();
        var other = remote.GetAddressBytes();
        var mask = Mask.GetAddressBytes();
        return Enumerable.Range(0,4).All(i => (local[i] & mask[i]) == (other[i] & mask[i]));
    }

    public static bool IsPrivate(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = ip.GetAddressBytes();
        return b[3] is not (0 or 255) &&
            (b[0] == 10 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168);
    }

    public static IReadOnlyList<NetworkChoice> Discover()
    {
        var choices = new List<(NetworkChoice Value, bool Gateway)>();
        foreach (var network in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (network.OperationalStatus != OperationalStatus.Up ||
                network.NetworkInterfaceType is not (NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet
                    or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.FastEthernetT))
                continue;
            if (Regex.IsMatch(network.Description + " " + network.Name,
                @"\b(VPN|OpenVPN|TAP|TUN|Tailscale|ZeroTier|WireGuard|Wintun|VirtualBox|VMware|Hamachi|Hyper-V)\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) continue;
            try
            {
                var props = network.GetIPProperties();
                var gateway = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork);
                foreach (var ua in props.UnicastAddresses)
                {
                    if (ua.DuplicateAddressDetectionState != DuplicateAddressDetectionState.Preferred ||
                        !IsPrivate(ua.Address) || ua.PrefixLength is < 1 or > 30) continue;
                    choices.Add((new(network.Id, network.Name, ua.Address, ua.IPv4Mask,
                        network.NetworkInterfaceType == NetworkInterfaceType.Wireless80211), gateway));
                }
            }
            catch (NetworkInformationException) { }
        }
        return choices.OrderByDescending(x => x.Gateway).ThenByDescending(x => x.Value.Wireless)
            .Select(x => x.Value).ToList();
    }
}

public sealed class IdentityStore : IDisposable
{
    public const string DefaultKey = "Qinghe.Ledger.Windows.v1";
    private readonly ECDsaCng _key;
    public string HostPin { get; }
    public string ShortPin => Protocol.Group(HostPin, 16);

    public IdentityStore(string name = DefaultKey)
    {
        using var key = CngKey.Exists(name, CngProvider.MicrosoftSoftwareKeyStorageProvider)
            ? CngKey.Open(name, CngProvider.MicrosoftSoftwareKeyStorageProvider)
            : CngKey.Create(CngAlgorithm.ECDsaP256, name, new CngKeyCreationParameters
              {
                  Provider = CngProvider.MicrosoftSoftwareKeyStorageProvider,
                  KeyUsage = CngKeyUsages.Signing,
                  ExportPolicy = CngExportPolicies.None,
                  KeyCreationOptions = CngKeyCreationOptions.None
              });
        if (key.Algorithm != CngAlgorithm.ECDsaP256 || key.IsMachineKey || key.ExportPolicy != CngExportPolicies.None)
            throw new CryptographicException("电脑身份密钥不可用。");
        _key = new ECDsaCng(key);
        HostPin = Protocol.Hash(_key.ExportSubjectPublicKeyInfo());
    }

    public X509Certificate2 Issue(IPAddress address)
    {
        var request = new CertificateRequest("CN=Qinghe Desktop", _key, HashAlgorithmName.SHA256);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(address);
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        var now = DateTimeOffset.UtcNow;
        return request.CreateSelfSigned(now.AddMinutes(-10), now.AddDays(365));
    }

    public static void Delete(string name = DefaultKey)
    {
        if (!CngKey.Exists(name)) return;
        using var key = CngKey.Open(name);
        key.Delete();
    }

    public void Dispose() => _key.Dispose();
}

public sealed record Invitation(string Code, long ExpiresAt, string Label, string Pin, string Direct)
{
    public string Link => "qinghe://pair?code=" + Code;
    public string ShortPin => Protocol.Group(Pin,16);
    public override string ToString() => "[临时邀请]";
}

public static partial class Protocol
{
    public const string Scope = "ledger.read";
    public const string Path = "/qinghe/v1";
    public const int Port = 48631;
    public const int MaxReceive = 5 * 1024 * 1024;
    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public static string Token(int length) => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(length));
    public static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
    public static byte[] Digest(string id) => SHA256.HashData(Encoding.UTF8.GetBytes(id));
    public static string Group(string hex, int length) =>
        string.Join(" ", Enumerable.Range(0, length / 4).Select(i => hex.Substring(i * 4, 4)));

    public static string ComputerName => ValidLabel(Environment.MachineName) ? Environment.MachineName : "我的电脑";
    public static bool ValidLabel(string value) =>
        value.Length is >= 1 and <= 48 && value == value.Trim() && LabelPattern().IsMatch(value);
    [GeneratedRegex(@"\A[A-Za-z0-9\u3400-\u4dbf\u4e00-\u9fff ._()\-]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex LabelPattern();
    [GeneratedRegex(@"\A[A-Za-z0-9_-]{1,96}\z", RegexOptions.CultureInvariant)]
    internal static partial Regex IdPattern();

    internal static Invitation MakeInvite(string label, IPAddress ip, string pin, string id, long end)
    {
        if (!ValidLabel(label) || !NetworkChoice.IsPrivate(ip) || pin.Length != 64 ||
            pin.Any(c => !(c is >= 'A' and <= 'F' or >= '0' and <= '9'))) throw new ArgumentException();
        Decode(id,16);
        var direct = $"wss://{ip}:{Port}";
        // All variable fields are allow-listed. v1 forbids even JSON Unicode or slash escaping.
        var json = $$"""{"v":1,"aud":"qinghe.mobile","inviteId":"{{id}}","expiresAt":{{end}},"label":"{{label}}","hostPin":"{{pin}}","direct":"{{direct}}","relay":false}""";
        return new(Base64Url.EncodeToString(Encoding.UTF8.GetBytes(json)), end, label, pin, direct);
    }

    internal static byte[] Decode(string value, int length = 0)
    {
        if (value.Length is 0 or > 256 || value.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
            throw new InvalidDataException();
        var bytes = Base64Url.DecodeFromChars(value);
        if ((length != 0 && bytes.Length != length) || Base64Url.EncodeToString(bytes) != value)
            throw new InvalidDataException();
        return bytes;
    }

    internal static string Field(this JsonElement obj, string name, int max = 256)
    {
        if (!obj.TryGetProperty(name, out var item) || item.ValueKind != JsonValueKind.String)
            throw new InvalidDataException();
        var value = item.GetString()!;
        return value.Length <= max ? value : throw new InvalidDataException();
    }

    internal static void CheckFields(this JsonElement obj, params string[] allowed)
    {
        if (obj.ValueKind != JsonValueKind.Object ||
            obj.EnumerateObject().Any(x => !allowed.Contains(x.Name, StringComparer.Ordinal)))
            throw new InvalidDataException();
    }

    internal static void Hello(JsonElement hello, out string mode, out string client)
    {
        hello.CheckFields("op","v","mode","scope","client");
        mode = hello.Field("mode");
        client = hello.Field("client");
        if (hello.Field("op") != "hello" || hello.GetProperty("v").GetInt32() != 1 ||
            hello.Field("scope") != Scope || mode is not ("pair" or "query" or "session"))
            throw new InvalidDataException();
        Decode(client,32);
    }
}

internal sealed record Proof(string Mode, string Request, string Invite, string Device, byte[] PublicKey)
{
    public string Number => Protocol.Group(Protocol.Hash(
        Encoding.UTF8.GetBytes(Request + "\n" + Base64Url.EncodeToString(PublicKey))),8);
    public string ShortPin => Protocol.Group(Protocol.Hash(PublicKey),16);

    public static Proof Verify(JsonElement json, string mode, string pin, string client, string nonce)
    {
        json.CheckFields("op","mode","scope","client","nonce","requestId","inviteId","deviceId","publicKey","signature","v");
        if (json.Field("op") != "proof" || json.Field("mode") != mode ||
            json.Field("client") != client || json.Field("nonce") != nonce || json.Field("scope") != Protocol.Scope ||
            json.TryGetProperty("v",out var version) && version.GetInt32() != 1) throw new InvalidDataException();
        var request = json.Field("requestId");
        var invite = json.Field("inviteId");
        var device = json.Field("deviceId");
        switch (mode)
        {
            case "pair" when device == "":
                Protocol.Decode(request,16);
                Protocol.Decode(invite,16);
                break;
            case "query" when device == "" && invite == "":
                Protocol.Decode(request,16);
                break;
            case "session" when request == "" && invite == "" && Protocol.IdPattern().IsMatch(device):
                break;
            default: throw new InvalidDataException();
        }
        var encoded = json.Field("publicKey");
        var key = Protocol.Decode(encoded,91);
        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(key, out int size);
        if (size != key.Length || verifier.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7" ||
            !key.AsSpan().SequenceEqual(verifier.ExportSubjectPublicKeyInfo()))
            throw new InvalidDataException();
        var message = string.Join('\n', "qinghe-ledger-v1", mode, pin, client, nonce, request,
            invite, device, Protocol.Scope, encoded);
        if (!verifier.VerifyData(Encoding.UTF8.GetBytes(message), Protocol.Decode(json.Field("signature")),
            HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
            throw new InvalidDataException();
        return new(mode, request, invite, device, key);
    }
}
