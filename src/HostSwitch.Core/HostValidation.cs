using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace HostSwitch.Core;

public static partial class HostValidation
{
    [GeneratedRegex(@"^([0-9]{1,3})\.([0-9]{1,3})\.([0-9]{1,3})\.([0-9]{1,3})$")] // \d는 전각 숫자도 받으므로 쓰지 않는다
    private static partial Regex Ipv4();

    [GeneratedRegex(@"^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$")]
    private static partial Regex Label();

    /// <summary>IPv4는 점 네 개짜리 10진수만(0~255, 앞자리 0 금지), IPv6은 표준 표기로 바꾼다.</summary>
    public static bool TryNormalizeIp(string? input, out string normalized, out string error)
    {
        normalized = "";
        error = "";
        var s = (input ?? "").Trim();
        if (s.Length == 0) { error = "IP를 적어 주세요."; return false; }
        if (s.Contains(':'))
        {
            if (s.Contains('%')) { error = "IPv6 범위 표시(%)는 hosts 파일에 쓸 수 없습니다."; return false; }
            if (!IPAddress.TryParse(s, out var v6) || v6.AddressFamily != AddressFamily.InterNetworkV6)
            { error = $"'{s}'은(는) 올바른 IPv6 주소가 아닙니다."; return false; }
            normalized = v6.ToString();
            return true;
        }
        var m = Ipv4().Match(s);
        if (!m.Success) { error = $"'{s}'은(는) 올바른 IP가 아닙니다. 예: 192.0.2.10"; return false; }
        for (var i = 1; i <= 4; i++)
        {
            var part = m.Groups[i].Value;
            if (part.Length > 1 && part[0] == '0') { error = $"'{s}': 숫자 앞에 0을 붙이지 마세요."; return false; }
            if (int.Parse(part) > 255) { error = $"'{s}': 각 자리는 0~255입니다."; return false; }
        }
        normalized = s;
        return true;
    }

    /// <summary>호스트 이름 규칙(RFC 1123): 글자 · 숫자 · 하이픈, 마디 63자, 전체 253자. 소문자로 바꾼다.</summary>
    public static bool TryNormalizeName(string? input, out string normalized, out string error)
    {
        normalized = "";
        error = "";
        var s = (input ?? "").Trim().ToLowerInvariant();
        if (s.EndsWith('.')) s = s[..^1];
        if (s.Length == 0) { error = "이름을 적어 주세요."; return false; }
        if (s.Contains('*')) { error = $"'{s}': hosts 파일은 * 같은 와일드카드를 지원하지 않습니다. 이름을 하나씩 적어 주세요."; return false; }
        if (s.Contains("://") || s.Contains('/')) { error = $"'{s}': 주소(https://…)가 아니라 이름만 적어 주세요. 예: app.example.test"; return false; }
        if (s.Length > 253) { error = $"'{s}': 이름이 너무 깁니다(253자까지)."; return false; }
        foreach (var label in s.Split('.'))
        {
            if (label.Length == 0) { error = $"'{s}': 점(.)이 잇달아 있거나 맨 앞에 있습니다."; return false; }
            if (label.Length > 63) { error = $"'{s}': 점 사이 한 마디는 63자까지입니다."; return false; }
            if (!Label().IsMatch(label)) { error = $"'{s}': 영문 · 숫자 · 하이픈(-)만 쓸 수 있고, 하이픈으로 시작하거나 끝날 수 없습니다."; return false; }
        }
        normalized = s;
        return true;
    }

    /// <summary>빈칸 · 쉼표 · 세미콜론 · 줄바꿈으로 나눈다.</summary>
    public static List<string> SplitNames(string? text) =>
        (text ?? "").Split([' ', '\t', ',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).ToList();

    /// <summary>항목 하나를 검사하고 표준 모양으로 바꾼 복사본을 돌려준다.</summary>
    public static HostEntry Normalize(HostEntry e)
    {
        if (!TryNormalizeIp(e.Ip, out var ip, out var err)) throw new HostSwitchException(err);
        var names = new List<string>();
        foreach (var raw in e.Names.SelectMany(SplitNames))
        {
            if (!TryNormalizeName(raw, out var n, out err)) throw new HostSwitchException(err);
            if (!names.Contains(n)) names.Add(n);
        }
        if (names.Count == 0) throw new HostSwitchException($"{ip}: 이름이 하나도 없습니다.");
        var c = e.Clone();
        c.Ip = ip;
        c.Names = names;
        c.Group = (e.Group ?? "").Trim();
        c.Memo = (e.Memo ?? "").Trim();
        return c;
    }
}
