using System.Security.Cryptography;
using DesktopCalendarWidget.Core.Storage;

namespace DesktopCalendarWidget.Infrastructure;

/// <summary>
/// Windows DPAPI (CurrentUser). 같은 Windows 사용자 계정에서만 풀 수 있음 —
/// 파일을 다른 PC나 다른 사용자로 복사하면 읽을 수 없고, 다시 로그인하면 됨.
/// </summary>
internal sealed class DpapiProtector : IDataProtector
{
    // 다른 프로그램이 같은 사용자 DPAPI로 만든 데이터와 섞이지 않게 하는 구분 값 (비밀 아님)
    private static readonly byte[] Entropy = "DesktopCalendarWidget.v1"u8.ToArray();

    public byte[] Protect(byte[] plain) => ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
    public byte[] Unprotect(byte[] cipher) => ProtectedData.Unprotect(cipher, Entropy, DataProtectionScope.CurrentUser);
}
