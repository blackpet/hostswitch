namespace HostSwitch.Core;

public sealed record ApplyResult(WriteOutcome Outcome, IReadOnlyList<HostEntry> Entries, int LineCount, IReadOnlyList<NameClash> Duplicates, IReadOnlyList<HostLine> OutsideClashes);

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

    /// <exception cref="ConfigUnreadableException">파일을 열 수 없을 때(잠김 · 권한). 내용이 틀렸으면 HostSwitchException.</exception>
    public List<HostEntry> LoadEntries()
    {
        if (!ConfigExists) return [];
        byte[] bytes;
        try { bytes = _fs.ReadAllBytes(ConfigPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ConfigUnreadableException($"설정 파일({ConfigPath})을 열지 못했습니다: {ex.Message}\n다른 프로그램(OneDrive · 백신 등)이 잡고 있지 않은지 확인한 뒤 다시 실행하세요.", ex);
        }
        return HostSwitchJson.Parse(System.Text.Encoding.UTF8.GetString(bytes), "설정 파일");
    }

    public void SaveEntries(IEnumerable<HostEntry> entries)
    {
        EnsureSafeDataDir();
        _fs.CreateDirectory(DataDir);
        var tmp = ConfigPath + ".tmp";
        SafePaths.Ensure(_fs, tmp);
        _fs.WriteAllBytes(tmp, System.Text.Encoding.UTF8.GetBytes(HostSwitchJson.Serialize(entries)));
        _fs.Replace(tmp, ConfigPath);
    }

    private void EnsureSafeDataDir() => SafePaths.Ensure(_fs, DataDir, ConfigPath, BackupDir);

    public HostsDocument ReadHosts() =>
        HostsDocument.Parse(_fs.Exists(HostsPath) ? _fs.ReadAllBytes(HostsPath) : []);

    /// <summary>
    /// 목록을 검사해 hosts 구역에 쓰고, 성공했을 때만 설정 파일에 저장한다.
    /// 실패하면 hosts도 설정도 그대로이고 예외가 까닭을 알려 준다.
    /// </summary>
    public ApplyResult Apply(IReadOnlyList<HostEntry> entries)
    {
        var normalized = entries.Select(HostValidation.Normalize).ToList();
        EnsureSafeDataDir();
        var doc = ReadHosts();
        var lines = HostsRenderer.Render(normalized);
        var updated = doc.WithBlock(lines);
        var outcome = _writer.Write(doc.OriginalBytes, updated);
        try { SaveEntries(normalized); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HostSwitchException)
        {
            // 설정이 정본이므로, 설정에 못 남긴 변경은 hosts에서도 되돌려 둘을 맞춘다.
            var reverted = outcome == WriteOutcome.Unchanged;
            if (!reverted)
            {
                try { _writer.Write(updated, doc.OriginalBytes); reverted = true; }
                catch (HostSwitchException) { /* 아래 말로 알린다 */ }
            }
            throw new HostSwitchException(
                $"설정 파일({ConfigPath})을 저장하지 못했습니다: {(ex as HostSwitchException)?.UserMessage ?? ex.Message}\n\n"
                + (reverted ? "hosts도 바꾸기 전으로 되돌렸습니다." : $"hosts를 되돌리지 못했습니다. 백업 폴더({BackupDir})의 가장 최근 hosts-… 파일로 되돌리세요."), ex);
        }
        return new ApplyResult(outcome, normalized, lines.Count,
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
