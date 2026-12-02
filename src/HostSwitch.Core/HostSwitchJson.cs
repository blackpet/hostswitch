using System.Text.Encodings.Web;
using System.Text.Json;

namespace HostSwitch.Core;

public static class HostSwitchJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // 한글을 \uXXXX 대신 그대로
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static string Serialize(IEnumerable<HostEntry> entries) =>
        JsonSerializer.Serialize(new HostSwitchFile { Kind = HostSwitchFile.KindValue, Entries = [.. entries] }, Options);

    /// <summary>설정 · 가져오기 파일을 읽고 항목마다 검사한다. 문제가 있으면 무엇이 틀렸는지 알려 준다.</summary>
    public static List<HostEntry> Parse(string json, string source)
    {
        HostSwitchFile? file;
        try { file = JsonSerializer.Deserialize<HostSwitchFile>(json, Options); }
        catch (JsonException ex) { throw new HostSwitchException($"{source}: HostSwitch 목록 파일이 아닙니다(JSON을 읽지 못함: {ex.Message})", ex); }
        if (file is null || file.Kind != HostSwitchFile.KindValue)
            throw new HostSwitchException($"{source}: HostSwitch 목록 파일이 아닙니다(\"kind\": \"hostswitch\"가 없음).");
        if (file.Format > HostSwitchFile.CurrentFormat)
            throw new HostSwitchException($"{source}: 더 새 HostSwitch가 만든 파일입니다(형식 {file.Format}). 앱을 새 판으로 바꿔 주세요.");
        var result = new List<HostEntry>();
        for (var i = 0; i < (file.Entries ?? []).Count; i++)
        {
            var e = file.Entries![i];
            try
            {
                var n = HostValidation.Normalize(e);
                if (string.IsNullOrWhiteSpace(n.Id)) n.Id = HostEntry.NewId();
                result.Add(n);
            }
            catch (HostSwitchException ex) { throw new HostSwitchException($"{source}: {i + 1}번째 항목 — {ex.UserMessage}", ex); }
        }
        return result;
    }

    /// <summary>
    /// 가져온 항목을 목록 끝에 붙인다. 같은 내용(IP · 이름 · 묶음)이 이미 있으면 건너뛴다.
    /// 켜짐 여부는 파일 값을 따르지 않고 enable로 정한다(다른 환경에서 만든 파일일 수 있다). null이면 항목 값 그대로.
    /// </summary>
    public static (List<HostEntry> Merged, int Added, int Skipped) Merge(IReadOnlyList<HostEntry> current, IEnumerable<HostEntry> incoming, bool? enable)
    {
        var merged = current.Select(e => e.Clone()).ToList();
        int added = 0, skipped = 0;
        foreach (var e in incoming)
        {
            if (merged.Any(m => m.SameContentAs(e))) { skipped++; continue; }
            var c = e.Clone();
            c.Id = HostEntry.NewId();
            c.Enabled = enable ?? e.Enabled;
            merged.Add(c);
            added++;
        }
        return (merged, added, skipped);
    }
}
