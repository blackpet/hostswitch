using System.ComponentModel;
using HostSwitch.Core;

namespace HostSwitch.App;

/// <summary>표의 한 줄. 화면은 늘 적용에 성공한 목록에서 새로 만든다.</summary>
public sealed class EntryRow(HostEntry entry, string check, string checkTip) : INotifyPropertyChanged
{
    public HostEntry Entry { get; } = entry;
    public string Id => Entry.Id;
    public bool Enabled => Entry.Enabled;
    public string Ip => Entry.Ip;
    public string NamesText => string.Join(" ", Entry.Names);
    public string Group => Entry.Group;
    public string Memo => Entry.Memo;

    private string _check = check;
    public string Check { get => _check; set { _check = value; Changed(nameof(Check)); } }
    private string _checkTip = checkTip;
    public string CheckTip { get => _checkTip; set { _checkTip = value; Changed(nameof(CheckTip)); } }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>묶음 한 칸. IsChecked: 모두 켜짐 true, 모두 꺼짐 false, 섞임 null.</summary>
public sealed record GroupRow(string Name, int On, int Total)
{
    public bool? IsChecked => On == 0 ? false : On == Total ? true : null;
    public string Label => $"{Name}  ({On}/{Total})";
}
