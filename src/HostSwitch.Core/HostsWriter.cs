namespace HostSwitch.Core;

public enum WriteOutcome { Unchanged, Written }

/// <summary>
/// hosts 쓰기: 백업(최근 N개) → 같은 폴더 임시 파일에 쓰기 → 바꿔치기 → 다시 읽어 확인.
/// 어느 단계에서든 실패하면 쓰기 전 바이트로 되돌리고 까닭을 사람 말로 알린다.
/// </summary>
public sealed class HostsWriter(IFileSystem fs, string hostsPath, string backupDir, Func<DateTime>? clock = null, int keep = 10)
{
    public const string TempSuffix = ".hostswitch-tmp";
    private readonly Func<DateTime> _clock = clock ?? (() => DateTime.Now);

    public string TempPath => hostsPath + TempSuffix;

    /// <param name="expected">바꾸기로 판단할 때 읽었던 hosts 바이트. 그사이 누가 바꿨으면 쓰지 않는다.</param>
    public WriteOutcome Write(byte[] expected, byte[] updated)
    {
        var current = fs.Exists(hostsPath) ? fs.ReadAllBytes(hostsPath) : [];
        if (!current.AsSpan().SequenceEqual(expected))
            throw new HostsWriteException(WriteFailure.ChangedUnderneath,
                "방금 다른 프로그램(또는 사람)이 hosts 파일을 바꿨습니다. 아무것도 쓰지 않았습니다. [다시 읽기]를 누른 뒤 다시 해 주세요.",
                restored: true);
        if (current.AsSpan().SequenceEqual(updated)) return WriteOutcome.Unchanged;
        if (fs.IsReadOnly(hostsPath))
            throw new HostsWriteException(WriteFailure.ReadOnly,
                "hosts 파일에 '읽기 전용' 표시가 되어 있어 쓰지 않았습니다.\n\n"
                + "탐색기에서 C:\\Windows\\System32\\drivers\\etc\\hosts 파일 → 마우스 오른쪽 → 속성 → '읽기 전용' 체크를 풀고 다시 해 주세요. "
                + "(누군가 일부러 잠가 둔 것일 수 있으니, 회사 PC라면 담당자에게 먼저 물어보세요.)",
                restored: true);

        Backup(current);

        try
        {
            fs.WriteAllBytes(TempPath, updated);
            fs.Replace(TempPath, hostsPath);
            var after = fs.ReadAllBytes(hostsPath);
            if (!after.AsSpan().SequenceEqual(updated))
                throw new HostsWriteException(WriteFailure.VerifyFailed,
                    "hosts 파일에 쓴 뒤 다시 읽어 보니 내용이 달랐습니다(백신 등이 고쳐 쓴 것 같습니다).", restored: false);
            return WriteOutcome.Written;
        }
        catch (Exception ex)
        {
            TryDelete(TempPath);
            var restored = TryRestore(current);
            throw Classify(ex, restored);
        }
    }

    private void Backup(byte[] current)
    {
        try
        {
            SafePaths.Ensure(fs, backupDir);
            fs.CreateDirectory(backupDir);
            var path = Path.Combine(backupDir, $"hosts-{_clock():yyyyMMdd-HHmmss-fff}");
            SafePaths.Ensure(fs, backupDir, path);
            fs.WriteAllBytes(path, current);
            foreach (var old in fs.GetFiles(backupDir, "hosts-*").Order(StringComparer.Ordinal).SkipLast(keep))
                TryDelete(old);
        }
        catch (HostSwitchException ex)
        {
            throw new HostsWriteException(WriteFailure.Other, ex.UserMessage + "\n\nhosts는 건드리지 않았습니다.", restored: true, ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new HostsWriteException(WriteFailure.Other,
                $"쓰기 전에 백업을 만들지 못해 hosts를 건드리지 않았습니다.\n백업 폴더: {backupDir}\n까닭: {ex.Message}", restored: true, ex);
        }
    }

    private bool TryRestore(byte[] original)
    {
        try
        {
            var now = fs.Exists(hostsPath) ? fs.ReadAllBytes(hostsPath) : [];
            if (now.AsSpan().SequenceEqual(original)) return true;
            fs.WriteAllBytes(hostsPath, original);
            return fs.ReadAllBytes(hostsPath).AsSpan().SequenceEqual(original);
        }
        catch (Exception) { return false; }
    }

    private void TryDelete(string path)
    {
        try { fs.Delete(path); } catch (Exception) { /* 임시 파일 정리 실패는 다음 쓰기 때 덮어쓴다 */ }
    }

    private HostsWriteException Classify(Exception ex, bool restored)
    {
        var tail = restored
            ? "\n\nhosts 파일은 바꾸기 전 그대로입니다."
            : $"\n\n되돌리기도 실패했습니다. 백업 폴더({backupDir})의 가장 최근 hosts-… 파일을 C:\\Windows\\System32\\drivers\\etc\\hosts 로 복사해 되돌리세요.";
        const string defender =
            "\n\n백신이 막는 경우가 많습니다.\n"
            + "• Windows 보안 → 바이러스 및 위협 방지 → 보호 기록에서 이 프로그램이나 hosts 파일을 막은 기록이 있으면 '허용'을 누르세요.\n"
            + "• Windows 보안 → 바이러스 및 위협 방지 → 랜섬웨어 방지 관리 → '제어된 폴더 액세스'가 켜져 있으면, '제어된 폴더 액세스를 통해 앱 허용'에 HostSwitch.exe를 넣으세요.\n"
            + "• 회사 백신(V3 등)을 쓰면 그 프로그램의 차단 기록 · 예외 설정을 확인하거나 담당자에게 물어보세요.";
        return ex switch
        {
            HostsWriteException w => new HostsWriteException(w.Kind, w.UserMessage + tail, restored, w.InnerException),
            UnauthorizedAccessException => new HostsWriteException(WriteFailure.AccessDenied,
                "hosts 파일에 쓸 권한이 없습니다. HostSwitch를 '관리자 권한으로 실행'했는지 확인하세요." + defender + tail, restored, ex),
            IOException io when IsLock(io) => new HostsWriteException(WriteFailure.Locked,
                "다른 프로그램이 hosts 파일을 붙잡고 있어 쓰지 못했습니다." + defender + tail, restored, ex),
            _ => new HostsWriteException(WriteFailure.Other, $"hosts 파일에 쓰지 못했습니다: {ex.Message}" + defender + tail, restored, ex),
        };
    }

    // ERROR_SHARING_VIOLATION(32) · ERROR_LOCK_VIOLATION(33)
    private static bool IsLock(IOException io) => (io.HResult & 0xFFFF) is 32 or 33;
}
