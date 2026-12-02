using System;
using System.Collections.Generic;
using System.Drawing;
using WinForms = System.Windows.Forms;

namespace HostSwitch.App;

/// <summary>작업 표시줄 알림 영역 아이콘: 묶음 켜기/끄기 · 창 열기 · 끝내기.</summary>
internal sealed class Tray : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;
    private readonly Action _open;
    private readonly Action<string> _toggleGroup;
    private readonly Action _exit;

    public Tray(Action open, Action<string> toggleGroup, Action exit)
    {
        _open = open;
        _toggleGroup = toggleGroup;
        _exit = exit;
        _icon = new WinForms.NotifyIcon
        {
            Text = "HostSwitch",
            Icon = LoadIcon(),
            Visible = true,
            ContextMenuStrip = new WinForms.ContextMenuStrip(),
        };
        _icon.DoubleClick += (_, _) => _open();
    }

    private static Icon LoadIcon()
    {
        try
        {
            var path = Environment.ProcessPath;
            if (path is not null && Icon.ExtractAssociatedIcon(path) is { } icon) return icon;
        }
        catch (Exception) { /* 기본 아이콘으로 */ }
        return SystemIcons.Application;
    }

    public void Update(IReadOnlyList<GroupRow> groups)
    {
        var menu = _icon.ContextMenuStrip!;
        menu.Items.Clear();
        menu.Items.Add(new WinForms.ToolStripMenuItem("HostSwitch 열기", null, (_, _) => _open()) { Font = new Font(menu.Font, FontStyle.Bold) });
        menu.Items.Add(new WinForms.ToolStripSeparator());
        if (groups.Count == 0) menu.Items.Add(new WinForms.ToolStripMenuItem("(묶음 없음)") { Enabled = false });
        foreach (var g in groups)
        {
            var name = g.Name;
            menu.Items.Add(new WinForms.ToolStripMenuItem(g.Label, null, (_, _) => _toggleGroup(name))
            {
                CheckState = g.IsChecked switch { true => WinForms.CheckState.Checked, false => WinForms.CheckState.Unchecked, _ => WinForms.CheckState.Indeterminate },
            });
        }
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(new WinForms.ToolStripMenuItem("끝내기", null, (_, _) => _exit()));
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
