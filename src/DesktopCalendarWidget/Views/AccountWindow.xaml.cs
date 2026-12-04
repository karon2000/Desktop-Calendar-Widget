using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DesktopCalendarWidget.Core.Google;
using DesktopCalendarWidget.Core.Sync;
using DesktopCalendarWidget.Infrastructure;
using Microsoft.Win32;

namespace DesktopCalendarWidget.Views;

/// <summary>
/// ④ 계정: OAuth 클라이언트 등록, 구글 계정 여러 개 추가·다시 로그인·빼기,
/// 계정마다 표시할 캘린더·할 일 목록 (구글 캘린더 앱의 왼쪽 목록처럼).
/// </summary>
public partial class AccountWindow : Window
{
    private readonly AccountHub _hub;
    private readonly Action _saveSettings;
    private readonly Action _onSignedIn;
    private readonly Action _onSignedOut;
    private readonly Action _onVisibilityChanged;
    private CancellationTokenSource? _signInCts;
    private bool _visibilityChanged;
    private string? _listsKey;
    private string? _authUrl;

    internal AccountWindow(AccountHub hub, Action saveSettings, Action onSignedIn, Action onSignedOut, Action onVisibilityChanged)
    {
        InitializeComponent();
        _hub = hub;
        _saveSettings = saveSettings;
        _onSignedIn = onSignedIn;
        _onSignedOut = onSignedOut;
        _onVisibilityChanged = onVisibilityChanged;

        _hub.Changed += OnHubChanged;
        Closed += (_, _) =>
        {
            _hub.Changed -= OnHubChanged;
            _signInCts?.Cancel();
            if (_visibilityChanged) _onVisibilityChanged();
        };
        Refresh();
    }

    private void OnHubChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(RefreshAccounts);

    // ------------------------------------------------------------------ 화면

    private bool SigningIn => _signInCts is not null;

    private void Refresh()
    {
        ClientStatus.Text = _hub.Client is { } c
            ? $"✔ 설정됨 ({c.ShortId})"
            : "설정되지 않았습니다. 먼저 파일을 선택하세요 (가이드: docs/03-google-setup.md).";
        ChooseClientButton.Content = _hub.HasClient ? "다른 파일 선택…" : "파일 선택…";
        ChooseClientButton.IsEnabled = !SigningIn;

        AddAccountButton.IsEnabled = _hub.HasClient && !SigningIn;
        AddAccountButton.Visibility = SigningIn ? Visibility.Collapsed : Visibility.Visible;
        CancelSignInButton.Visibility = SigningIn ? Visibility.Visible : Visibility.Collapsed;
        CopyUrlButton.Visibility = SigningIn && _authUrl is not null ? Visibility.Visible : Visibility.Collapsed;
        LoginStatus.Visibility = SigningIn || !_hub.HasClient ? Visibility.Visible : Visibility.Collapsed;
        LoginStatus.Text = SigningIn ? "브라우저에서 로그인을 계속하세요… (5분 안에)" : "1단계를 먼저 하세요.";

        _listsKey = null;
        RefreshAccounts();
    }

    /// <summary>계정마다: 이메일·상태·버튼, 캘린더 체크, 할 일 목록 체크</summary>
    private void RefreshAccounts()
    {
        var slots = _hub.Accounts;
        // 체크할 때마다 새로 만들면 깜박이므로, 구성이 바뀐 경우에만
        string key = (SigningIn ? "S" : "") + string.Join("||", slots.Select(s =>
            s.Key + s.Label + s.IsSignedIn + string.Join(",", s.Account?.MissingScopes ?? Array.Empty<string>()) + "#" +
            string.Join("|", s.Engine.AllCalendars.Select(c => c.Info.Id + c.Info.Name + c.Info.ColorHex)) + "#" +
            string.Join("|", s.Engine.AllTaskLists.Select(l => l.Id + l.Name))));
        if (key == _listsKey) return;
        _listsKey = key;

        AccountsPanel.Children.Clear();
        if (slots.Count == 0 && _hub.HasClient)
            AccountsPanel.Children.Add(Hint("아직 추가한 계정이 없습니다. [+ 계정 추가]를 누르세요."));
        foreach (var slot in slots) AccountsPanel.Children.Add(BuildAccount(slot));
    }

