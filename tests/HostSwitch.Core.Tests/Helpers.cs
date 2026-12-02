using System.Text;
using HostSwitch.Core;

namespace HostSwitch.Core.Tests;

internal static class H
{
    public static byte[] B(string s) => Encoding.UTF8.GetBytes(s);
    public static string S(byte[] b) => Encoding.UTF8.GetString(b);
    public static HostEntry E(string ip, string names, bool on = true, string group = "") =>
        new() { Ip = ip, Names = HostValidation.SplitNames(names), Enabled = on, Group = group };
    public const string Begin = HostsDocument.BeginMarker;
    public const string End = HostsDocument.EndMarker;
}

/// <summary>메모리 안 파일 시스템. 지정한 단계에서 실패를 일으킨다.</summary>
internal sealed class FakeFs : IFileSystem
{
    public readonly Dictionary<string, byte[]> Files = new();
    public Func<string, Exception?> FailWrite = _ => null;
    public Func<string, string, Exception?> FailReplace = (_, _) => null;
    public Func<byte[], byte[]>? TamperAfterReplace;
    public HashSet<string> ReadOnly = [];
    public HashSet<string> Links = [];
    public int Writes;

    public bool Exists(string path) => Files.ContainsKey(path);
    public byte[] ReadAllBytes(string path) => Files.TryGetValue(path, out var b) ? [.. b] : throw new FileNotFoundException(path);
    public void WriteAllBytes(string path, byte[] bytes)
    {
        if (FailWrite(path) is { } ex) throw ex;
        Writes++;
        Files[path] = [.. bytes];
    }
    public void Replace(string source, string dest)
    {
        if (FailReplace(source, dest) is { } ex) throw ex;
        var b = Files[source];
        Files.Remove(source);
        Files[dest] = TamperAfterReplace?.Invoke(b) ?? b;
    }
    public void Delete(string path) => Files.Remove(path);
    public void CreateDirectory(string path) { }
    public IEnumerable<string> GetFiles(string directory, string pattern)
    {
        var prefix = pattern.TrimEnd('*');
        return Files.Keys.Where(k => Path.GetDirectoryName(k) == directory && Path.GetFileName(k).StartsWith(prefix)).ToList();
    }
    public bool IsReadOnly(string path) => ReadOnly.Contains(path);
    public bool IsReparsePoint(string path) => Links.Contains(path);
}
