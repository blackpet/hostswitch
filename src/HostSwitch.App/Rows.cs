using System.ComponentModel;
using HostSwitch.Core;

namespace HostSwitch.App;

public enum CheckKind { None, Ok, Bad, Info }

/// <summary>목록 칸 하나(앱 항목 또는 hosts 원래 줄). 구조가 같으면 같은 객체를 고쳐 써서 스위치 움직임이 끊기지 않게 한다.</summary>
public sealed class RowVm : INotifyPropertyChanged
{
    public required string Key { get; init; }
    public required GroupInfo Group { get; init; }
    public HostEntry? Entry { get; private set; }
    public HostLine? Line { get; private set; }

    public bool IsApp => Entry is not null;
    public bool IsOriginal => Line is not null;
    public bool CanToggle => IsApp;
    public bool Enabled { get; private set; }
    public string Ip { get; private set; } = "";
    public string NamesText { get; private set; } = "";
    public string Memo { get; private set; } = "";
    public string? Tip { get; private set; }
    public string Check { get; private set; } = "";
    public string CheckTip { get; private set; } = "";
    public CheckKind CheckKind { get; private set; }

    public static RowVm ForEntry(HostEntry e, GroupInfo g) => new RowVm { Key = e.Id, Group = g }.Fill(e, null);
    public static RowVm ForLine(HostLine l, GroupInfo g) => new RowVm { Key = $"orig:{l.LineNumber}:{l.Raw}", Group = g }.Fill(null, l);

    private RowVm Fill(HostEntry? e, HostLine? l)
    {
        Entry = e;
        Line = l;
        Enabled = e?.Enabled ?? true;
        Ip = e?.Ip ?? l!.Ip;
        NamesText = string.Join("  ", e?.Names ?? l!.Names);
        Memo = e?.Memo ?? $"{l!.LineNumber}번째 줄";
        Tip = l is null ? null : $"hosts 파일 {l.LineNumber}번째 줄 — HostSwitch가 바꾸지 않는 원래 줄입니다.\n{l.Raw}";
        return this;
    }

    public void SetCheck(string text, string tip, CheckKind kind) => (Check, CheckTip, CheckKind) = (text, tip, kind);

    /// <summary>같은 자리의 새 값으로 고친다.</summary>
    public void UpdateFrom(RowVm other)
    {
        Fill(other.Entry, other.Line);
        SetCheck(other.Check, other.CheckTip, other.CheckKind);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>묶음 머리. 펼침 상태가 다시 그려도 남도록 묶음마다 하나를 계속 쓴다.</summary>
public sealed class GroupInfo(string name, bool isOriginal) : INotifyPropertyChanged
{
    public string Name { get; } = name;
    public bool IsOriginal { get; } = isOriginal;
    public bool CanToggle => !IsOriginal;
    public string Title => IsOriginal ? "hosts 원래 줄" : Name.Length == 0 ? "묶음 없음" : Name;
    public int On { get; private set; }
    public int Total { get; private set; }
    public bool? IsChecked => On == 0 ? false : On == Total ? true : null;
    public string Summary => IsOriginal ? $"{Total}개 · HostSwitch가 바꾸지 않음" : $"{Total}개 중 {On}개 켜짐";

    private bool _expanded = !isOriginal; // 원래 줄은 접어 둔다
    public bool IsExpanded
    {
        get => _expanded;
        set { _expanded = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded))); }
    }

    public void Update(int on, int total)
    {
        (On, Total) = (on, total);
        // 같은 값이어도 알린다: 스위치를 눌렀는데 반영에 실패하면 눌린 모양을 되돌려야 한다.
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Summary)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>트레이 메뉴용 묶음 요약.</summary>
public sealed record GroupRow(string Name, int On, int Total)
{
    public bool? IsChecked => On == 0 ? false : On == Total ? true : null;
    public string Label => $"{(Name.Length == 0 ? "묶음 없음" : Name)}  ({On}/{Total})";
}
