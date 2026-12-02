using System.Collections.Generic;
using System.Windows;
using HostSwitch.Core;

namespace HostSwitch.App;

public partial class EntryDialog : Window
{
    private readonly HostEntry _source;
    public HostEntry? Result { get; private set; }

    public EntryDialog(HostEntry? existing, IEnumerable<string> groups, string? defaultGroup)
    {
        InitializeComponent();
        _source = existing?.Clone() ?? new HostEntry { Enabled = true, Group = defaultGroup ?? "" };
        Title = existing is null ? "줄 추가" : "줄 고치기";
        Heading.Text = Title;
        IpBox.Text = _source.Ip;
        NamesBox.Text = string.Join(" ", _source.Names);
        GroupBox.ItemsSource = groups;
        GroupBox.Text = _source.Group;
        MemoBox.Text = _source.Memo;
        EnabledBox.IsChecked = _source.Enabled;
        Loaded += (_, _) => IpBox.Focus();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var draft = _source.Clone();
        draft.Ip = IpBox.Text;
        draft.Names = HostValidation.SplitNames(NamesBox.Text);
        draft.Group = GroupBox.Text;
        draft.Memo = MemoBox.Text;
        draft.Enabled = EnabledBox.IsChecked == true;
        try
        {
            Result = HostValidation.Normalize(draft);
            DialogResult = true;
        }
        catch (HostSwitchException ex)
        {
            ErrorText.Text = ex.UserMessage;
            ErrorBox.Visibility = Visibility.Visible;
        }
    }
}
