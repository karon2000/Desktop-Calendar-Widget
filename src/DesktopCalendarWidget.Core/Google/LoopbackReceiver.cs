using System.Net;
using System.Net.Sockets;
using System.Text;

namespace DesktopCalendarWidget.Core.Google;

/// <summary>
/// OAuth 루프백 리디렉트를 받는 아주 작은 HTTP 서버 (127.0.0.1, 빈 포트).
/// HttpListener 대신 TcpListener를 쓰는 이유: HttpListener는 URL 예약(관리자 권한)이 필요할 수 있음.
/// </summary>
public sealed class LoopbackReceiver : IDisposable
{
    private readonly TcpListener _listener;

    public LoopbackReceiver()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
    }

    public int Port { get; }
    public string RedirectUri => $"http://127.0.0.1:{Port}/";

    /// <summary>
    /// 브라우저가 리디렉트해 올 때까지 기다려 쿼리 값을 돌려준다.
    /// favicon 등 다른 요청은 404로 답하고 계속 기다림.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string>> WaitAsync(CancellationToken ct)
    {
        using var reg = ct.Register(() => _listener.Stop());
        while (true)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
            catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }

            using (client)
            {
                client.ReceiveTimeout = 5000;
                var stream = client.GetStream();
                string? requestLine = await ReadRequestLineAsync(stream, ct).ConfigureAwait(false);
                // "GET /?code=...&state=... HTTP/1.1"
                string[] parts = requestLine?.Split(' ') ?? Array.Empty<string>();
                string target = parts.Length >= 2 ? parts[1] : "";
                var query = ParseQuery(target);

                if (parts.Length >= 2 && parts[0] == "GET" && (query.ContainsKey("code") || query.ContainsKey("error")))
                {
                    bool ok = query.ContainsKey("code");
                    await RespondAsync(stream, 200, ok
                        ? "로그인되었습니다. 이 창을 닫고 위젯으로 돌아가세요."
                        : "로그인이 취소되었습니다. 이 창을 닫아도 됩니다.", ct).ConfigureAwait(false);
                    return query;
                }
                await RespondAsync(stream, 404, "", ct).ConfigureAwait(false);
            }
        }
    }

    internal static Dictionary<string, string> ParseQuery(string target)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        int q = target.IndexOf('?');
        if (q < 0) return result;
        foreach (string pair in target[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            string key = Uri.UnescapeDataString((eq < 0 ? pair : pair[..eq]).Replace('+', ' '));
            string value = eq < 0 ? "" : Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
            result[key] = value;
        }
        return result;
    }

    private static async Task<string?> ReadRequestLineAsync(NetworkStream stream, CancellationToken ct)
    {
        // 첫 줄만 필요. 헤더는 읽고 버림 (최대 16KB)
        var buffer = new byte[16 * 1024];
        int total = 0;
        while (total < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(total), ct).ConfigureAwait(false);
            if (n == 0) break;
            total += n;
            string text = Encoding.ASCII.GetString(buffer, 0, total);
            if (text.Contains("\r\n\r\n", StringComparison.Ordinal))
                return text[..text.IndexOf("\r\n", StringComparison.Ordinal)];
        }
        string all = Encoding.ASCII.GetString(buffer, 0, total);
        int end = all.IndexOf("\r\n", StringComparison.Ordinal);
        return end > 0 ? all[..end] : null;
    }

    private static async Task RespondAsync(NetworkStream stream, int status, string message, CancellationToken ct)
    {
        string html = status == 200
            ? "<!DOCTYPE html><html lang=\"ko\"><head><meta charset=\"utf-8\"><title>Desktop Calendar Widget</title></head>" +
              "<body style=\"font-family:'Malgun Gothic',sans-serif;text-align:center;margin-top:80px\">" +
              $"<h2>Desktop Calendar Widget</h2><p>{WebUtility.HtmlEncode(message)}</p></body></html>"
            : "";
        byte[] body = Encoding.UTF8.GetBytes(html);
        string head = $"HTTP/1.1 {status} {(status == 200 ? "OK" : "Not Found")}\r\n" +
                      "Content-Type: text/html; charset=utf-8\r\n" +
                      $"Content-Length: {body.Length}\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct).ConfigureAwait(false);
        await stream.WriteAsync(body, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public void Dispose() => _listener.Stop();
}
