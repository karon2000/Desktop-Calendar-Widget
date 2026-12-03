using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using DesktopCalendarWidget.Core.Google;
using DesktopCalendarWidget.Core.Sync;
using DesktopCalendarWidget.Infrastructure;
using Microsoft.Win32;

namespace DesktopCalendarWidget.Views;

/// <summary>④ 계정: OAuth 클라이언트 등록, 로그인·로그아웃, 표시할 캘린더·할 일 목록</summary>
public partial class AccountWindow : Window
{
    private readonly GoogleAccount _account;
    private readonly SyncEngine _engine;
    private readonly Action _saveSettings;
    private readonly Action _onSignedIn;
    private readonly Action _onSignedOut;
    private readonly Action _onVisibilityChanged;
    private CancellationTokenSource? _signInCts;
    private bool _visibilityChanged;
    private string? _listsKey;
    private string? _authUrl;

    internal AccountWindow(GoogleAccount account, SyncEngine engine, Action saveSettings,
        Action onSignedIn, Action onSignedOut, Action onVisibilityChanged)
    {
        InitializeComponent();
        _account = account;
        _engine = engine;
        _saveSettings = saveSettings;
        _onSignedIn = onSignedIn;
        _onSignedOut = onSignedOut;
        _onVisibilityChanged = onVisibilityChanged;

        _engine.Changed += OnEngineChanged;
        Closed += (_, _) =>
        {
            _engine.Changed -= OnEngineChanged;
            _signInCts?.Cancel();
            if (_visibilityChanged) _onVisibilityChanged();
        };
        Refresh();
    }

    private void OnEngineChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(RefreshLists);

    // ------------------------------------------------------------------ 화면

    private void Refresh()
    {
        bool signingIn = _signInCts is not null;

        ClientStatus.Text = _account.Client is { } c
            ? $"✔ 설정됨 ({c.ShortId})"
            : "설정되지 않았습니다. 먼저 파일을 선택하세요 (가이드: docs/03-google-setup.md).";
        ChooseClientButton.Content = _account.HasClient ? "다른 파일 선택…" : "파일 선택…";
        ChooseClientButton.IsEnabled = !signingIn;

        LoginStatus.Text = signingIn ? "브라우저에서 로그인을 계속하세요… (5분 안에)"
            : _account.IsSignedIn ? $"✔ 로그인됨{(_account.AccountName is { } n ? $": {n}" : "")}"
            : _account.HasClient ? "로그인하지 않았습니다." : "1단계를 먼저 하세요.";
        SignInButton.IsEnabled = _account.HasClient && !signingIn;
        SignInButton.Content = _account.IsSignedIn ? "다시 로그인" : "로그인";
        SignInButton.Visibility = signingIn ? Visibility.Collapsed : Visibility.Visible;
        CancelSignInButton.Visibility = signingIn ? Visibility.Visible : Visibility.Collapsed;
        CopyUrlButton.Visibility = signingIn && _authUrl is not null ? Visibility.Visible : Visibility.Collapsed;
        SignOutButton.Visibility = _account.IsSignedIn && !signingIn ? Visibility.Visible : Visibility.Collapsed;

        var missing = _account.MissingScopes;
        ScopeWarning.Visibility = missing.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ScopeWarning.Text = "허용하지 않은 권한이 있습니다: " + string.Join(", ", missing.Select(GoogleScopes.Describe)) +
                            "\n일부 기능이 동작하지 않습니다. [다시 로그인]에서 모든 항목에 체크하세요.";

        RefreshLists();
    }

