using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace HostSwitch.App;

/// <summary>ipconfig /flushdns 와 같은 일: Windows DNS 클라이언트 캐시 비우기.</summary>
internal static class DnsCache
{
    // 관리자 권한으로 돌므로 DLL · exe는 System32에서만 찾는다(가짜 파일 끼워 넣기 방지).
    [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool DnsFlushResolverCache();

    /// <returns>실패했을 때만 까닭.</returns>
    public static string? Flush()
    {
        try
        {
            if (DnsFlushResolverCache()) return null;
        }
        catch (Exception) { /* 아래 ipconfig로 */ }
        try
        {
            using var p = Process.Start(new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "ipconfig.exe"), "/flushdns") { CreateNoWindow = true, UseShellExecute = false })!;
            if (!p.WaitForExit(10_000)) return "DNS 캐시 비우기가 10초 안에 끝나지 않았습니다.";
            return p.ExitCode == 0 ? null : $"ipconfig /flushdns 가 {p.ExitCode}로 끝났습니다.";
        }
        catch (Exception ex) { return "DNS 캐시를 비우지 못했습니다: " + ex.Message; }
    }
}
