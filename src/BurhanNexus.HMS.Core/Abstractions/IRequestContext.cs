namespace BurhanNexus.HMS.Core.Abstractions;

/// <summary>Information about the person and computer performing the current operation.</summary>
public interface IRequestContext
{
    int? UserId { get; }
    string? Username { get; }
    string? IpAddress { get; }
    string? Workstation { get; }
    string? UserAgent { get; }
    /// <summary>Update 20: true when the request comes from the hospital's own network (loopback / private LAN address).</summary>
    bool IsLocalNetwork => true;
}

/// <summary>Update 20: the HMS is LAN-only – doctor accounts may only be used from computers on the hospital network.</summary>
public static class LocalNetwork
{
    public static bool IsLocal(System.Net.IPAddress? a)
    {
        if (a is null) return true; // in-process / test host: no remote address at all
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        if (System.Net.IPAddress.IsLoopback(a)) return true;
        if (a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
            return a.IsIPv6LinkLocal || a.IsIPv6SiteLocal || a.IsIPv6UniqueLocal;
        var b = a.GetAddressBytes();
        return b[0] == 10 || b[0] == 127 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }

    public static bool IsLocal(string? address) =>
        string.IsNullOrWhiteSpace(address) || (System.Net.IPAddress.TryParse(address, out var a) && IsLocal(a));
}

public sealed class SystemRequestContext : IRequestContext
{
    public int? UserId => null;
    public string? Username => "SYSTEM";
    public string? IpAddress => null;
    public string? Workstation => Environment.MachineName;
    public string? UserAgent => null;
}
