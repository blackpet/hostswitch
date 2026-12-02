namespace HostSwitch.Core;

public sealed record ApplyResult(WriteOutcome Outcome, int LineCount, IReadOnlyList<NameClash> Duplicates, IReadOnlyList<HostLine> OutsideClashes);

/// <summary>설정 파일(정본)과 hosts 파일을 함께 다룬다. UI는 이것만 부른다.</summary>
public sealed class HostSwitchService
{
    private readonly IFileSystem _fs;
    private readonly HostsWriter _writer;

    public string HostsPath { get; }
    public string DataDir { get; }
    public string ConfigPath => Path.Combine(DataDir, "config.json");
    public string BackupDir => Path.Combine(DataDir, "backup");

    public HostSwitchService(IFileSystem fs, string hostsPath, string dataDir, Func<DateTime>? clock = null)
    {
        _fs = fs;
        HostsPath = hostsPath;
        DataDir = dataDir;
        _writer = new HostsWriter(fs, hostsPath, BackupDir, clock);
    }

    public bool ConfigExists => _fs.Exists(ConfigPath);

    public List<HostEntry> LoadEntries() =>
        ConfigExists ? HostSwitchJson.Parse(System.Text.Encoding.UTF8.GetString(_fs.ReadAllBytes(ConfigPath)), "설정 파일") : [];

    public void SaveEntries(IEnumerable<HostEntry> entries)
    {
        _fs.CreateDirectory(DataDir);
        var tmp = ConfigPath + ".tmp";
        _fs.WriteAllBytes(tmp, System.Text.Encoding.UTF8.GetBytes(HostSwitchJson.Serialize(entries)));
        _fs.Replace(tmp, ConfigPath);
    }

    public HostsDocument ReadHosts() =>
        HostsDocument.Parse(_fs.Exists(HostsPath) ? _fs.ReadAllBytes(HostsPath) : []);

    /// <summary>
    /// 목록을 검사해 hosts 구역에 쓰고, 성공했을 때만 설정 파일에 저장한다.
    /// 실패하면 hosts도 설정도 그대로이고 예외가 까닭을 알려 준다.
    /// </summary>
    public ApplyResult Apply(IReadOnlyList<HostEntry> entries)
    {
        var normalized = entries.Select(HostValidation.Normalize).ToList();
        var doc = ReadHosts();
        var lines = HostsRenderer.Render(normalized);
        var outcome = _writer.Write(doc.OriginalBytes, doc.WithBlock(lines));
        SaveEntries(normalized);
        return new ApplyResult(outcome, lines.Count,
            Conflicts.DuplicateEnabledNames(normalized),
            Conflicts.OutsideClashes(doc, normalized.Where(e => e.Enabled)));
    }

    /// <summary>hosts에서 HostSwitch 구역을 통째로 뺀다(목록은 남는다).</summary>
    public WriteOutcome RemoveBlock()
    {
        var doc = ReadHosts();
        return _writer.Write(doc.OriginalBytes, doc.WithoutBlock());
    }

    /// <summary>hosts 구역이 목록대로인지.</summary>
    public bool BlockMatches(IReadOnlyList<HostEntry> entries, HostsDocument doc) =>
        doc.State == BlockState.Present && doc.BlockLines().SequenceEqual(HostsRenderer.Render(entries));
}
