namespace HostSwitch.Core;

/// <summary>hosts 한 줄 묶음: IP 하나에 이름 여럿. 앱 설정 파일이 정본이다.</summary>
public sealed class HostEntry
{
    public string Id { get; set; } = NewId();
    public bool Enabled { get; set; }
    public string Ip { get; set; } = "";
    public List<string> Names { get; set; } = [];
    public string Group { get; set; } = "";
    public string Memo { get; set; } = "";

    public static string NewId() => Guid.NewGuid().ToString("n");

    public HostEntry Clone() => new()
    {
        Id = Id, Enabled = Enabled, Ip = Ip, Names = [.. Names], Group = Group, Memo = Memo,
    };

    /// <summary>같은 IP · 같은 이름들 · 같은 묶음이면 같은 항목으로 본다(가져오기 중복 판정).</summary>
    public bool SameContentAs(HostEntry other) =>
        Ip == other.Ip
        && string.Equals(Group, other.Group, StringComparison.Ordinal)
        && Names.Order(StringComparer.Ordinal).SequenceEqual(other.Names.Order(StringComparer.Ordinal));
}

/// <summary>설정 파일과 내보내기 파일이 함께 쓰는 모양.</summary>
public sealed class HostSwitchFile
{
    public const string KindValue = "hostswitch";
    public const int CurrentFormat = 1;

    /// <summary>파일에 없으면 null — 다른 JSON을 목록 파일로 잘못 읽지 않게.</summary>
    public string? Kind { get; set; }
    public int Format { get; set; } = CurrentFormat;
    public List<HostEntry> Entries { get; set; } = [];
}
