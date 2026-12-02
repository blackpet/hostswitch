namespace HostSwitch.Core;

public static class HostsRenderer
{
    /// <summary>켜진 항목만, 목록 순서대로, 이름 하나에 한 줄. 꺼진 항목은 아예 쓰지 않는다.</summary>
    public static List<string> Render(IEnumerable<HostEntry> entries) =>
        entries.Where(e => e.Enabled)
            .SelectMany(e => e.Names.Select(n => $"{e.Ip}\t{n}"))
            .ToList();
}

public sealed record NameClash(string Name, IReadOnlyList<string> Where);

public static class Conflicts
{
    /// <summary>켜진 두 항목 이상에 같은 이름이 있는 경우.</summary>
    public static List<NameClash> DuplicateEnabledNames(IEnumerable<HostEntry> entries) =>
        entries.Where(e => e.Enabled)
            .SelectMany(e => e.Names.Distinct().Select(n => (Name: n, Where: Describe(e))))
            .GroupBy(x => x.Name)
            .Where(g => g.Count() > 1)
            .Select(g => new NameClash(g.Key, g.Select(x => x.Where).ToList()))
            .ToList();

    /// <summary>앱 목록에 있는 이름이 구역 밖 줄에도 있는 경우(앱의 켜기 · 끄기가 먹지 않을 수 있다).</summary>
    public static List<HostLine> OutsideClashes(HostsDocument doc, IEnumerable<HostEntry> entries)
    {
        var names = entries.SelectMany(e => e.Names).ToHashSet();
        return doc.OutsideHostLines().Where(l => l.Names.Any(names.Contains)).ToList();
    }

    /// <summary>처음 실행 때 앱으로 가져오자고 제안할 구역 밖 줄(localhost 같은 기본 줄은 뺀다).</summary>
    public static List<HostEntry> ImportCandidates(HostsDocument doc)
    {
        var result = new List<HostEntry>();
        foreach (var line in doc.OutsideHostLines())
        {
            if (line.Names.All(n => n is "localhost" or "localhost.localdomain" or "ip6-localhost" or "ip6-loopback")) continue;
            if (!HostValidation.TryNormalizeIp(line.Ip, out var ip, out _)) continue;
            var names = line.Names.Select(n => HostValidation.TryNormalizeName(n, out var v, out _) ? v : null)
                .OfType<string>().Distinct().ToList();
            if (names.Count == 0) continue;
            result.Add(new HostEntry { Ip = ip, Names = names, Group = "가져온 항목", Memo = $"hosts {line.LineNumber}번째 줄에서", Enabled = false });
        }
        return result;
    }

    private static string Describe(HostEntry e) =>
        $"{e.Ip}{(string.IsNullOrEmpty(e.Group) ? "" : $" ({e.Group})")}";
}
