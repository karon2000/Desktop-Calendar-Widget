using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using DesktopCalendarWidget.Core.Domain;
using DesktopCalendarWidget.Core.Editing;
using DesktopCalendarWidget.Core.Google;
using DesktopCalendarWidget.Infrastructure;

namespace DesktopCalendarWidget.Views;

/// <summary>할 일 등록·수정·삭제: 제목, 목록, 마감일(날짜만 — API 제약), 메모. 완료 전환은 칸·패널의 ☐에서 바로.</summary>
public partial class TaskEditorWindow : Window
{
    /// <summary>목록 ID → 그 목록의 계정 편집기</summary>
    private readonly Func<string, CalendarEditor> _editorFor;
    private readonly TaskItem? _task;
    private bool _busy;

    internal TaskEditorWindow(Func<string, CalendarEditor> editorFor, TaskItem? task, DateOnly? due, IReadOnlyList<TaskListInfo> lists, string defaultListId)
    {
        InitializeComponent();
        _editorFor = editorFor;
        _task = task;
        Title = task is null ? "새 할 일" : "할 일 수정";
        DeleteButton.Visibility = task is null ? Visibility.Collapsed : Visibility.Visible;

        ListCombo.ItemsSource = lists;
        string listId = task?.ListId ?? defaultListId;
        ListCombo.SelectedItem = lists.FirstOrDefault(l => l.Id == listId) ?? lists.FirstOrDefault();

        TitleBox.Text = task?.Title ?? "";
        NotesBox.Text = task?.Notes ?? "";
        DateOnly? d = task is null ? due : task.Due;
        HasDueBox.IsChecked = d is not null;
        DueDate.SelectedDate = (d ?? DateOnly.FromDateTime(DateTime.Today)).ToDateTime(TimeOnly.MinValue);
        DueDate.IsEnabled = d is not null;
        Loaded += (_, _) => { TitleBox.Focus(); TitleBox.SelectAll(); };
    }

    private void OnHasDueChanged(object sender, RoutedEventArgs e) => DueDate.IsEnabled = HasDueBox.IsChecked == true;

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (ListCombo.SelectedItem is not TaskListInfo list)
        {
            MessageBox.Show(this, "할 일 목록이 없습니다. 동기화 후 다시 시도하세요.", "할 일");
            return;
        }
        var draft = new TaskDraft
        {
            Title = TitleBox.Text,
            ListId = list.Id,
            Due = HasDueBox.IsChecked == true && DueDate.SelectedDate is { } dd ? DateOnly.FromDateTime(dd) : null,
            Notes = string.IsNullOrWhiteSpace(NotesBox.Text) ? null : NotesBox.Text,
        };
        if (draft.Validate() is { } error)
        {
            MessageBox.Show(this, error, "할 일", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        await Run(() => _editorFor(_task?.ListId ?? draft.ListId).SaveTaskAsync(_task, draft), "저장");
    }

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        if (_busy || _task is null) return;
        if (MessageBox.Show(this, "이 할 일을 삭제할까요?", "할 일 삭제", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        await Run(() => _editorFor(_task!.ListId).DeleteTaskAsync(_task), "삭제");
    }

    private async System.Threading.Tasks.Task Run(Func<System.Threading.Tasks.Task> action, string what)
    {
        _busy = true;
        IsEnabled = false;
        Cursor = Cursors.Wait;
        try
        {
            await action();
            Close();
        }
        catch (OfflineException)
        {
            MessageBox.Show(this, $"오프라인 상태라 {what}하지 못했습니다.", "할 일", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (AuthRequiredException ex)
        {
            MessageBox.Show(this, ex.Message, "할 일", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (GoogleApiException ex)
        {
            AppLog.Warn($"할 일 {what} 실패: {ex.StatusCode} {ex.Reason}");
            MessageBox.Show(this, $"구글 서버 오류로 {what}하지 못했습니다 ({ex.StatusCode}).", "할 일", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            AppLog.Error($"할 일 {what} 실패", ex);
            MessageBox.Show(this, $"{what}하지 못했습니다. 로그를 확인하세요.", "할 일", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _busy = false;
            IsEnabled = true;
            Cursor = null;
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();
}
