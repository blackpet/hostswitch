using System.Net;
using System.Net.Sockets;

namespace HostSwitch.Core;

public sealed record NameResult(string Name, IReadOnlyList<string> Addresses, string? Error)
{
    public bool Matches(string ip) => Addresses.Contains(ip);
}

/// <summary>이름이 지금 실제로 어느 IP로 풀리는지(운영체제의 이름 풀기 그대로 — hosts 포함).</summary>
public static class NameCheck
{
    public static async Task<NameResult> ResolveAsync(string name, CancellationToken ct = default)
    {
        try
        {
            var addrs = await Dns.GetHostAddressesAsync(name, ct).ConfigureAwait(false);
            return new NameResult(name, addrs.Select(a => a.ToString()).Distinct().ToList(), null);
        }
        catch (SocketException ex)
        {
            return new NameResult(name, [], ex.SocketErrorCode == SocketError.HostNotFound ? "찾을 수 없는 이름" : ex.Message);
        }
    }
}
