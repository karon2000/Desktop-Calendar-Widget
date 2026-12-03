using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using DesktopCalendarWidget.Core.Domain;
using DesktopCalendarWidget.Core.Settings;
using DesktopCalendarWidget.Core.Tasks;

namespace DesktopCalendarWidget.ViewModels;

/// <summary>할 일 옆 패널 (설계 문서 §1.5)</summary>
public sealed partial class TaskPanelViewModel : ObservableObject
{
    private readonly TaskPanelSettings _settings;
    private readonly Action _saveSettings;
    private IReadOnlyList<TaskItem> _allTasks = Array.Empty<TaskItem>();

    public ObservableCollection<TaskListOption> Lists { get; } = new();
    public ObservableCollection<TaskGroupViewModel> Groups { get; } = new();

    [ObservableProperty]
    private TaskListOption? _selectedList;

    public TaskPanelViewModel(TaskPanelSettings settings, Action saveSettings)
    {
        _settings = settings;
        _saveSettings = saveSettings;
    }

    partial void OnSelectedListChanged(TaskListOption? value)
    {
        if (value is null) return;
        if (_settings.SelectedListId != value.Id)
        {
            _settings.SelectedListId = value.Id;
            _saveSettings();
        }
        Rebuild();
    }

    public void Update(IReadOnlyList<TaskListInfo> lists, IReadOnlyList<TaskItem> tasks, string taskColorHex)
    {
        _allTasks = tasks;
        TaskColor = DayItemViewModel.BrushFor(taskColorHex);

        var options = new List<TaskListOption> { new("all", "전체") };
        options.AddRange(lists.Select(l => new TaskListOption(l.Id, l.Name)));
        if (!options.Select(o => o.Id).SequenceEqual(Lists.Select(o => o.Id)))
        {
            Lists.Clear();
            foreach (var o in options) Lists.Add(o);
        }

        var wanted = Lists.FirstOrDefault(o => o.Id == _settings.SelectedListId) ?? Lists[0];
        if (!ReferenceEquals(wanted, SelectedList)) SelectedList = wanted; // Rebuild 호출됨
        else Rebuild();
    }

    public System.Windows.Media.Brush TaskColor { get; private set; } = System.Windows.Media.Brushes.LightGray;

    private void Rebuild()
    {
        string listId = SelectedList?.Id ?? "all";
        var tasks = listId == "all" ? _allTasks : _allTasks.Where(t => t.ListId == listId).ToList();
        var groups = TaskGrouper.Group(tasks, DateOnly.FromDateTime(DateTime.Today), DateTime.Now);

        Groups.Clear();
        foreach (var g in groups)
        {
            bool collapsed = _settings.CollapsedGroups.Contains(g.Kind.ToString());
            Groups.Add(new TaskGroupViewModel(g, !collapsed, TaskColor, OnExpandedChanged));
        }
    }

    private void OnExpandedChanged(TaskGroupKind kind, bool expanded)
    {
        string key = kind.ToString();
        _settings.CollapsedGroups.Remove(key);
        if (!expanded) _settings.CollapsedGroups.Add(key);
        _saveSettings();
    }
}

public sealed record TaskListOption(string Id, string Name)
{
    public override string ToString() => Name;
}

public sealed partial class TaskGroupViewModel : ObservableObject
{
    private readonly Action<TaskGroupKind, bool> _onExpandedChanged;

    public TaskGroupViewModel(TaskGroup group, bool expanded, System.Windows.Media.Brush bar, Action<TaskGroupKind, bool> onExpandedChanged)
    {
        Kind = group.Kind;
        Header = $"{group.Title} ({group.Items.Count})";
        Items = group.Items.Select(t => new TaskRowViewModel(t, bar)).ToList();
        _isExpanded = expanded;
        _onExpandedChanged = onExpandedChanged;
    }

    public TaskGroupKind Kind { get; }
    public string Header { get; }
    public IReadOnlyList<TaskRowViewModel> Items { get; }
    public bool IsEmpty => Items.Count == 0;

    [ObservableProperty]
    private bool _isExpanded;

    partial void OnIsExpandedChanged(bool value) => _onExpandedChanged(Kind, value);
}

public sealed class TaskRowViewModel
{
    public TaskRowViewModel(TaskItem task, System.Windows.Media.Brush bar)
    {
        Task = task;
        Bar = bar;
    }

    public TaskItem Task { get; }
    public System.Windows.Media.Brush Bar { get; }
    public string Check => Task.IsCompleted ? "☑" : "☐";
    public string Title => Task.Title;
    public bool IsCompleted => Task.IsCompleted;

    public string DueText
    {
        get
        {
            if (Task.Due is not { } d) return "";
            DateOnly today = DateOnly.FromDateTime(DateTime.Today);
            return d.Year == today.Year ? $"{d.Month}/{d.Day}" : $"{d.Year}/{d.Month}/{d.Day}";
        }
    }
}