    private void RefreshLists()
    {
        ListsPanel.Visibility = _account.IsSignedIn ? Visibility.Visible : Visibility.Collapsed;
        var calendars = _engine.AllCalendars;
        // 체크할 때마다 목록을 새로 만들면 깜박이므로, 캘린더·목록 구성이 바뀐 경우에만
        string key = string.Join("|", calendars.Select(c => c.Info.Id + c.Info.Name + c.Info.ColorHex)) + "#" +
                     string.Join("|", _engine.AllTaskLists.Select(l => l.Id + l.Name));
        if (key == _listsKey) return;
        _listsKey = key;
        CalendarsEmpty.Visibility = calendars.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CalendarList.ItemsSource = calendars.Select(c => new Row(
            c.Info.Name,
            c.Info.IsPrimary ? "(기본)" : c.Info.CanWrite ? "" : "(읽기 전용)",
            Brush(c.Info.ColorHex),
            _engine.IsCalendarVisible(c.Info.Id),
            v => { _engine.SetCalendarVisible(c.Info.Id, v); Changed(); })).ToList();
        TaskListList.ItemsSource = _engine.AllTaskLists.Select(l => new Row(
            l.Name, "", null,
            _engine.IsTaskListVisible(l.Id),
            v => { _engine.SetTaskListVisible(l.Id, v); Changed(); })).ToList();

        void Changed()
        {
            _visibilityChanged = true;
            _saveSettings();
        }
    }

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

        bool wasSignedIn = _account.IsSignedIn;
        _account.SetClient(client);
        if (wasSignedIn && !_account.IsSignedIn) _onSignedOut();   // 다른 클라이언트 → 로그인 해제됨
        Refresh();
    }

    private async void OnSignIn(object sender, RoutedEventArgs e)
    {
        _signInCts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        Refresh();
        try
        {
            var missing = await _account.SignInAsync(OpenBrowser, _signInCts.Token);
            _signInCts = null;
            _authUrl = null;
            Activate();
            _onSignedIn();
            if (missing.Count > 0)
                MessageBox.Show(this, "일부 권한을 허용하지 않았습니다:\n- " + string.Join("\n- ", missing.Select(GoogleScopes.Describe)) +
                                      "\n\n[다시 로그인]에서 모든 항목에 체크해 주세요.", "권한 부족", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (OperationCanceledException)
        {
            _signInCts = null;
            _authUrl = null;
        }
        catch (Exception ex) when (ex is AuthRequiredException or OfflineException or GoogleApiException)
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

    private async void OnSignOut(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "로그아웃하면 이 PC에 저장한 토큰과 일정 캐시를 지웁니다.\n계속할까요?", "로그아웃",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        SignOutButton.IsEnabled = false;
        await _account.SignOutAsync();
        SignOutButton.IsEnabled = true;
        _onSignedOut();
        Refresh();
    }

    private void OpenBrowser(string url)
    {
        // 로그에는 URL을 남기지 않음 (client_id 포함)
        _authUrl = url;
        Refresh();
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Warn($"브라우저 열기 실패 ({ex.GetType().Name})");
            MessageBox.Show(this, "브라우저를 열지 못했습니다.\n[로그인 주소 복사]를 누른 뒤 브라우저 주소창에 붙여넣으세요.", "로그인");
        }
    }

    private void OnCopyUrl(object sender, RoutedEventArgs e)
    {
        if (_authUrl is null) return;
        try { Clipboard.SetText(_authUrl); } catch (Exception ex) { AppLog.Warn($"클립보드 실패 ({ex.GetType().Name})"); }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    /// <summary>체크 상자 한 줄</summary>
    public sealed class Row : INotifyPropertyChanged
    {
        private readonly Action<bool> _apply;
        private bool _isVisible;

        public Row(string name, string note, Brush? brush, bool isVisible, Action<bool> apply)
        {
            Name = name;
            Note = note;
            Brush = brush;
            _isVisible = isVisible;
            _apply = apply;
        }

        public string Name { get; }
        public string Note { get; }
        public Brush? Brush { get; }

        public bool IsVisible
        {
            get => _isVisible;
            set
            {
                if (_isVisible == value) return;
                _isVisible = value;
                _apply(value);
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsVisible)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
