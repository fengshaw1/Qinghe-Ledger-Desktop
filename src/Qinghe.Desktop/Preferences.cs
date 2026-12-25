using System.Text.Json;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Qinghe.Core;

namespace Qinghe.Desktop;

internal sealed class Preferences
{
    internal static readonly string Folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Qinghe","Desktop");
    internal static readonly string FileName=Path.Combine(Folder,"preferences.json");
    public string Name { get; set; }=Protocol.ComputerName;
    public string? AdapterId { get; set; }
    public string? NetworkId { get; set; }
    public string? DeviceId { get; set; }
    public string? Address { get; set; }
    public bool Dark { get; set; }
    public bool Hidden { get; set; }
    public bool Resume { get; set; }
    public bool ScreenPrivacy { get; set; }=true;

    public bool Matches(NetworkChoice? adapter,NetworkProfile? profile) =>
        adapter!=null && adapter.Id==AdapterId && profile!=null && profile.Id==NetworkId;

    public void RememberNetwork(NetworkChoice adapter,NetworkProfile? profile)
    {
        AdapterId=adapter.Id;Address=adapter.Address.ToString();
        NetworkId=profile?.Id;
    }

    public static Preferences Load()
    {
        try
        {
            if (File.Exists(FileName) && new FileInfo(FileName).Length<8192)
            {
                var prefs=JsonSerializer.Deserialize<Preferences>(File.ReadAllBytes(FileName));
                if (prefs!=null && Protocol.ValidLabel(prefs.Name)) return prefs;
            }
        }
        catch (Exception) { }
        return new();
    }
    public void Save()
    {
        Directory.CreateDirectory(Folder);
        var tmp=FileName+".tmp";
        File.WriteAllBytes(tmp,JsonSerializer.SerializeToUtf8Bytes(this));
        File.Move(tmp,FileName,true);
    }
}

internal sealed record NetworkProfile(string Id, bool IsPublic);

internal static class WindowsOptions
{
    internal const string Rule="Qinghe Ledger Desktop (TCP 48631)";
    private const string Run=@"Software\Microsoft\Windows\CurrentVersion\Run";
    public static bool AutoStart
    {
        get
        {
            using var reg=Registry.CurrentUser.OpenSubKey(Run);
            return reg?.GetValue("Qinghe.Desktop") is string;
        }
    }
    public static void SetStart(bool enabled)
    {
        using var reg=Registry.CurrentUser.CreateSubKey(Run,true);
        if(enabled) reg.SetValue("Qinghe.Desktop","\""+Environment.ProcessPath+"\" --startup");
        else reg.DeleteValue("Qinghe.Desktop",false);
    }
    public static void RemoveOwnStartup()
    {
        using var reg=Registry.CurrentUser.OpenSubKey(Run,true);
        if(string.Equals(reg?.GetValue("Qinghe.Desktop") as string,"\""+Environment.ProcessPath+"\" --startup",
            StringComparison.OrdinalIgnoreCase))reg!.DeleteValue("Qinghe.Desktop",false);
    }
    public static bool? FirewallPresent(string path)
    {
        try
        {
            dynamic policy=Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2",true)!)!;
            foreach(dynamic rule in policy.Rules)
            {
                if(string.Equals((string)rule.Name,Rule,StringComparison.OrdinalIgnoreCase)
                    && string.Equals((string?)rule.ApplicationName,path,StringComparison.OrdinalIgnoreCase)
                    && (int)rule.Direction==1 && (int)rule.Protocol==6 && (string)rule.LocalPorts=="48631"
                    && (int)rule.Profiles==2) return true;
            }
            return false;
        }
        catch(Exception){return null;}
    }
    public static async Task<bool> Firewall(bool enable)
    {
        if(Environment.ProcessPath is not { } path || path.EndsWith("dotnet.exe",StringComparison.OrdinalIgnoreCase)) return false;
        var exists=await Task.Run(()=>FirewallPresent(path));
        if(exists==enable)return true;
        var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"netsh.exe"))
        {
            UseShellExecute=true,Verb="runas",WindowStyle=ProcessWindowStyle.Hidden,
            Arguments="advfirewall firewall "+(enable?"add":"delete")+" rule name=\""+Rule+"\" program=\""+path+"\""+
                " dir=in protocol=TCP localport=48631 profile=private"+
                (enable?" action=allow remoteip=LocalSubnet enable=yes":"")
        };
        using var process=Process.Start(start);
        if(process==null) return false;
        await process.WaitForExitAsync();
        return process.ExitCode==0;
    }
    public static NetworkProfile? Profile(string? id)
    {
        if (!Guid.TryParse(id,out var adapter)) return null;
        // A Wi-Fi adapter keeps the same ID when joining a different network.
        // Use the Windows network profile GUID as well, without storing the SSID.
        try
        {
            var type=Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"))!;
            dynamic manager=Activator.CreateInstance(type)!;
            foreach(object obj in manager.GetNetworkConnections())
            {
                var connection=(INetworkConnection)obj;
                if(!connection.IsConnected() || connection.GetAdapterId()!=adapter)continue;
                var network=connection.GetNetwork();
                var guid=((INetwork)network).GetNetworkId();
                if(guid!=Guid.Empty) return new(guid.ToString("N"),(int)((dynamic)network).GetCategory()==0);
            }
        }
        catch(Exception) { }
        return null;
    }
    [ComImport,Guid("DCB00002-570F-4A9B-8D69-199FDBA5723B"),InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetwork
    {
        [return:MarshalAs(UnmanagedType.BStr)] string GetName();
        void SetName([MarshalAs(UnmanagedType.BStr)] string name);
        [return:MarshalAs(UnmanagedType.BStr)] string GetDescription();
        void SetDescription([MarshalAs(UnmanagedType.BStr)] string description);
        Guid GetNetworkId();
    }
    [ComImport,Guid("DCB00005-570F-4A9B-8D69-199FDBA5723B"),InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetworkConnection
    {
        [return: MarshalAs(UnmanagedType.Interface)] object GetNetwork();
        [return: MarshalAs(UnmanagedType.VariantBool)] bool IsConnectedToInternet();
        [return: MarshalAs(UnmanagedType.VariantBool)] bool IsConnected();
        int GetConnectivity();
        Guid GetConnectionId();
        Guid GetAdapterId();
    }
}
