using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DesktopCalendarWidget.Core.Google;

/// <summary>Google Cloud에서 받은 "데스크톱 앱" OAuth 클라이언트</summary>
public sealed record OAuthClient(string ClientId, string ClientSecret)
{
    /// <summary>
    /// client_secret_….json 내용을 읽는다. 데스크톱 앱 형식({"installed": {...}})만 허용.
    /// 실패하면 사용자에게 보여 줄 이유와 함께 FormatException.
    /// </summary>
    public static OAuthClient Parse(string json)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException) { throw new FormatException("JSON 파일 형식이 아닙니다."); }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new FormatException("JSON 파일 형식이 아닙니다.");
            if (root.TryGetProperty("web", out _))
                throw new FormatException("\"웹 애플리케이션\" 유형의 클라이언트입니다.\n" +
                                          "Google Cloud에서 유형을 \"데스크톱 앱\"으로 다시 만들어 주세요.");
            if (!root.TryGetProperty("installed", out var installed))
                throw new FormatException("OAuth 클라이언트 파일이 아닙니다 (installed 항목 없음).\n" +
                                          "Google Cloud → 클라이언트 → 다운로드한 client_secret_….json을 선택하세요.");

            string id = installed.TryGetProperty("client_id", out var i) ? i.GetString() ?? "" : "";
            string secret = installed.TryGetProperty("client_secret", out var s) ? s.GetString() ?? "" : "";
            if (!id.EndsWith(".apps.googleusercontent.com", StringComparison.Ordinal))
                throw new FormatException("client_id 값이 없거나 형식이 다릅니다.");
            if (secret.Length == 0)
                throw new FormatException("client_secret 값이 없습니다.");
            return new OAuthClient(id, secret);
        }
    }

    /// <summary>화면 표시용 (앞부분만)</summary>
    public string ShortId => ClientId.Length > 16 ? ClientId[..12] + "…" : ClientId;
}

/// <summary>저장되는 토큰 (DPAPI 암호화 파일 token.dat)</summary>
public sealed record OAuthToken
{
    public required string RefreshToken { get; init; }
    public string? AccessToken { get; init; }
    public DateTimeOffset AccessTokenExpiresAt { get; init; }
    public string Scope { get; init; } = "";
    /// <summary>화면 표시용 계정 이름 (기본 캘린더 ID = 이메일). 로그에는 남기지 않음.</summary>
    public string? AccountName { get; init; }
}

/// <summary>PKCE (RFC 7636) — S256</summary>
public static class Pkce
{
    public static string CreateVerifier()
    {
        // 32바이트 → base64url 43자 (허용 범위 43~128)
        return Base64Url(RandomNumberGenerator.GetBytes(32));
    }

    public static string Challenge(string verifier) =>
        Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    public static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

public static class GoogleScopes
{
    public const string CalendarEvents = "https://www.googleapis.com/auth/calendar.events";
    public const string CalendarListReadonly = "https://www.googleapis.com/auth/calendar.calendarlist.readonly";
    public const string Tasks = "https://www.googleapis.com/auth/tasks";

    public static readonly string[] All = { CalendarEvents, CalendarListReadonly, Tasks };

    /// <summary>
    /// 동의 화면에서 사용자가 일부 권한의 체크를 해제할 수 있음 → 받은 범위에서 빠진 것.
    /// </summary>
    public static IReadOnlyList<string> Missing(string grantedScope)
    {
        var granted = grantedScope.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        return All.Where(s => !granted.Contains(s)).ToList();
    }

    public static string Describe(string scope) => scope switch
    {
        CalendarEvents => "캘린더 일정 보기·수정",
        CalendarListReadonly => "캘린더 목록 보기",
        Tasks => "할 일 보기·수정",
        _ => scope,
    };
}

/// <summary>다시 로그인해야 함 (토큰 없음, 만료·취소됨)</summary>
public sealed class AuthRequiredException : Exception
{
    public AuthRequiredException(string message) : base(message) { }
}

/// <summary>구글 API 오류. 메시지에는 상태 코드와 이유 코드만 (응답 본문 내용은 넣지 않음).</summary>
public sealed class GoogleApiException : Exception
{
    public GoogleApiException(int statusCode, string? reason)
        : base($"Google API {statusCode}{(reason is null ? "" : " " + reason)}")
    {
        StatusCode = statusCode;
        Reason = reason;
    }

    public int StatusCode { get; }
    public string? Reason { get; }
}

/// <summary>네트워크에 연결할 수 없음 (오프라인)</summary>
public sealed class OfflineException : Exception
{
    public OfflineException(string message, Exception? inner = null) : base(message, inner) { }
}
