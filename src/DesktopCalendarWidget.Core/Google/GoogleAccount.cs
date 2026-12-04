using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using DesktopCalendarWidget.Core.Diagnostics;
using DesktopCalendarWidget.Core.Storage;

namespace DesktopCalendarWidget.Core.Google;

/// <summary>
/// OAuth 클라이언트(client.dat)와 토큰(token.dat) 관리, 로그인·로그아웃, 액세스 토큰 갱신.
/// 두 파일 모두 DPAPI(CurrentUser)로 암호화. 토큰 값은 어디에도 기록하지 않음.
/// </summary>
public sealed class GoogleAccount
{
    public const string ClientFile = "client.dat";
    public const string TokenFile = "token.dat";

    internal const string AuthEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
    internal const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    internal const string RevokeEndpoint = "https://oauth2.googleapis.com/revoke";

    private readonly ProtectedFileStore _clientStore;
    private readonly ProtectedFileStore _store;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private OAuthClient? _client;
    private OAuthToken? _token;

    public GoogleAccount(ProtectedFileStore store, HttpClient http) : this(store, store, http) { }

    /// <summary>여러 계정: OAuth 클라이언트는 공용 폴더(clientStore), 토큰은 계정별 폴더(tokenStore)</summary>
    public GoogleAccount(ProtectedFileStore clientStore, ProtectedFileStore tokenStore, HttpClient http)
    {
        _clientStore = clientStore;
        _store = tokenStore;
        _http = http;
        _client = clientStore.Read<OAuthClient>(ClientFile);
        _token = tokenStore.Read<OAuthToken>(TokenFile);
    }

    public OAuthClient? Client => _client;
    public bool HasClient => _client is not null;
    public bool IsSignedIn => _client is not null && _token is not null;
    public string? AccountName => _token?.AccountName;
    public IReadOnlyList<string> MissingScopes => _token is null ? Array.Empty<string>() : GoogleScopes.Missing(_token.Scope);

    /// <summary>로그인·로그아웃·토큰 무효화 등 계정 상태가 바뀜</summary>
    public event EventHandler? Changed;

    // ------------------------------------------------------------------ 클라이언트

