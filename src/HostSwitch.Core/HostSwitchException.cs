namespace HostSwitch.Core;

/// <summary>사람에게 그대로 보여 줄 수 있는 말을 담은 예외.</summary>
public class HostSwitchException(string userMessage, Exception? inner = null) : Exception(userMessage, inner)
{
    public string UserMessage => Message;
}

public enum WriteFailure { AccessDenied, Locked, ReadOnly, ChangedUnderneath, VerifyFailed, Other }

public sealed class HostsWriteException(WriteFailure kind, string userMessage, bool restored, Exception? inner = null)
    : HostSwitchException(userMessage, inner)
{
    public WriteFailure Kind { get; } = kind;
    /// <summary>실패한 뒤 hosts 파일이 쓰기 전 상태 그대로인지.</summary>
    public bool Restored { get; } = restored;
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
