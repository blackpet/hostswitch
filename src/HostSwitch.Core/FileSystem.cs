namespace HostSwitch.Core;

/// <summary>파일 다루기를 가려 두어, 시험에서 쓰기 실패를 흉내 낼 수 있게 한다.</summary>
public interface IFileSystem
{
    bool Exists(string path);
    byte[] ReadAllBytes(string path);
    /// <summary>디스크까지 내려 쓴다.</summary>
    void WriteAllBytes(string path, byte[] bytes);
    /// <summary>source로 dest를 바꿔치기한다(dest의 권한 · 속성은 유지).</summary>
    void Replace(string source, string dest);
    void Delete(string path);
    void CreateDirectory(string path);
    IEnumerable<string> GetFiles(string directory, string pattern);
    bool IsReadOnly(string path);
    /// <summary>심볼릭 링크 · 정션 같은 다시 가리키기 지점인지(폴더 · 파일 모두).</summary>
    bool IsReparsePoint(string path);
}

public sealed class PhysicalFileSystem : IFileSystem
{
    public bool Exists(string path) => File.Exists(path);
    public byte[] ReadAllBytes(string path) => File.ReadAllBytes(path);

    public void WriteAllBytes(string path, byte[] bytes)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        fs.Write(bytes);
        fs.Flush(flushToDisk: true);
    }

    public void Replace(string source, string dest)
    {
        if (File.Exists(dest)) File.Replace(source, dest, destinationBackupFileName: null, ignoreMetadataErrors: true);
        else File.Move(source, dest);
    }

    public void Delete(string path) { if (File.Exists(path)) File.Delete(path); }
    public void CreateDirectory(string path) => Directory.CreateDirectory(path);
    public IEnumerable<string> GetFiles(string directory, string pattern) =>
        Directory.Exists(directory) ? Directory.GetFiles(directory, pattern) : [];
    public bool IsReadOnly(string path) => File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly);
    public bool IsReparsePoint(string path) =>
        (File.Exists(path) || Directory.Exists(path)) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
}
