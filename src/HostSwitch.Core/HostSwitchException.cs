namespace HostSwitch.Core;

/// <summary>사람에게 그대로 보여 줄 수 있는 말을 담은 예외.</summary>
public class HostSwitchException(string userMessage, Exception? inner = null) : Exception(userMessage, inner)
{
    public string UserMessage => Message;
}

public sealed class ConfigUnreadableException(string userMessage, Exception inner) : HostSwitchException(userMessage, inner);

public enum WriteFailure { AccessDenied, Locked, ReadOnly, ChangedUnderneath, VerifyFailed, Other }

public sealed class HostsWriteException(WriteFailure kind, string userMessage, bool restored, Exception? inner = null)
    : HostSwitchException(userMessage, inner)
{
    public WriteFailure Kind { get; } = kind;
    /// <summary>실패한 뒤 hosts 파일이 쓰기 전 상태 그대로인지.</summary>
    public bool Restored { get; } = restored;
}

/// <summary>
/// 앱은 관리자 권한으로 돌지만 설정 · 백업 폴더(%APPDATA%)는 보통 권한으로도 고칠 수 있다.
/// 그 폴더나 파일이 다른 곳을 가리키는 링크로 바뀌어 있으면, 관리자 권한으로 엉뚱한 곳에 쓰거나 지우지 않도록 멈춘다.
/// </summary>
public static class SafePaths
{
    public static void Ensure(IFileSystem fs, params string[] paths)
    {
        foreach (var p in paths)
            if (fs.IsReparsePoint(p))
                throw new HostSwitchException(
                    $"'{p}'이(가) 다른 곳을 가리키는 링크(심볼릭 링크 · 정션)로 되어 있어 쓰지 않았습니다. "
                    + "HostSwitch는 관리자 권한으로 돌기 때문에 이런 경로에는 쓰지 않습니다. 그 링크를 지우고 다시 실행하세요.");
    }
}

public sealed class HostsBlockBrokenException(string reason)
    : HostSwitchException(
        "hosts 파일 안 HostSwitch 구역이 깨져 있어 쓰지 않았습니다.\n\n"
        + reason + "\n\n"
        + "[도구] → [hosts 열어 보기]로 메모장에서 '# >>> HostSwitch' 줄과 '# <<< HostSwitch' 줄을 찾아, "
        + "둘이 한 쌍만 있도록(또는 두 줄과 그 사이를 모두 지우도록) 고친 뒤 [다시 읽기]를 누르세요.")
{
    public string Reason { get; } = reason;
}