    private UIElement BuildAccount(AccountSlot slot)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 6, 0, 10) };
        var border = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xD8, 0xD8, 0xD8)), BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 8, 0, 0), Child = panel,
        };

        // 머리: 이메일 + 버튼
        var head = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(buttons, Dock.Right);
        if (!slot.IsSignedIn || slot.Account?.MissingScopes.Count > 0)
            buttons.Children.Add(SmallButton("다시 로그인", () => SignInAgain(slot)));
        buttons.Children.Add(SmallButton("계정 빼기", () => RemoveAccount(slot)));
        head.Children.Add(buttons);
        head.Children.Add(new TextBlock { Text = slot.Label, FontWeight = FontWeights.Bold, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        panel.Children.Add(head);

        if (!slot.IsSignedIn)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "로그인이 만료되었습니다. [다시 로그인]을 누르세요.", Foreground = new SolidColorBrush(Color.FromRgb(0xC0, 0x39, 0x2B)),
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
            });
            return border;
        }
        if (slot.Account?.MissingScopes is { Count: > 0 } missing)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "허용하지 않은 권한: " + string.Join(", ", missing.Select(GoogleScopes.Describe)) + " — [다시 로그인]에서 모두 체크하세요.",
                Foreground = new SolidColorBrush(Color.FromRgb(0xC0, 0x39, 0x2B)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
            });
        }

        var calendars = slot.Engine.AllCalendars;
        var lists = slot.Engine.AllTaskLists;
        if (calendars.Count == 0 && lists.Count == 0)
        {
            panel.Children.Add(Hint("동기화가 끝나면 캘린더 목록이 나타납니다."));
            return border;
        }

        foreach (var c in calendars)
        {
            string id = c.Info.Id;
            panel.Children.Add(Check(c.Info.Name, c.Info.IsPrimary ? "(기본)" : c.Info.CanWrite ? "" : "(읽기 전용)", Brush(c.Info.ColorHex),
                slot.Engine.IsCalendarVisible(id), v => { slot.Engine.SetCalendarVisible(id, v); Changed(); }));
        }
        if (lists.Count > 0)
        {
            panel.Children.Add(new TextBlock { Text = "할 일 목록", Foreground = Brushes.Gray, Margin = new Thickness(0, 6, 0, 0) });
            foreach (var l in lists)
            {
                string id = l.Id;
                panel.Children.Add(Check(l.Name, "", null, slot.Engine.IsTaskListVisible(id), v => { slot.Engine.SetTaskListVisible(id, v); Changed(); }));
            }
        }
        return border;

        void Changed()
        {
            _visibilityChanged = true;
            _saveSettings();
        }
    }

    private static CheckBox Check(string name, string note, Brush? brush, bool isChecked, Action<bool> apply)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        if (brush is not null)
            content.Children.Add(new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(2), Background = brush, Margin = new Thickness(0, 0, 6, 0) });
        content.Children.Add(new TextBlock { Text = name });
        if (note.Length > 0) content.Children.Add(new TextBlock { Text = note, Foreground = Brushes.Gray, Margin = new Thickness(6, 0, 0, 0) });
        var box = new CheckBox { Content = content, IsChecked = isChecked, Margin = new Thickness(0, 2, 0, 2), VerticalContentAlignment = VerticalAlignment.Center };
        box.Click += (_, _) => apply(box.IsChecked == true);
        return box;
    }

    private Button SmallButton(string text, Action action)
    {
        var b = new Button { Content = text, Padding = new Thickness(8, 2, 8, 2), MinWidth = 0, Margin = new Thickness(6, 0, 0, 0), IsEnabled = !SigningIn };
        b.Click += (_, _) => action();
        return b;
    }

    private TextBlock Hint(string text) => new() { Text = text, Style = (Style)FindResource("Hint") };

    private static Brush? Brush(string hex)
    {
        try
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }
        catch (FormatException) { return null; }
    }

    // ------------------------------------------------------------------ 동작

    private void OnChooseClient(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "client_secret_….json 선택",
            Filter = "OAuth 클라이언트 (*.json)|*.json",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\Downloads",
        };
        if (dialog.ShowDialog(this) != true) return;

        OAuthClient client;
        try
        {
            var info = new FileInfo(dialog.FileName);
            if (info.Length > 64 * 1024) throw new FormatException("파일이 너무 큽니다. client_secret_….json 파일이 맞는지 확인하세요.");
            client = OAuthClient.Parse(File.ReadAllText(dialog.FileName));
        }
        catch (FormatException ex)
        {
            MessageBox.Show(this, ex.Message, "파일을 쓸 수 없습니다", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        catch (Exception ex)
        {
            AppLog.Error("client_secret 파일 읽기 실패", ex);
            MessageBox.Show(this, "파일을 읽지 못했습니다.", "오류", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        bool wasSignedIn = _hub.Accounts.Any(a => a.IsSignedIn);
        _hub.SetClient(client);
        if (wasSignedIn && !_hub.Accounts.Any(a => a.IsSignedIn)) _onSignedOut();   // 다른 클라이언트 → 로그인 해제됨
        Refresh();
    }

    private void OnAddAccount(object sender, RoutedEventArgs e) =>
        RunSignIn(async ct => (await _hub.AddAccountAsync(OpenBrowser, ct)).MissingScopes);

    private void SignInAgain(AccountSlot slot) => RunSignIn(ct => _hub.SignInAgainAsync(slot, OpenBrowser, ct));

    private async void RunSignIn(Func<CancellationToken, System.Threading.Tasks.Task<IReadOnlyList<string>>> signIn)
    {
        _signInCts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        Refresh();
        try
        {
            var missing = await signIn(_signInCts.Token);
            _signInCts = null;
            _authUrl = null;
            Activate();
            _onSignedIn();
            if (missing.Count > 0)
                MessageBox.Show(this, "일부 권한을 허용하지 않았습니다:\n- " + string.Join("\n- ", missing.Select(GoogleScopes.Describe)) +
                                      "\n\n그 계정의 [다시 로그인]에서 모든 항목에 체크해 주세요.", "권한 부족", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is AuthRequiredException or OfflineException or GoogleApiException or DuplicateAccountException)
        {
            _signInCts = null;
            Activate();
            MessageBox.Show(this, ex is GoogleApiException ? "구글 서버 오류로 로그인하지 못했습니다. 잠시 뒤 다시 시도하세요." : ex.Message,
                "로그인 실패", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            _signInCts = null;
            AppLog.Error("로그인 실패", ex);
            MessageBox.Show(this, "로그인 중 오류가 났습니다. 로그 파일을 확인하세요.", "로그인 실패", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        _signInCts = null;
        _authUrl = null;
        Refresh();
    }

    private void OnCancelSignIn(object sender, RoutedEventArgs e) => _signInCts?.Cancel();

    private async void RemoveAccount(AccountSlot slot)
    {
        if (MessageBox.Show(this, $"{slot.Label} 계정을 뺄까요?\n이 PC에 저장한 이 계정의 로그인 정보와 일정 캐시를 지웁니다.\n(구글 캘린더의 일정은 지워지지 않습니다.)",
                "계정 빼기", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        IsEnabled = false;
        try
        {
            await _hub.RemoveAccountAsync(slot);
        }
        catch (Exception ex)
        {
            AppLog.Error("계정 빼기 실패", ex);
        }
        IsEnabled = true;
        _onSignedOut();
        Refresh();
    }

    private void OpenBrowser(string url)
    {
        // 로그에는 URL을 남기지 않음 (client_id 포함)
        Dispatcher.Invoke(() =>
        {
            _authUrl = url;
            Refresh();
        });
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Warn($"브라우저 열기 실패 ({ex.GetType().Name})");
            Dispatcher.Invoke(() => MessageBox.Show(this, "브라우저를 열지 못했습니다.\n[로그인 주소 복사]를 누른 뒤 브라우저 주소창에 붙여넣으세요.", "로그인"));
        }
    }

    private void OnCopyUrl(object sender, RoutedEventArgs e)
    {
        if (_authUrl is null) return;
        try { Clipboard.SetText(_authUrl); } catch (Exception ex) { AppLog.Warn($"클립보드 실패 ({ex.GetType().Name})"); }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