    /// <summary>client_secret_….json 내용 저장 (암호화). 다른 클라이언트로 바꾸면 기존 로그인은 해제.</summary>
    public void SetClient(OAuthClient client)
    {
        bool different = _client is not null && _client.ClientId != client.ClientId;
        _clientStore.Write(ClientFile, client);
        _client = client;
        if (different) DropToken("OAuth 클라이언트 변경");
        CoreLog.Info("OAuth 클라이언트 저장");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------ 로그인

    /// <summary>
    /// 브라우저 로그인 (루프백 + PKCE). openBrowser는 URL을 기본 브라우저로 여는 동작.
    /// 반환: 받지 못한 권한 목록 (비어 있으면 모두 허용).
    /// </summary>
    public async Task<IReadOnlyList<string>> SignInAsync(Action<string> openBrowser, CancellationToken ct)
    {
        var client = _client ?? throw new InvalidOperationException("OAuth 클라이언트가 설정되지 않았습니다.");

        string verifier = Pkce.CreateVerifier();
        string state = Pkce.CreateVerifier();
        using var receiver = new LoopbackReceiver();

        string url = AuthEndpoint +
            "?client_id=" + Uri.EscapeDataString(client.ClientId) +
            "&redirect_uri=" + Uri.EscapeDataString(receiver.RedirectUri) +
            "&response_type=code" +
            "&scope=" + Uri.EscapeDataString(string.Join(' ', GoogleScopes.All)) +
            "&code_challenge=" + Pkce.Challenge(verifier) +
            "&code_challenge_method=S256" +
            "&state=" + state +
            "&access_type=offline" +
            // consent: 다시 로그인할 때도 refresh_token을 확실히 받기 위해
            // select_account: 브라우저에 이미 로그인된 계정이 있어도 계정 선택 화면을 띄움 (계정 추가용)
            "&prompt=" + Uri.EscapeDataString("select_account consent");

        CoreLog.Info($"로그인 시작 (루프백 포트 {receiver.Port})");
        openBrowser(url);

        var query = await receiver.WaitAsync(ct).ConfigureAwait(false);
        if (query.TryGetValue("error", out string? error))
        {
            CoreLog.Warn($"로그인 거부/취소: {error}");
            throw new AuthRequiredException(error == "access_denied"
                ? "구글 로그인 화면에서 허용하지 않았습니다."
                : $"구글 로그인 오류: {error}");
        }
        if (!query.TryGetValue("state", out string? gotState) || gotState != state)
            throw new AuthRequiredException("로그인 응답이 올바르지 않습니다 (state 불일치). 다시 시도하세요.");

        TokenResponse response;
        try
        {
            response = await PostTokenAsync(new Dictionary<string, string>
        {
            ["code"] = query["code"],
            ["client_id"] = client.ClientId,
            ["client_secret"] = client.ClientSecret,
            ["redirect_uri"] = receiver.RedirectUri,
            ["grant_type"] = "authorization_code",
            ["code_verifier"] = verifier,
        }, ct).ConfigureAwait(false);
        }
        catch (TokenEndpointException ex)
        {
            throw new AuthRequiredException(ex.Error == "invalid_client"
                ? "OAuth 클라이언트 정보가 맞지 않습니다. client_secret 파일을 다시 선택해 주세요."
                : $"로그인 코드 교환 실패 ({ex.Error}). 다시 시도하세요.");
        }

        if (response.RefreshToken is null)
            throw new AuthRequiredException("구글이 갱신 토큰을 주지 않았습니다. 다시 로그인해 주세요.");

        _token = new OAuthToken
        {
            RefreshToken = response.RefreshToken,
            AccessToken = response.AccessToken,
            AccessTokenExpiresAt = DateTimeOffset.UtcNow.AddSeconds(response.ExpiresIn - 60),
            Scope = response.Scope ?? "",
        };
        _store.Write(TokenFile, _token);
        var missing = GoogleScopes.Missing(_token.Scope);
        CoreLog.Info($"로그인 완료 (빠진 권한 {missing.Count}개)");
        Changed?.Invoke(this, EventArgs.Empty);
        return missing;
    }

    /// <summary>화면 표시용 계정 이름 기록 (기본 캘린더 ID)</summary>
    public void SetAccountName(string? name)
    {
        if (_token is null || _token.AccountName == name) return;
        _token = _token with { AccountName = name };
        _store.Write(TokenFile, _token);
    }

    /// <summary>로그아웃: 구글에 토큰 취소 요청(실패해도 진행) + 토큰 파일 삭제</summary>
    public async Task SignOutAsync(CancellationToken ct = default)
    {
        var token = _token;
        DropToken("로그아웃");
        if (token is not null)
        {
            try
            {
                using var content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = token.RefreshToken });
                using var res = await _http.PostAsync(RevokeEndpoint, content, ct).ConfigureAwait(false);
                CoreLog.Info($"토큰 취소 요청: {(int)res.StatusCode}");
            }
            catch (Exception ex)
            {
                CoreLog.Warn($"토큰 취소 요청 실패 ({ex.GetType().Name}) — 로컬 토큰은 삭제됨");
            }
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------ 액세스 토큰

    /// <summary>유효한 액세스 토큰. 만료됐거나 forceRefresh면 갱신.</summary>
    public async Task<string> GetAccessTokenAsync(bool forceRefresh, CancellationToken ct)
    {
        await _refreshLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var client = _client ?? throw new AuthRequiredException("OAuth 클라이언트가 설정되지 않았습니다.");
            var token = _token ?? throw new AuthRequiredException("구글 계정에 로그인하지 않았습니다.");

            if (!forceRefresh && token.AccessToken is not null && token.AccessTokenExpiresAt > DateTimeOffset.UtcNow)
                return token.AccessToken;

            TokenResponse response;
            try
            {
                response = await PostTokenAsync(new Dictionary<string, string>
                {
                    ["client_id"] = client.ClientId,
                    ["client_secret"] = client.ClientSecret,
                    ["refresh_token"] = token.RefreshToken,
                    ["grant_type"] = "refresh_token",
                }, ct).ConfigureAwait(false);
            }
            catch (TokenEndpointException ex) when (ex.Error is "invalid_grant" or "invalid_client" or "unauthorized_client")
            {
                // 사용자가 접근 권한을 취소했거나, 테스트 모드 7일 만료, 클라이언트 삭제 등
                DropToken($"토큰 갱신 거부: {ex.Error}");
                Changed?.Invoke(this, EventArgs.Empty);
                throw new AuthRequiredException("구글 로그인이 만료되었습니다. 다시 로그인해 주세요.");
            }

            _token = token with
            {
                AccessToken = response.AccessToken,
                AccessTokenExpiresAt = DateTimeOffset.UtcNow.AddSeconds(response.ExpiresIn - 60),
                RefreshToken = response.RefreshToken ?? token.RefreshToken,
                Scope = response.Scope ?? token.Scope,
            };
            _store.Write(TokenFile, _token);
            CoreLog.Info("액세스 토큰 갱신");
            return _token.AccessToken!;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    /// <summary>구글에 취소 요청 없이 이 PC의 토큰만 지움 (같은 계정을 두 번 추가한 경우 — 취소하면 기존 로그인까지 끊김)</summary>
    public void ForgetLocally()
    {
        DropToken("중복 계정");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void DropToken(string why)
    {
        _token = null;
        try { _store.Delete(TokenFile); } catch (Exception ex) { CoreLog.Error("토큰 파일 삭제 실패", ex); }
        CoreLog.Info($"토큰 삭제 ({why})");
    }

    // ------------------------------------------------------------------ 토큰 엔드포인트

    private sealed record TokenResponse(string AccessToken, int ExpiresIn, string? RefreshToken, string? Scope);

    private sealed class TokenEndpointException : Exception
    {
        public TokenEndpointException(int status, string? error) : base($"token endpoint {status} {error}")
        {
            Error = error;
        }
        public string? Error { get; }
    }

    private async Task<TokenResponse> PostTokenAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        using var content = new FormUrlEncodedContent(form);
        HttpResponseMessage res;
        try
        {
            res = await _http.PostAsync(TokenEndpoint, content, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new OfflineException("구글 서버에 연결할 수 없습니다.", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new OfflineException("구글 서버 응답 시간이 초과되었습니다.", ex);
        }

        using (res)
        {
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false));
            var root = doc.RootElement;
            if (!res.IsSuccessStatusCode)
            {
                string? error = root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
                CoreLog.Warn($"토큰 엔드포인트 오류: {(int)res.StatusCode} {error}");
                if (res.StatusCode == HttpStatusCode.BadRequest || res.StatusCode == HttpStatusCode.Unauthorized)
                    throw new TokenEndpointException((int)res.StatusCode, error);
                throw new GoogleApiException((int)res.StatusCode, error);
            }
            return new TokenResponse(
                root.GetProperty("access_token").GetString()!,
                root.TryGetProperty("expires_in", out var exp) ? exp.GetInt32() : 3600,
                root.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null,
                root.TryGetProperty("scope", out var sc) ? sc.GetString() : null);
        }
    }

    internal static AuthenticationHeaderValue Bearer(string accessToken) => new("Bearer", accessToken);
}
