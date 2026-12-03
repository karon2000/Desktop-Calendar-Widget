using System.Text.Json;
using System.Text.Json.Serialization;
using DesktopCalendarWidget.Core.Diagnostics;

namespace DesktopCalendarWidget.Core.Storage;

/// <summary>바이트 암호화. 앱에서는 DPAPI(CurrentUser), 테스트에서는 가짜 구현.</summary>
public interface IDataProtector
{
    byte[] Protect(byte[] plain);
    byte[] Unprotect(byte[] cipher);
}

/// <summary>
/// 암호화한 JSON 파일 읽기·쓰기 (토큰, OAuth 클라이언트, 캐시).
/// 쓰기는 .tmp에 쓴 뒤 바꿔치기 — 쓰는 도중 꺼져도 기존 파일이 깨지지 않음.
/// </summary>
public sealed class ProtectedFileStore
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly IDataProtector _protector;
    private readonly object _writeLock = new();

    public ProtectedFileStore(string rootDirectory, IDataProtector protector)
    {
        RootDirectory = rootDirectory;
        _protector = protector;
    }

    public string RootDirectory { get; }

    public string PathOf(string relative) => System.IO.Path.Combine(RootDirectory, relative);

    public T? Read<T>(string relative) where T : class
    {
        string path = PathOf(relative);
        if (!File.Exists(path)) return null;
        try
        {
            byte[] plain = _protector.Unprotect(File.ReadAllBytes(path));
            return JsonSerializer.Deserialize<T>(plain, Json);
        }
        catch (Exception ex)
        {
            // 다른 Windows 사용자로 복사된 파일 등 → 복호화 불가. 내용은 기록하지 않음.
            CoreLog.Warn($"암호화 파일 읽기 실패: {relative} ({ex.GetType().Name})");
            return null;
        }
    }

    public void Write<T>(string relative, T value)
    {
        string path = PathOf(relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        byte[] cipher = _protector.Protect(JsonSerializer.SerializeToUtf8Bytes(value, Json));
        string tmp = path + ".tmp";
        lock (_writeLock)   // 동기화와 완료 체크가 같은 파일을 동시에 쓰는 경우
        {
            File.WriteAllBytes(tmp, cipher);
            File.Move(tmp, path, overwrite: true);
        }
    }

    public void Delete(string relative)
    {
        string path = PathOf(relative);
        if (File.Exists(path)) File.Delete(path);
    }

    public void DeleteDirectory(string relative)
    {
        string path = PathOf(relative);
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
    }
}
