using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Calendar = System.Windows.Controls.Calendar;
using Forms = System.Windows.Forms;
using Path = System.IO.Path;

public sealed class SavedTaskFilter
{
    public string Name { get; set; }
    public string Category { get; set; }
    public string Project { get; set; }
    public string Tag { get; set; }
    public int MinimumPriority { get; set; }
}

public sealed class PlannerPreferences
{
    public List<SavedTaskFilter> Filters { get; set; }
}

internal sealed partial class DesktopTodoApp
{
    bool workspaceReady, historyReplaying, dragConsumed, closingWorkspace, hotkeyUnavailable;
    string mutationLabel = "修改日程";
    readonly PlanningHistory history = new PlanningHistory();
    readonly List<SavedTaskFilter> savedFilters = new List<SavedTaskFilter>();
    readonly ConditionalWeakTable<CalendarDayButton, object> calendarDropHooks = new ConditionalWeakTable<CalendarDayButton, object>();
    SavedTaskFilter activeFilter;

    Border auxPanel;
    StackPanel auxBody;
    TextBlock auxHeading, workspaceStatus, capsuleSummary;
    WrapPanel auxActions;
    Grid weekPanel;
    StackPanel weekBody;
    TextBlock weekHeading;
    DateTime weekStart;
    Button undoButton, redoButton, filterButton;
    ComboBox extraViews, filterPicker;

    TextBox editorProject, editorTags, editorEstimate, editorReviewer, editorReviewNotes;
    TextBox editorInterval, editorLimit, editorExceptions, editorChecklist, editorLinks;
    ComboBox editorPriority, editorRepeatBase;
    DatePicker editorDeadline, editorEnd, editorFollowUp, editorUntil;
    CheckBox editorUnscheduled;
    CheckBox[] weekdayChoices;

    StackPanel detailExtra;
    TextBox detailReviewerInput, detailReviewNotesInput;
    DatePicker detailFollowUpInput;

    Window capsule;
    double expandedWidth, expandedHeight;
    DispatcherTimer focusTimer;
    DateTime focusEnds;
    TimeSpan focusRemaining;
    bool focusPaused;

    Point dragStart;
    TaskItem dragTask;
    List<string> lastReminderIds = new List<string>();
    bool lastBalloonIsFollowUp;

    const int QuickHotkeyId = 0x4c55;

    [DllImport("user32.dll")]
    static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    static extern bool UnregisterHotKey(IntPtr window, int id);

    TextBlock CopyText(string text, double size = 12, string color = "TextPrimaryBrush")
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = size,
            TextWrapping = TextWrapping.Wrap
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, color);
        return block;
    }

    Button ActionButton(string text, Action action, bool primary = false)
    {
        var button = new Button
        {
            Content = text,
            Style = (Style)window.FindResource(primary ? "PrimaryButton" : "IconButton"),
            FontSize = 12,
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 6, 6)
        };
        button.Click += delegate { action(); };
        return button;
    }

    TextBox Input(string text = "", bool multiline = false)
    {
        return new TextBox
        {
            Text = text ?? "",
            Padding = new Thickness(10, 8, 10, 8),
            FontSize = 12,
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MinHeight = multiline ? 68 : 34
        };
    }

    Border InputFrame(UIElement child)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Child = child
        };
        border.SetResourceReference(Border.BackgroundProperty, "InputBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        return border;
    }

    ComboBox Choices(params string[] values)
    {
        var combo = new ComboBox { MinHeight = 34 };
        foreach (string value in values)
        {
            combo.Items.Add(new ComboBoxItem { Content = value });
        }
        combo.SelectedIndex = 0;
        combo.DropDownOpened += delegate { AnimateDropdown(combo); };
        return combo;
    }

    DatePicker DateInput()
    {
        var picker = new DatePicker
        {
            CalendarStyle = (Style)window.FindResource("ModernCalendar"),
            MinHeight = 34,
            Language = System.Windows.Markup.XmlLanguage.GetLanguage("zh-CN")
        };
        picker.CalendarOpened += delegate
        {
            window.Dispatcher.BeginInvoke(new Action(delegate { StyleExtraDatePicker(picker); }), DispatcherPriority.Loaded);
        };
        return picker;
    }

    void StyleExtraDatePicker(DatePicker picker)
    {
        picker.ApplyTemplate();
        var popup = picker.Template.FindName("PART_Popup", picker) as Popup;
        if (popup == null)
        {
            return;
        }
        var existing = popup.Child as Border;
        if (existing != null && Convert.ToString(existing.Tag) == "PlannerDatePopup")
        {
            return;
        }
        var calendar = popup.Child as Calendar;
        if (calendar == null)
        {
            return;
        }

        popup.Child = null;
        calendar.Style = (Style)window.FindResource("ModernCalendar");
        var body = new StackPanel();
        body.Children.Add(calendar);

        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ActionButton("清除日期", delegate
        {
            picker.SelectedDate = null;
            picker.IsDropDownOpen = false;
        }));
        buttons.Children.Add(ActionButton("今天", delegate
        {
            picker.SelectedDate = DateTime.Today;
            picker.IsDropDownOpen = false;
        }));
        body.Children.Add(buttons);

        var shell = InputFrame(body);
        RenderOptions.SetClearTypeHint(shell, ClearTypeHint.Enabled);
        ApplyTextMode(shell);
        shell.Tag = "PlannerDatePopup";
        shell.Padding = new Thickness(8);
        shell.CornerRadius = new CornerRadius(15);
        shell.SetResourceReference(Border.BackgroundProperty, "PopupSurfaceBrush");
        popup.Child = shell;
    }

    void AddField(Panel parent, string label, UIElement input, string hint = null)
    {
        var caption = CopyText(label, 11, "TextSecondaryBrush");
        caption.Margin = new Thickness(0, 12, 0, 5);
        parent.Children.Add(caption);
        AutomationProperties.SetName(input, label);
        parent.Children.Add(input is TextBox ? InputFrame(input) : input);
        if (hint != null)
        {
            var helper = CopyText(hint, 11, "TextSecondaryBrush");
            helper.Margin = new Thickness(1, 5, 0, 0);
            parent.Children.Add(helper);
        }
    }

    void AddPair(Panel parent, string labelA, UIElement a, string labelB, UIElement b)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());

        var left = new StackPanel();
        var right = new StackPanel();
        AddField(left, labelA, a);
        AddField(right, labelB, b);
        Grid.SetColumn(right, 2);
        grid.Children.Add(left);
        grid.Children.Add(right);
        parent.Children.Add(grid);
    }

    Expander Section(Panel parent, string title, bool expanded = false)
    {
        var expander = new Expander
        {
            Header = title,
            IsExpanded = expanded,
            Margin = new Thickness(0, 16, 0, 0),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Style = (Style)window.FindResource("PlannerExpander")
        };
        var body = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
        body.SetValue(System.Windows.Documents.TextElement.FontWeightProperty, FontWeights.Normal);
        expander.Content = body;
        parent.Children.Add(expander);
        return expander;
    }

    IEnumerable<Border> AllPanels()
    {
        return new[] { editorPanel, detailsPanel, settingsPanel, auxPanel }.Where(x => x != null);
    }

    internal void ClearDragState()
    {
        dragTask = null;
        dragStart = new Point();
    }

    void InitializeWorkspace()
    {
        foreach (TaskItem task in tasks)
        {
            PlanningRules.Normalize(task);
        }

        BuildAuxiliaryPanel();
        BuildEditorExtras();
        detailExtra = Find<StackPanel>("DetailExtras");
        BuildWorkspaceToolbar();
        BuildWeekPanel();

        string preferences = Path.Combine(folder, "planner-settings.json");
        try
        {
            if (File.Exists(preferences))
            {
                var pref = json.Deserialize<PlannerPreferences>(File.ReadAllText(preferences, Encoding.UTF8));
                if (pref != null && pref.Filters != null)
                {
                    savedFilters.AddRange(pref.Filters.Where(x => x != null && !String.IsNullOrWhiteSpace(x.Name)));
                }
            }
        }
        catch (Exception ex)
        {
            Log(ex);
        }

        RefreshFilterPicker();
        history.Reset(SerializeTasks());
        workspaceReady = true;

        Find<Button>("WorkspaceTools").Click += delegate { ShowViews(); };
        Find<Button>("DetailSaveReview").Click += delegate { SaveDetailFollowUp(true); };
        window.PreviewKeyDown += WorkspaceKeys;
        window.PreviewMouseLeftButtonUp += delegate { ClearDragState(); };
        window.Deactivated += delegate { ClearDragState(); };

        window.SourceInitialized += delegate
        {
            if (!selfTest)
            {
                bool registered = RegisterHotKey(
                    new WindowInteropHelper(window).Handle,
                    QuickHotkeyId,
                    0x4000 | 0x0002 | 0x0001,
                    0x4e);
                if (!registered)
                {
                    hotkeyUnavailable = true;
                    workspaceStatus.ToolTip = "全局快捷键 Ctrl+Alt+N 已被占用；窗口内可用 Ctrl+N 快速添加。";
                    workspaceStatus.Text = "全局快捷键不可用 · 窗口内 Ctrl+N 快速录入";
                }
            }
            ClampToScreen();
        };

        window.SizeChanged += delegate
        {
            if (mode == "Week")
            {
                RenderWeek();
            }
        };

        window.Closing += delegate
        {
            closingWorkspace = true;
            if (focusTimer != null) focusTimer.Stop();
            if (capsule != null) capsule.Close();
            if (!selfTest)
            {
                UnregisterHotKey(new WindowInteropHelper(window).Handle, QuickHotkeyId);
            }
        };

        HookTaskDrag(taskList);
        HookTaskDrag(dayList);
        taskList.AllowDrop = true;
        taskList.Drop += DropOnTask;
        RefreshWorkspace();
    }

    void BuildWorkspaceToolbar()
    {
        agendaPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        agendaPanel.RowDefinitions.Add(new RowDefinition());
        foreach (UIElement child in agendaPanel.Children)
        {
            Grid.SetRow(child, 1);
        }

        var toolbar = new StackPanel { Margin = new Thickness(2, 0, 2, 10) };
        var actions = new WrapPanel();
        actions.Children.Add(ActionButton("快速添加", ShowQuickAdd));
        undoButton = ActionButton("撤销", delegate { ReplayHistory(false); });
        redoButton = ActionButton("重做", delegate { ReplayHistory(true); });
        actions.Children.Add(undoButton);
        actions.Children.Add(redoButton);

        extraViews = Choices("更多视图", "周计划", "即将到期", "已逾期", "收集箱", "今日专注", "回收站", "数据与备份");
        extraViews.Width = 112;
        extraViews.Margin = new Thickness(0, 0, 6, 6);
        extraViews.SelectionChanged += delegate
        {
            int n = extraViews.SelectedIndex;
            if (n <= 0)
            {
                return;
            }
            extraViews.SelectedIndex = 0;
            if (n == 7)
            {
                ShowDataCenter();
            }
            else
            {
                SetMode(new[] { "", "Week", "Upcoming", "Overdue", "Inbox", "Focus", "Recycle" }[n]);
            }
        };
        actions.Children.Add(extraViews);
        toolbar.Children.Add(actions);

        var filters = new Grid();
        filters.ColumnDefinitions.Add(new ColumnDefinition());
        filters.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        filterPicker = Choices("全部任务");
        filterPicker.MinHeight = 30;
        filterPicker.Margin = new Thickness(0, 0, 6, 0);
        filterPicker.SelectionChanged += delegate
        {
            int i = filterPicker.SelectedIndex;
            activeFilter = i <= 0 ? null
                : i == 1 ? new SavedTaskFilter { Category = "工作" }
                : i == 2 ? new SavedTaskFilter { MinimumPriority = 3 }
                : i >= 3 && i - 3 < savedFilters.Count ? savedFilters[i - 3]
                : null;
            UpdateFilterButtonLabel();
            if (workspaceReady)
            {
                view.Refresh();
                UpdateSummary();
                RefreshWorkspace();
            }
        };

        filterButton = ActionButton("筛选…", ShowFilters);
        filterButton.Margin = new Thickness(0);
        Grid.SetColumn(filterButton, 1);
        filters.Children.Add(filterPicker);
        filters.Children.Add(filterButton);
        toolbar.Children.Add(filters);

        workspaceStatus = CopyText("Ctrl+N 快速录入 · 拖动卡片排序", 10.5, "TextSecondaryBrush");
        workspaceStatus.Margin = new Thickness(1, 7, 0, 0);
        toolbar.Children.Add(workspaceStatus);
        agendaPanel.Children.Add(toolbar);
    }

    void UpdateFilterButtonLabel()
    {
        if (filterButton == null)
        {
            return;
        }
        bool customActive = activeFilter != null && String.IsNullOrWhiteSpace(activeFilter.Name) && filterPicker != null && filterPicker.SelectedIndex == 0;
        filterButton.Content = customActive ? "筛选中…" : "筛选…";
    }

    bool TryRecoverAtStartup()
    {
        foreach (string backup in BackupVault.List(taskPath))
        {
            List<TaskItem> candidate;
            try
            {
                candidate = TaskStorage.Read(backup);
            }
            catch
            {
                continue;
            }

            if (MessageBox.Show(
                "当前日程文件无法读取。找到 " + File.GetLastWriteTime(backup).ToString("yyyy-MM-dd HH:mm") + " 的备份（" + candidate.Count + " 项）。\n是否保留当前损坏文件并恢复这个备份？",
                "恢复日程",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                return false;
            }

            string preserved = Path.Combine(
                BackupVault.DirectoryFor(taskPath),
                "unreadable-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture) + ".json");
            Directory.CreateDirectory(BackupVault.DirectoryFor(taskPath));
            File.Copy(taskPath, preserved, false);
            TaskStorage.Write(taskPath, candidate);
            tasks = new ObservableCollection<TaskItem>(candidate);
            foreach (TaskItem task in tasks)
            {
                task.PropertyChanged += Changed;
            }
            return true;
        }
        return false;
    }

    void RefreshFilterPicker()
    {
        if (filterPicker == null)
        {
            return;
        }
        filterPicker.Items.Clear();
        foreach (string label in new[] { "全部任务", "仅工作", "高优先级" }.Concat(savedFilters.Select(x => x.Name)))
        {
            filterPicker.Items.Add(new ComboBoxItem { Content = label });
        }
        filterPicker.SelectedIndex = 0;
    }

    bool MatchesWorkspaceQuery(TaskItem task)
    {
        string q = (searchBox.Text ?? "").Trim();
        if (q.Length > 0
            && !Has(task.Title, q)
            && !Has(task.Notes, q)
            && !Has(task.Location, q)
            && !Has(task.Project, q)
            && !Has(task.Tags, q)
            && !Has(task.Reviewer, q))
        {
            return false;
        }

        if (activeFilter != null)
        {
            if (!String.IsNullOrWhiteSpace(activeFilter.Category) && task.Category != activeFilter.Category) return false;
            if (!String.IsNullOrWhiteSpace(activeFilter.Project) && !Has(task.Project, activeFilter.Project)) return false;
            if (!String.IsNullOrWhiteSpace(activeFilter.Tag) && !Has(task.Tags, activeFilter.Tag)) return false;
            if (task.Priority < activeFilter.MinimumPriority) return false;
        }

        return true;
    }

    bool FilterWorkspace(TaskItem task)
    {
        if (!MatchesWorkspaceQuery(task)) return false;
        if (mode == "Recycle") return task.IsDeleted;
        if (task.IsDeleted) return false;
        if (mode == "Review") return task.IsAwaitingReview;
        if (mode == "Completed") return task.IsDone;
        if (task.IsDone || task.IsAwaitingReview) return false;
        if (mode == "Inbox") return task.Unscheduled;
        if (mode == "Overdue") return PlanningRules.IsDateBefore(task.DeadlineDate, DateTime.Today);
        if (mode == "Upcoming")
        {
            return PlanningRules.IsDateBefore(task.DeadlineDate, DateTime.Today.AddDays(8))
                && !PlanningRules.IsDateBefore(task.DeadlineDate, DateTime.Today);
        }
        if (mode == "Today")
        {
            return PlanningRules.Occurs(task, DateTime.Today)
                || task.DeadlineDate == DateTime.Today.ToString("yyyy-MM-dd");
        }
        if (mode == "Focus")
        {
            return PlanningRules.Occurs(task, DateTime.Today)
                || task.Priority >= 3
                || PlanningRules.IsDateBefore(task.DeadlineDate, DateTime.Today.AddDays(1));
        }
        return !task.Unscheduled;
    }

    void StampState(TaskItem task)
    {
        string now = DateTime.Now.ToString("o");
        if (task.IsAwaitingReview)
        {
            if (String.IsNullOrEmpty(task.ExecutedAt)) task.ExecutedAt = now;
            if (String.IsNullOrEmpty(task.SubmittedAt)) task.SubmittedAt = now;
            task.CompletedAt = "";
        }
        else if (task.IsDone)
        {
            if (String.IsNullOrEmpty(task.ExecutedAt)) task.ExecutedAt = now;
            task.CompletedAt = now;
        }
        else
        {
            task.CompletedAt = "";
            task.SubmittedAt = "";
            task.FollowUpNotified = "";
        }
        task.RefreshPlanning();
    }

    string SerializeTasks()
    {
        return json.Serialize(tasks.ToList());
    }

    void RecordHistory()
    {
        if (!workspaceReady || historyReplaying)
        {
            return;
        }
        history.Record(SerializeTasks(), mutationLabel);
        mutationLabel = "修改日程";
        RefreshHistoryButtons();
    }

    void RefreshHistoryButtons()
    {
        if (undoButton == null)
        {
            return;
        }
        undoButton.IsEnabled = history.CanUndo;
        redoButton.IsEnabled = history.CanRedo;
        undoButton.ToolTip = history.CanUndo ? "撤销：" + history.UndoLabel + "（Ctrl+Z）" : "没有可撤销操作";
    }

    void ReplayHistory(bool redo)
    {
        string value = redo ? history.Redo() : history.Undo();
        if (value == null)
        {
            return;
        }
        historyReplaying = true;
        try
        {
            ReplaceInMemory(json.Deserialize<List<TaskItem>>(value));
            tasksDirty = true;
            SaveTasks();
            HideOverlays();
            RefreshWorkspace();
        }
        finally
        {
            historyReplaying = false;
            RefreshHistoryButtons();
        }
    }

    void ReplaceInMemory(IEnumerable<TaskItem> replacements)
    {
        loading = true;
        try
        {
            foreach (var task in tasks)
            {
                task.PropertyChanged -= Changed;
            }
            tasks.Clear();
            foreach (var task in replacements)
            {
                PlanningRules.Normalize(task);
                task.PropertyChanged += Changed;
                tasks.Add(task);
            }
        }
        finally
        {
            loading = false;
        }
        view.Refresh();
        RefreshDay();
        UpdateSummary();
    }

    void DeleteOrRestore(TaskItem task)
    {
        task.DeletedAt = task.IsDeleted ? "" : DateTime.Now.ToString("o");
        task.RefreshPlanning();
        mutationLabel = task.IsDeleted ? "移入回收站" : "恢复日程";
        tasksDirty = true;
        SaveTasks();
        view.Refresh();
        RefreshDay();
        UpdateSummary();
        RefreshWorkspace();
    }

    void RefreshWorkspace()
    {
        if (!workspaceReady)
        {
            return;
        }
        RefreshHistoryButtons();
        if (mode == "Week")
        {
            RenderWeek();
        }
        if (mode == "Calendar")
        {
            RefreshDay();
        }
        if (workspaceStatus != null && focusTimer == null)
        {
            workspaceStatus.Text = hotkeyUnavailable
                ? "全局快捷键不可用 · 窗口内 Ctrl+N 快速录入"
                : mode == "Review" ? "等待确认的工作集中在这里；点开详情记录跟进。"
                : mode == "Recycle" ? "删除的日程保留在此；点击卡片右侧恢复。"
                : mode == "Focus" ? "今天安排、逾期与高优先级任务；一次专注一件事。"
                : "Ctrl+N 快速录入 · 拖动卡片排序 · Ctrl+Z 撤销";
        }
    }

    void ApplyWorkspaceMode()
    {
        if (!workspaceReady)
        {
            return;
        }
        weekPanel.Visibility = mode == "Week" ? Visibility.Visible : Visibility.Collapsed;
        if (mode == "Week")
        {
            agendaPanel.Visibility = Visibility.Collapsed;
        }
        bool standard = new[] { "Agenda", "Today", "Calendar", "Review", "Completed" }.Contains(mode);
        activeTabPill.Visibility = standard ? Visibility.Visible : Visibility.Collapsed;
        if (mode == "Week")
        {
            RenderWeek();
        }
        RefreshWorkspace();
    }

    string WorkspaceTitle()
    {
        switch (mode)
        {
            case "Week": return "一周计划";
            case "Upcoming": return "即将到期";
            case "Overdue": return "已逾期";
            case "Inbox": return "收集箱";
            case "Focus": return "今日专注";
            case "Recycle": return "回收站";
            default: return null;
        }
    }

    void BuildAuxiliaryPanel()
    {
        auxPanel = new Border
        {
            Visibility = Visibility.Collapsed,
            CornerRadius = new CornerRadius(17),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(18)
        };
        auxPanel.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        auxPanel.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        Panel.SetZIndex(auxPanel, 35);

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var close = ActionButton("关闭", delegate { CloseOverlay(auxPanel); });
        DockPanel.SetDock(close, Dock.Right);
        top.Children.Add(close);
        auxHeading = CopyText("", 19);
        auxHeading.FontWeight = FontWeights.SemiBold;
        top.Children.Add(auxHeading);
        grid.Children.Add(top);

        auxBody = new StackPanel { Margin = new Thickness(0, 0, 7, 0) };
        var scroll = new ScrollViewer
        {
            Content = auxBody,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(scroll, 1);
        grid.Children.Add(scroll);

        auxActions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        Grid.SetRow(auxActions, 2);
        grid.Children.Add(auxActions);

        auxPanel.Child = grid;
        RenderOptions.SetClearTypeHint(auxPanel, ClearTypeHint.Enabled);
        ((Grid)agendaPanel.Parent).Children.Add(auxPanel);
    }

    void OpenAux(string heading)
    {
        HideOverlays();
        auxHeading.Text = heading;
        auxBody.Children.Clear();
        auxActions.Children.Clear();
        OpenOverlay(auxPanel, false);
    }

    void ShowQuickAdd()
    {
        RestoreWorkspace();
        OpenAux("快速添加");
        auxBody.Children.Add(CopyText("一行一项。可输入“明天下午3点 提交方案 #工作”；先预览，再添加。", 12, "TextSecondaryBrush"));

        var input = Input("", true);
        input.MinHeight = 100;
        AddField(auxBody, "任务或多行清单", input);

        var preview = new StackPanel();
        AddField(auxBody, "识别预览", preview);

        var inbox = new CheckBox
        {
            Content = "未填写日期的任务放入收集箱",
            IsChecked = true,
            Margin = new Thickness(0, 12, 0, 0)
        };
        inbox.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        auxBody.Children.Add(inbox);

        Action render = delegate
        {
            preview.Children.Clear();
            foreach (var draft in QuickLines(input.Text).Take(100))
            {
                string scheduleText = draft.HasDate
                    ? draft.Date + (draft.Time.Length > 0 ? "  " + draft.Time : "")
                    : (inbox.IsChecked == true ? "收集箱 / 未安排" : draft.Date + " · 全天");
                var line = CopyText(
                    draft.Title + "\n" + scheduleText + " · " + draft.Category + (draft.Repeat != "不重复" ? " · " + draft.Repeat : ""),
                    12);
                line.Margin = new Thickness(0, 0, 0, 10);
                preview.Children.Add(line);
            }
        };

        inbox.Checked += delegate { render(); };
        inbox.Unchecked += delegate { render(); };
        input.TextChanged += delegate { render(); };

        auxActions.Children.Add(ActionButton("确认添加", delegate
        {
            var drafts = QuickLines(input.Text).ToList();
            if (drafts.Count == 0)
            {
                auxHeading.Text = "请先输入任务";
                return;
            }
            if (drafts.Count > 200)
            {
                auxHeading.Text = "一次最多添加 200 项，请分批添加";
                return;
            }

            foreach (var draft in drafts)
            {
                var task = new TaskItem
                {
                    Title = draft.Title,
                    DueDate = draft.Date,
                    DueTime = draft.Time,
                    Category = draft.Category,
                    Repeat = draft.Repeat,
                    RepeatWeekdays = draft.Weekdays,
                    Unscheduled = !draft.HasDate && inbox.IsChecked == true
                };
                PlanningRules.Normalize(task);
                task.PropertyChanged += Changed;
                tasks.Add(task);
            }

            mutationLabel = "快速添加 " + drafts.Count + " 项";
            tasksDirty = true;
            SaveTasks();
            CloseOverlay(auxPanel);
            SetMode(drafts.All(x => !x.HasDate) && inbox.IsChecked == true ? "Inbox" : "Agenda");
        }, true));

        input.Focus();
    }

    IEnumerable<QuickDraft> QuickLines(string text)
    {
        return (text ?? "")
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => QuickDraft.Parse(x.Trim().TrimStart('-', '*', '•', ' '), DateTime.Today))
            .Where(x => !String.IsNullOrWhiteSpace(x.Title));
    }

    void BuildEditorExtras()
    {
        var parent = Find<StackPanel>("EditorExtras");
        var dates = Find<StackPanel>("EditorDateExtras");

        editorUnscheduled = new CheckBox { Content = "暂不安排，放入收集箱", Margin = new Thickness(0, 10, 0, 0) };
        editorUnscheduled.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        dates.Children.Add(editorUnscheduled);

        editorDeadline = DateInput();
        editorEnd = DateInput();
        AddPair(dates, "截止日期（可留空）", editorDeadline, "跨日结束（可留空）", editorEnd);

        var organize = (StackPanel)Section(parent, "项目与优先级").Content;
        editorProject = Input();
        editorTags = Input();
        editorEstimate = Input();
        editorPriority = Choices("普通", "低", "中", "高");
        AddPair(organize, "项目", editorProject, "优先级", editorPriority);
        AddPair(organize, "标签（逗号分隔）", editorTags, "预计分钟", editorEstimate);

        var review = (StackPanel)Section(parent, "确认与跟进").Content;
        editorReviewer = Input();
        editorFollowUp = DateInput();
        editorReviewNotes = Input("", true);
        AddPair(review, "等待谁确认", editorReviewer, "下次跟进", editorFollowUp);
        AddField(review, "审核 / 跟进备注", editorReviewNotes);

        var recurrence = (StackPanel)Section(parent, "高级重复规则").Content;
        editorInterval = Input("1");
        editorRepeatBase = Choices("按原计划日期", "按最终完成日期");
        AddPair(recurrence, "每隔几个周期", editorInterval, "下次计算依据", editorRepeatBase);

        var week = new WrapPanel();
        weekdayChoices = new CheckBox[7];
        for (int i = 0; i < 7; i++)
        {
            weekdayChoices[i] = new CheckBox
            {
                Content = "一二三四五六日"[i].ToString(),
                Tag = (i + 1).ToString(),
                Margin = new Thickness(0, 3, 10, 3)
            };
            weekdayChoices[i].SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
            week.Children.Add(weekdayChoices[i]);
        }
        AddField(recurrence, "自定义周：选择星期", week);

        editorUntil = DateInput();
        editorLimit = Input();
        AddPair(recurrence, "重复截止（可留空）", editorUntil, "总次数（空为不限）", editorLimit);
        editorExceptions = Input();
        AddField(recurrence, "跳过日期", editorExceptions, "格式：2026-12-01,2026-12-02；工作日指周一至周五。");

        var context = (StackPanel)Section(parent, "子清单与关联资料").Content;
        editorChecklist = Input("", true);
        editorLinks = Input("", true);
        AddField(context, "子清单（一行一项）", editorChecklist, "已完成项写作 [x] 内容，未完成项写作 [ ] 内容。");
        AddField(context, "文件、文件夹或网页（一行一个）", editorLinks);
    }

    static void SetDate(DatePicker input, string value)
    {
        DateTime d;
        if (PlanningRules.TryDate(value, out d))
        {
            input.Text = "";
            input.SelectedDate = d;
            input.DisplayDate = d;
        }
        else
        {
            input.SelectedDate = null;
            input.Text = "";
        }
    }

    static string GetDate(DatePicker input)
    {
        return input.SelectedDate.HasValue ? input.SelectedDate.Value.ToString("yyyy-MM-dd") : "";
    }

    void LoadEditorExtras(TaskItem task)
    {
        if (editorProject == null)
        {
            return;
        }
        if (task != null)
        {
            PlanningRules.Normalize(task);
        }

        editorUnscheduled.IsChecked = task != null && task.Unscheduled;
        SetDate(editorDeadline, task == null ? null : task.DeadlineDate);
        SetDate(editorEnd, task == null ? null : task.EndDate);

        editorProject.Text = task == null ? "" : task.Project ?? "";
        editorTags.Text = task == null ? "" : task.Tags ?? "";
        editorEstimate.Text = task == null || task.EstimateMinutes == 0 ? "" : task.EstimateMinutes.ToString();
        editorPriority.SelectedIndex = task == null ? 0 : task.Priority;

        editorReviewer.Text = task == null ? "" : task.Reviewer ?? "";
        editorReviewNotes.Text = task == null ? "" : task.ReviewNotes ?? "";
        SetDate(editorFollowUp, task == null ? null : task.FollowUpDate);

        editorInterval.Text = task == null ? "1" : Math.Max(1, task.RepeatInterval).ToString();
        editorRepeatBase.SelectedIndex = task != null && task.RepeatFromCompletion ? 1 : 0;
        SetDate(editorUntil, task == null ? null : task.RepeatUntil);
        editorLimit.Text = task == null || task.RepeatLimit == 0 ? "" : task.RepeatLimit.ToString();
        editorExceptions.Text = task == null ? "" : task.RepeatExceptions ?? "";

        foreach (CheckBox check in weekdayChoices)
        {
            check.IsChecked = task != null && ("," + (task.RepeatWeekdays ?? "") + ",").Contains("," + check.Tag + ",");
        }

        editorChecklist.Text = task == null
            ? ""
            : String.Join(Environment.NewLine, task.Checklist.Select(x => (x.Done ? "[x] " : "[ ] ") + x.Text));
        editorLinks.Text = task == null ? "" : String.Join(Environment.NewLine, task.Links);
    }

    bool ValidateEditorExtras()
    {
        foreach (var picker in new[] { editDate, editorDeadline, editorEnd, editorFollowUp, editorUntil })
        {
            DateTime parsed;
            if (!String.IsNullOrWhiteSpace(picker.Text) && !DateTime.TryParse(picker.Text, out parsed))
            {
                return EditorProblem("日期无效，请从日历中选择有效日期");
            }
        }

        int n;
        if (!Int32.TryParse(editorInterval.Text, out n) || n < 1 || n > 365)
        {
            return EditorProblem("重复间隔应为 1–365 的整数");
        }
        if (editorLimit.Text.Trim().Length > 0 && (!Int32.TryParse(editorLimit.Text, out n) || n < 1 || n > 10000))
        {
            return EditorProblem("重复次数应为 1–10000 的整数");
        }
        if (editorEstimate.Text.Trim().Length > 0 && (!Int32.TryParse(editorEstimate.Text, out n) || n < 0 || n > 1440))
        {
            return EditorProblem("预计分钟应为 0–1440 的整数");
        }

        DateTime planned = editDate.SelectedDate ?? DateTime.Today;
        if (editorEnd.SelectedDate.HasValue && editorEnd.SelectedDate.Value < planned)
        {
            return EditorProblem("跨日结束不能早于计划日期");
        }
        if (editorUntil.SelectedDate.HasValue && editorUntil.SelectedDate.Value < planned)
        {
            return EditorProblem("重复截止不能早于首次计划日期");
        }
        if (ComboText(editRepeat) == "自定义周" && !weekdayChoices.Any(x => x.IsChecked == true))
        {
            return EditorProblem("请至少选择一个重复星期");
        }

        foreach (string s in (editorExceptions.Text ?? "").Split(
            new[] { ',', '，', ';', '；', ' ', '\r', '\n' },
            StringSplitOptions.RemoveEmptyEntries))
        {
            DateTime d;
            if (!PlanningRules.TryDate(s, out d))
            {
                return EditorProblem("跳过日期请使用 yyyy-MM-dd 格式");
            }
        }
        return true;
    }

    bool EditorProblem(string message)
    {
        editorError.Text = message;
        editorError.Visibility = Visibility.Visible;
        if (editorScroll != null)
        {
            editorScroll.ScrollToTop();
        }
        return false;
    }

    void SaveEditorExtras(TaskItem task, bool dueDateChanged)
    {
        task.Unscheduled = editorUnscheduled.IsChecked == true;
        task.DeadlineDate = GetDate(editorDeadline);
        task.EndDate = GetDate(editorEnd);
        task.Project = editorProject.Text.Trim();
        task.Tags = editorTags.Text.Trim();
        task.Priority = editorPriority.SelectedIndex;

        int n;
        task.EstimateMinutes = Int32.TryParse(editorEstimate.Text, out n) ? n : 0;
        task.Reviewer = editorReviewer.Text.Trim();
        task.ReviewNotes = editorReviewNotes.Text.Trim();

        string nextFollowUp = GetDate(editorFollowUp);
        if (task.FollowUpDate != nextFollowUp)
        {
            task.FollowUpNotified = "";
        }
        task.FollowUpDate = nextFollowUp;

        task.RepeatInterval = Int32.Parse(editorInterval.Text);
        task.RepeatFromCompletion = editorRepeatBase.SelectedIndex == 1;
        task.RepeatWeekdays = String.Join(",", weekdayChoices.Where(x => x.IsChecked == true).Select(x => Convert.ToString(x.Tag)));
        task.RepeatUntil = GetDate(editorUntil);
        task.RepeatLimit = Int32.TryParse(editorLimit.Text, out n) ? n : 0;
        task.RepeatExceptions = editorExceptions.Text.Trim();

        task.Checklist = editorChecklist.Text
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => new ChecklistItem
            {
                Done = x.TrimStart().StartsWith("[x]", StringComparison.OrdinalIgnoreCase),
                Text = Regex.Replace(x.Trim(), @"^\[(?:x|X| )?\]\s*", "")
            })
            .Where(x => x.Text.Length > 0)
            .ToList();

        task.Links = editorLinks.Text
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim())
            .Distinct()
            .ToList();

        if (String.IsNullOrEmpty(task.RecurrenceStart)
            || (!task.RecurrenceCreated && (task.OccurrenceIndex == 0 || dueDateChanged)))
        {
            task.RecurrenceStart = task.DueDate;
        }

        PlanningRules.Normalize(task);
        task.RefreshPlanning();
    }

    void RefreshDetailExtras(TaskItem task)
    {
        if (detailExtra == null)
        {
            return;
        }
        PlanningRules.Normalize(task);
        detailExtra.Children.Clear();

        Find<Button>("DetailEdit").IsEnabled = !task.IsDeleted;
        foreach (string name in new[] { "DetailPending", "DetailReview", "DetailDone" })
        {
            Find<Button>(name).IsEnabled = !task.IsDeleted;
        }
        Find<Button>("DetailSaveReview").Visibility = task.IsAwaitingReview && !task.IsDeleted
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (!String.IsNullOrEmpty(task.PlanningMeta))
        {
            var meta = CopyText(task.PlanningMeta, 12, "AccentTextBrush");
            meta.Margin = new Thickness(0, 0, 0, 12);
            detailExtra.Children.Add(meta);
        }

        if (task.IsDeleted)
        {
            detailExtra.Children.Add(ActionButton("从回收站恢复", delegate
            {
                DeleteOrRestore(task);
                CloseOverlay(detailsPanel);
                SetMode("Agenda");
            }, true));
            return;
        }

        var reviewSection = Section(detailExtra, "确认与跟进", task.IsAwaitingReview);
        reviewSection.Expanded += delegate { Find<Button>("DetailSaveReview").Visibility = Visibility.Visible; };
        reviewSection.Collapsed += delegate
        {
            Find<Button>("DetailSaveReview").Visibility = task.IsAwaitingReview ? Visibility.Visible : Visibility.Collapsed;
        };

        var review = (StackPanel)reviewSection.Content;
        detailReviewerInput = Input(task.Reviewer);
        detailFollowUpInput = DateInput();
        SetDate(detailFollowUpInput, task.FollowUpDate);
        detailReviewNotesInput = Input(task.ReviewNotes, true);
        AddPair(review, "等待谁确认", detailReviewerInput, "下次跟进", detailFollowUpInput);
        AddField(review, "跟进备注", detailReviewNotesInput);

        var shortcuts = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (int days in new[] { 1, 3, 7 })
        {
            int offset = days;
            shortcuts.Children.Add(ActionButton(offset + " 天后跟进", delegate
            {
                detailFollowUpInput.SelectedDate = DateTime.Today.AddDays(offset);
            }));
        }
        review.Children.Add(shortcuts);

        foreach (var entry in new[]
        {
            Tuple.Create("实际执行", task.ExecutedAt),
            Tuple.Create("提交确认", task.SubmittedAt),
            Tuple.Create("最终完成", task.CompletedAt)
        })
        {
            DateTime when;
            if (DateTime.TryParse(entry.Item2, out when))
            {
                var line = CopyText(entry.Item1 + "  " + when.ToString("yyyy-MM-dd HH:mm"), 11, "TextSecondaryBrush");
                line.Margin = new Thickness(0, 7, 0, 0);
                detailExtra.Children.Add(line);
            }
        }

        if (task.Checklist.Count > 0)
        {
            var section = Section(detailExtra, "子清单 · " + task.Checklist.Count(x => x.Done) + "/" + task.Checklist.Count, true);
            var list = (StackPanel)section.Content;
            foreach (ChecklistItem item in task.Checklist)
            {
                ChecklistItem captured = item;
                var check = new CheckBox
                {
                    Content = CopyText(captured.Text, 12),
                    IsChecked = captured.Done,
                    Margin = new Thickness(0, 9, 0, 3)
                };
                check.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
                check.Click += delegate
                {
                    captured.Done = check.IsChecked == true;
                    task.RefreshPlanning();
                    section.Header = "子清单 · " + task.Checklist.Count(x => x.Done) + "/" + task.Checklist.Count;
                    mutationLabel = "修改子清单";
                    tasksDirty = true;
                    SaveTasks();
                };
                list.Children.Add(check);
            }
        }

        if (task.Links.Count > 0)
        {
            var links = (StackPanel)Section(detailExtra, "关联资料", true).Content;
            foreach (string link in task.Links)
            {
                string target = link;
                var open = ActionButton(link, delegate { OpenTaskLink(target); });
                open.HorizontalContentAlignment = HorizontalAlignment.Left;
                open.ToolTip = link;
                links.Children.Add(open);
            }
        }
    }

    bool SaveDetailFollowUp(bool save)
    {
        bool changed;
        return SaveDetailFollowUp(save, out changed);
    }

    bool SaveDetailFollowUp(bool save, out bool changed)
    {
        changed = false;
        if (detailsTask == null || detailsTask.IsDeleted || detailReviewerInput == null)
        {
            return false;
        }

        DateTime parsed;
        if (!String.IsNullOrWhiteSpace(detailFollowUpInput.Text) && !DateTime.TryParse(detailFollowUpInput.Text, out parsed))
        {
            MessageBox.Show("跟进日期无效，请从日历中选择。", "检查日期");
            return false;
        }

        string nextReviewer = detailReviewerInput.Text.Trim();
        string nextFollowUp = GetDate(detailFollowUpInput);
        string nextNotes = detailReviewNotesInput.Text.Trim();

        changed = detailsTask.Reviewer != nextReviewer
            || detailsTask.FollowUpDate != nextFollowUp
            || detailsTask.ReviewNotes != nextNotes;

        if (detailsTask.FollowUpDate != nextFollowUp)
        {
            detailsTask.FollowUpNotified = "";
        }
        detailsTask.Reviewer = nextReviewer;
        detailsTask.FollowUpDate = nextFollowUp;
        detailsTask.ReviewNotes = nextNotes;
        detailsTask.RefreshPlanning();

        if (save)
        {
            mutationLabel = "更新跟进";
            tasksDirty = true;
            SaveTasks();
            RefreshAll();
            workspaceStatus.Text = "跟进信息已保存";
        }
        return true;
    }

    void OpenTaskLink(string target)
    {
        try
        {
            Uri uri;
            if (Uri.TryCreate(target, UriKind.Absolute, out uri) && (uri.Scheme == "https" || uri.Scheme == "http"))
            {
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
                return;
            }
            if (Directory.Exists(target))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", '"' + target + '"') { UseShellExecute = true });
                return;
            }

            string ext = Path.GetExtension(target).ToLowerInvariant();
            string[] blocked = new[]
            {
                ".exe", ".com", ".bat", ".cmd", ".ps1", ".vbs", ".vbe",
                ".js", ".jse", ".wsf", ".wsh", ".lnk", ".msi", ".msp",
                ".scr", ".hta", ".pif", ".reg", ".cpl", ".jar", ".msc"
            };
            if (blocked.Contains(ext))
            {
                throw new InvalidOperationException("关联资料仅支持文档、文件夹与网页。");
            }
            if (!File.Exists(target))
            {
                throw new FileNotFoundException("找不到这个文件，请检查路径。");
            }
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "打开关联资料");
        }
    }

    void ShowFilters()
    {
        OpenAux("筛选与保存视图");
        var category = Choices("全部分类", "个人", "工作", "生活", "重要");
        var project = Input(activeFilter == null ? "" : activeFilter.Project);
        var tags = Input(activeFilter == null ? "" : activeFilter.Tag);
        var priority = Choices("不限优先级", "低及以上", "中及以上", "仅高优先级");
        if (activeFilter != null)
        {
            Select(category, String.IsNullOrEmpty(activeFilter.Category) ? "全部分类" : activeFilter.Category);
            priority.SelectedIndex = activeFilter.MinimumPriority;
        }

        AddPair(auxBody, "分类", category, "优先级", priority);
        AddField(auxBody, "项目包含", project);
        AddField(auxBody, "标签包含", tags);
        var name = Input();
        AddField(auxBody, "保存名称（可选）", name);

        auxActions.Children.Add(ActionButton("应用筛选", delegate
        {
            var filter = new SavedTaskFilter
            {
                Name = name.Text.Trim(),
                Category = category.SelectedIndex == 0 ? "" : ComboText(category),
                Project = project.Text.Trim(),
                Tag = tags.Text.Trim(),
                MinimumPriority = priority.SelectedIndex
            };

            if (filter.Name.Length > 0)
            {
                savedFilters.RemoveAll(x => x.Name == filter.Name);
                savedFilters.Add(filter);
                SaveFilterPreferences();
                RefreshFilterPicker();
                filterPicker.SelectedIndex = savedFilters.Count + 2;
            }
            else
            {
                activeFilter = filter;
                if (filterPicker != null)
                {
                    filterPicker.SelectedIndex = 0;
                }
                activeFilter = filter;
                UpdateFilterButtonLabel();
            }

            CloseOverlay(auxPanel);
            RefreshAll();
        }, true));

        auxActions.Children.Add(ActionButton("清除筛选", delegate
        {
            activeFilter = null;
            if (filterPicker != null)
            {
                filterPicker.SelectedIndex = 0;
            }
            UpdateFilterButtonLabel();
            CloseOverlay(auxPanel);
            RefreshAll();
        }));

        int selectedSavedIndex = filterPicker == null ? -1 : filterPicker.SelectedIndex - 3;
        if (selectedSavedIndex >= 0 && selectedSavedIndex < savedFilters.Count)
        {
            SavedTaskFilter targetFilter = savedFilters[selectedSavedIndex];
            auxActions.Children.Add(ActionButton("删除「" + targetFilter.Name + "」", delegate
            {
                savedFilters.Remove(targetFilter);
                activeFilter = null;
                SaveFilterPreferences();
                RefreshFilterPicker();
                UpdateFilterButtonLabel();
                CloseOverlay(auxPanel);
                RefreshAll();
            }));
        }
    }

    void SaveFilterPreferences()
    {
        if (selfTest)
        {
            return;
        }
        File.WriteAllText(
            Path.Combine(folder, "planner-settings.json"),
            json.Serialize(new PlannerPreferences { Filters = savedFilters }),
            new UTF8Encoding(false));
    }

    void BuildWeekPanel()
    {
        weekStart = DateTime.Today.AddDays(-(((int)DateTime.Today.DayOfWeek + 6) % 7));
        weekPanel = new Grid { Visibility = Visibility.Collapsed };
        weekPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        weekPanel.RowDefinitions.Add(new RowDefinition());

        var top = new WrapPanel();
        top.Children.Add(ActionButton("上一周", delegate { weekStart = weekStart.AddDays(-7); RenderWeek(); }));
        top.Children.Add(ActionButton("本周", delegate
        {
            weekStart = DateTime.Today.AddDays(-(((int)DateTime.Today.DayOfWeek + 6) % 7));
            RenderWeek();
        }));
        top.Children.Add(ActionButton("下一周", delegate { weekStart = weekStart.AddDays(7); RenderWeek(); }));
        top.Children.Add(ActionButton("更多视图", ShowViews));
        weekHeading = CopyText("", 12, "TextSecondaryBrush");
        weekHeading.Margin = new Thickness(4, 8, 0, 8);
        top.Children.Add(weekHeading);
        weekPanel.Children.Add(top);

        weekBody = new StackPanel();
        var scroll = new ScrollViewer
        {
            Content = weekBody,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(scroll, 1);
        weekPanel.Children.Add(scroll);
        ((Grid)agendaPanel.Parent).Children.Insert(0, weekPanel);
    }

    void ShowViews()
    {
        OpenAux("工具与视图");
        var links = new WrapPanel();
        auxBody.Children.Add(links);
        foreach (var pair in new[]
        {
            Tuple.Create("Agenda", "日程"),
            Tuple.Create("Today", "今天"),
            Tuple.Create("Calendar", "月历"),
            Tuple.Create("Week", "周计划"),
            Tuple.Create("Review", "待确认"),
            Tuple.Create("Completed", "已完成"),
            Tuple.Create("Upcoming", "即将到期"),
            Tuple.Create("Inbox", "收集箱"),
            Tuple.Create("Overdue", "已逾期"),
            Tuple.Create("Focus", "今日专注"),
            Tuple.Create("Recycle", "回收站")
        })
        {
            var item = pair;
            links.Children.Add(ActionButton(item.Item2, delegate
            {
                CloseOverlay(auxPanel);
                SetMode(item.Item1);
            }));
        }

        var tools = new WrapPanel { Margin = new Thickness(0, 15, 0, 0) };
        auxBody.Children.Add(tools);
        tools.Children.Add(ActionButton("快速添加", ShowQuickAdd));
        tools.Children.Add(ActionButton("筛选与保存视图", ShowFilters));
        tools.Children.Add(ActionButton("数据与恢复", ShowDataCenter));
        tools.Children.Add(ActionButton("专注计时", ShowFocusTimer));
        tools.Children.Add(ActionButton("收起为桌面胶囊", CollapseWorkspace));
        tools.Children.Add(ActionButton("贴靠屏幕右侧", delegate
        {
            CloseOverlay(auxPanel);
            DockWorkspace();
        }));
    }

    void RenderWeek()
    {
        if (weekBody == null)
        {
            return;
        }
        weekBody.Children.Clear();
        weekHeading.Text = weekStart.ToString("M月d日") + " — " + weekStart.AddDays(6).ToString("M月d日");

        int columns = window.ActualWidth >= 1540 ? 7
            : window.ActualWidth >= 1000 ? 3
            : window.ActualWidth >= 660 ? 2
            : 1;
        var days = new Grid();
        for (int c = 0; c < columns; c++)
        {
            days.ColumnDefinitions.Add(new ColumnDefinition());
        }
        for (int r = 0; r < (7 + columns - 1) / columns; r++)
        {
            days.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        weekBody.Children.Add(days);

        for (int i = 0; i < 7; i++)
        {
            DateTime day = weekStart.AddDays(i);
            var body = new StackPanel();
            var shell = InputFrame(body);
            shell.Padding = new Thickness(12);
            shell.Margin = new Thickness(2, 0, 6, 10);
            shell.AllowDrop = true;
            shell.Drop += delegate(object sender, DragEventArgs e) { DropOnDate(e, day); };
            Grid.SetRow(shell, i / columns);
            Grid.SetColumn(shell, i % columns);

            var row = new DockPanel();
            var add = ActionButton("添加", delegate
            {
                ShowEditor(null);
                editDate.SelectedDate = day;
                editDate.DisplayDate = day;
            });
            DockPanel.SetDock(add, Dock.Right);
            row.Children.Add(add);

            var title = CopyText(
                day.ToString("M月d日") + " · 周" + "一二三四五六日"[((int)day.DayOfWeek + 6) % 7],
                13,
                day == DateTime.Today ? "AccentTextBrush" : "TextPrimaryBrush");
            title.FontWeight = FontWeights.SemiBold;
            row.Children.Add(title);
            body.Children.Add(row);

            var entries = tasks
                .Where(t => PlanningRules.Occurs(t, day) && MatchesWorkspaceQuery(t))
                .OrderBy(t => t.DueTime)
                .ThenBy(t => t.SortOrder)
                .ToList();
            int effort = entries.Where(x => !x.IsDone).Sum(x => DailyEstimate(x));
            body.Children.Add(CopyText(entries.Count + " 项 · 预计 " + effort + " 分钟", 10.5, "TextSecondaryBrush"));

            if (entries.Count == 0)
            {
                var empty = CopyText("留一点空白，也可以拖入安排", 11, "TextSecondaryBrush");
                empty.Margin = new Thickness(0, 12, 0, 9);
                body.Children.Add(empty);
            }

            foreach (var task in entries)
            {
                TaskItem captured = task;
                var content = new StackPanel();
                var name = CopyText(
                    (task.DueDate != day.ToString("yyyy-MM-dd") ? "延续" : task.DueTime.Length == 0 ? "全天" : task.DueTime) + "  " + task.Title,
                    12);
                if (task.IsDone)
                {
                    name.TextDecorations = TextDecorations.Strikethrough;
                }
                content.Children.Add(name);
                content.Children.Add(CopyText(
                    task.StatusText + (String.IsNullOrEmpty(task.DeadlineDate) ? "" : " · 截止 " + task.DeadlineDate),
                    10.5,
                    "TextSecondaryBrush"));

                var button = ActionButton("", delegate
                {
                    if (!dragConsumed)
                    {
                        ShowDetails(captured);
                    }
                });
                button.Content = content;
                button.Padding = new Thickness(0);
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                button.Margin = new Thickness(0, 8, 0, 0);
                button.PreviewMouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
                {
                    ClearDragState();
                    if (captured != null && !captured.IsDeleted && !captured.IsDone && !captured.IsAwaitingReview)
                    {
                        dragStart = e.GetPosition(window);
                        dragTask = captured;
                    }
                };
                button.PreviewMouseLeftButtonUp += delegate { ClearDragState(); };
                button.LostMouseCapture += delegate { ClearDragState(); };
                button.PreviewMouseMove += DragTaskMove;
                body.Children.Add(button);
            }

            days.Children.Add(shell);
        }
    }

    static int DailyEstimate(TaskItem task)
    {
        DateTime start, end;
        if (PlanningRules.TryDate(task.DueDate, out start)
            && PlanningRules.TryDate(task.EndDate, out end)
            && end >= start)
        {
            return (int)Math.Ceiling((double)task.EstimateMinutes / ((end - start).Days + 1));
        }
        return task.EstimateMinutes;
    }

    void HookTaskDrag(ListBox list)
    {
        list.PreviewMouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            ClearDragState();
            DependencyObject source = e.OriginalSource as DependencyObject;
            if (Parent<CheckBox>(source) != null
                || Parent<Button>(source) != null
                || Parent<ScrollBar>(source) != null
                || Parent<Thumb>(source) != null)
            {
                return;
            }
            var row = Parent<ListBoxItem>(source);
            TaskItem candidate = row == null ? null : row.DataContext as TaskItem;
            if (candidate == null && row != null && row.DataContext is DayEntry)
            {
                candidate = ((DayEntry)row.DataContext).Task;
            }
            if (candidate == null || candidate.IsDeleted || candidate.IsDone || candidate.IsAwaitingReview)
            {
                return;
            }
            dragTask = candidate;
            dragStart = e.GetPosition(window);
        };
        list.PreviewMouseLeftButtonUp += delegate { ClearDragState(); };
        list.LostMouseCapture += delegate { ClearDragState(); };
        list.PreviewMouseMove += DragTaskMove;
    }

    void DragTaskMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            ClearDragState();
            return;
        }
        if (dragTask == null || dragTask.IsDeleted || dragTask.IsDone || dragTask.IsAwaitingReview)
        {
            return;
        }

        Point p = e.GetPosition(window);
        if (Math.Abs(p.X - dragStart.X) + Math.Abs(p.Y - dragStart.Y) < 8)
        {
            return;
        }

        TaskItem task = dragTask;
        ClearDragState();
        dragConsumed = true;
        try
        {
            DragDrop.DoDragDrop((DependencyObject)sender, new DataObject("LumiTaskId", task.Id), DragDropEffects.Move);
        }
        finally
        {
            ClearDragState();
            RunLater(50, delegate { dragConsumed = false; });
        }
    }

    bool CanDragReschedule(TaskItem source)
    {
        if (source == null || source.IsDeleted || source.IsDone || source.IsAwaitingReview)
        {
            return false;
        }
        if (mode == "Recycle" || mode == "Completed" || mode == "Review")
        {
            return false;
        }
        return true;
    }

    void DropOnTask(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent("LumiTaskId"))
        {
            return;
        }
        var row = Parent<ListBoxItem>(e.OriginalSource as DependencyObject);
        TaskItem target = row == null ? null : row.DataContext as TaskItem;
        TaskItem source = tasks.FirstOrDefault(x => x.Id == Convert.ToString(e.Data.GetData("LumiTaskId")));
        if (!CanDragReschedule(source) || target == null || source == target || target.IsDeleted)
        {
            return;
        }

        if (target.Unscheduled)
        {
            source.Unscheduled = true;
            source.RefreshPlanning();
            var unscheduledOrder = tasks
                .Where(x => !x.IsDeleted && x.Unscheduled && x != source)
                .OrderBy(x => x.SortOrder)
                .ThenBy(x => x.DueTime)
                .ToList();
            unscheduledOrder.Insert(Math.Max(0, unscheduledOrder.IndexOf(target)), source);
            for (int i = 0; i < unscheduledOrder.Count; i++)
            {
                unscheduledOrder[i].SortOrder = i;
            }
            mutationLabel = "调整收集箱排序";
        }
        else
        {
            Reschedule(source, target.DueDate);
            var order = tasks
                .Where(x => !x.IsDeleted && !x.Unscheduled && x.DueDate == target.DueDate && x != source)
                .OrderBy(x => x.SortOrder)
                .ThenBy(x => x.DueTime)
                .ToList();
            order.Insert(Math.Max(0, order.IndexOf(target)), source);
            for (int i = 0; i < order.Count; i++)
            {
                order[i].SortOrder = i;
            }
            mutationLabel = "拖动排序与改期";
        }

        tasksDirty = true;
        SaveTasks();
        RefreshAll();
        e.Handled = true;
    }

    void DropOnDate(DragEventArgs e, DateTime day)
    {
        if (!e.Data.GetDataPresent("LumiTaskId"))
        {
            return;
        }
        TaskItem task = tasks.FirstOrDefault(x => x.Id == Convert.ToString(e.Data.GetData("LumiTaskId")));
        if (!CanDragReschedule(task))
        {
            return;
        }
        Reschedule(task, day.ToString("yyyy-MM-dd"));
        mutationLabel = "拖动调整计划";
        tasksDirty = true;
        SaveTasks();
        RefreshAll();
        e.Handled = true;
    }

    void HookCalendarDrop(CalendarDayButton cell)
    {
        object marker;
        if (calendarDropHooks.TryGetValue(cell, out marker))
        {
            return;
        }
        calendarDropHooks.Add(cell, this);
        cell.AllowDrop = true;
        cell.Drop += delegate(object sender, DragEventArgs e)
        {
            if (cell.DataContext is DateTime)
            {
                DropOnDate(e, (DateTime)cell.DataContext);
            }
        };
    }

    void Reschedule(TaskItem task, string date)
    {
        DateTime old, end, newDate;
        if (PlanningRules.TryDate(task.DueDate, out old)
            && PlanningRules.TryDate(task.EndDate, out end)
            && PlanningRules.TryDate(date, out newDate))
        {
            task.EndDate = end.Add(newDate - old).ToString("yyyy-MM-dd");
        }
        task.DueDate = date;
        task.Unscheduled = false;
        task.Notified = "";
        task.RefreshPlanning();
    }

    void RefreshAll()
    {
        foreach (TaskItem task in tasks)
        {
            task.RefreshPlanning();
        }
        view.Refresh();
        RefreshDay();
        UpdateSummary();
        RefreshWorkspace();
    }

    void ShowDataCenter()
    {
        OpenAux("数据与恢复");
        auxBody.Children.Add(CopyText("日程、跟进与子清单只保存在本机。导出包含回收站；导入会先检查内容，再显示合并选项。", 12, "TextSecondaryBrush"));

        var actions = new WrapPanel { Margin = new Thickness(0, 14, 0, 8) };
        actions.Children.Add(ActionButton("导出全部日程", ExportTasks));
        actions.Children.Add(ActionButton("导入 JSON", ImportTasks));
        actions.Children.Add(ActionButton("立即备份", delegate
        {
            try
            {
                if (selfTest)
                {
                    return;
                }
                string path = BackupVault.Capture(taskPath, true);
                workspaceStatus.Text = path == null ? "暂无任务文件可备份" : "已创建恢复点";
                ShowDataCenter();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "备份失败");
            }
        }));
        auxBody.Children.Add(actions);

        auxBody.Children.Add(CopyText("历史恢复点", 15));
        auxBody.Children.Add(CopyText("自动备份保留近小时、每日与每周版本。恢复前会再备份当前数据，也可以使用撤销恢复本次操作。", 11, "TextSecondaryBrush"));

        foreach (string path in BackupVault.List(taskPath).Take(30))
        {
            string captured = path;
            var restore = ActionButton(
                File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm:ss") + "  ·  预览恢复",
                delegate { PreviewRestore(captured); });
            restore.HorizontalContentAlignment = HorizontalAlignment.Left;
            auxBody.Children.Add(restore);
        }

        if (!BackupVault.List(taskPath).Any())
        {
            auxBody.Children.Add(CopyText("还没有历史恢复点；首次保存已有任务文件时会自动创建。", 12, "TextSecondaryBrush"));
        }
    }

    void ExportTasks()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出日程",
            Filter = "JSON 日程文件|*.json",
            FileName = "流光日程-" + DateTime.Today.ToString("yyyyMMdd") + ".json"
        };
        if (dialog.ShowDialog(window) != true)
        {
            return;
        }
        try
        {
            File.WriteAllText(dialog.FileName, SerializeTasks(), new UTF8Encoding(false));
            workspaceStatus.Text = "日程已导出";
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "导出失败");
        }
    }

    void ImportTasks()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "导入日程",
            Filter = "JSON 日程文件|*.json"
        };
        if (dialog.ShowDialog(window) != true)
        {
            return;
        }

        try
        {
            var incoming = TaskStorage.Read(dialog.FileName);
            foreach (var task in incoming)
            {
                string error = PlanningRules.Validate(task);
                if (error != null)
                {
                    throw new InvalidDataException(error + "：" + task.Title);
                }
            }
            if (incoming.GroupBy(x => x.Id).Any(x => x.Count() > 1))
            {
                throw new InvalidDataException("导入文件中有重复 ID，请先检查文件。");
            }

            OpenAux("预览导入 · " + incoming.Count + " 项");
            int duplicate = incoming.Count(x => tasks.Any(t => t.Id == x.Id));
            auxBody.Children.Add(CopyText("新日程 " + (incoming.Count - duplicate) + " 项，同 ID 日程 " + duplicate + " 项。默认保留本机同 ID 记录。"));

            var overwrite = new CheckBox
            {
                Content = "使用导入内容替换同 ID 日程",
                Margin = new Thickness(0, 12, 0, 8)
            };
            overwrite.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
            auxBody.Children.Add(overwrite);

            foreach (var task in incoming.Take(12))
            {
                auxBody.Children.Add(CopyText(task.Title + " · " + task.StatusText, 11, "TextSecondaryBrush"));
            }

            auxActions.Children.Add(ActionButton("确认合并导入", delegate
            {
                var map = tasks.GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First());
                foreach (var task in incoming)
                {
                    if (!map.ContainsKey(task.Id) || overwrite.IsChecked == true)
                    {
                        map[task.Id] = task;
                    }
                }
                ReplaceInMemory(map.Values);
                mutationLabel = "导入日程";
                tasksDirty = true;
                SaveTasks();
                CloseOverlay(auxPanel);
                RefreshAll();
            }, true));
        }
        catch (Exception ex)
        {
            MessageBox.Show("未导入任何内容：" + ex.Message, "导入失败");
        }
    }

    void PreviewRestore(string path)
    {
        try
        {
            var replacement = TaskStorage.Read(path);
            OpenAux("预览恢复");
            auxBody.Children.Add(CopyText(
                File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm:ss") + " 的恢复点，共 " + replacement.Count + " 项。确认后将替换当前日程。",
                12));

            foreach (var task in replacement.Take(15))
            {
                auxBody.Children.Add(CopyText(task.Title + " · " + task.StatusText, 11, "TextSecondaryBrush"));
            }

            auxActions.Children.Add(ActionButton("备份当前并恢复此版本", delegate
            {
                try
                {
                    if (!selfTest)
                    {
                        BackupVault.Capture(taskPath, true);
                    }
                    ReplaceInMemory(replacement);
                    mutationLabel = "恢复历史备份";
                    tasksDirty = true;
                    SaveTasks();
                    CloseOverlay(auxPanel);
                    SetMode("Agenda");
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message, "恢复失败");
                }
            }, true));
        }
        catch (Exception ex)
        {
            MessageBox.Show("这个恢复点无法读取：" + ex.Message, "无法恢复");
        }
    }

    void WorkspaceKeys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            HideOverlays();
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.N)
        {
            e.Handled = true;
            ShowQuickAdd();
            return;
        }

        bool editingText = Keyboard.FocusedElement is TextBox || Keyboard.FocusedElement is TextBoxBase;
        if (editingText)
        {
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z)
        {
            e.Handled = true;
            ReplayHistory(false);
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Y)
        {
            e.Handled = true;
            ReplayHistory(true);
        }
    }

    void ShowFocusTimer()
    {
        OpenAux("专注计时");
        auxBody.Children.Add(CopyText("给这一段工作留出完整的时间。计时只在本程序运行时有效。", 12, "TextSecondaryBrush"));
        var minutes = Input("25");
        AddField(auxBody, "本次专注分钟", minutes);

        auxActions.Children.Add(ActionButton("开始专注", delegate
        {
            int duration;
            if (!Int32.TryParse(minutes.Text, out duration) || duration < 1 || duration > 240)
            {
                auxHeading.Text = "请输入 1–240 分钟";
                return;
            }

            if (focusTimer != null)
            {
                focusTimer.Stop();
            }
            focusPaused = false;
            focusEnds = DateTime.Now.AddMinutes(duration);
            focusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            focusTimer.Tick += delegate
            {
                if (focusPaused)
                {
                    return;
                }
                focusRemaining = focusEnds - DateTime.Now;
                if (focusRemaining <= TimeSpan.Zero)
                {
                    focusTimer.Stop();
                    focusTimer = null;
                    workspaceStatus.Text = "本次专注已完成，休息一下";
                    if (notifyIcon != null)
                    {
                        notifyIcon.BalloonTipTitle = "专注完成";
                        notifyIcon.BalloonTipText = "这一段工作告一段落，起来活动一下。";
                        notifyIcon.ShowBalloonTip(5000);
                    }
                    return;
                }
                workspaceStatus.Text = "专注中  " + focusRemaining.ToString(@"mm\:ss") + " · 工具中可暂停";
            };
            focusTimer.Start();
            CloseOverlay(auxPanel);
            SetMode("Focus");
        }, true));

        if (focusTimer != null)
        {
            auxActions.Children.Add(ActionButton(focusPaused ? "继续" : "暂停", delegate
            {
                if (!focusPaused)
                {
                    focusRemaining = focusEnds - DateTime.Now;
                    focusPaused = true;
                    workspaceStatus.Text = "专注已暂停";
                }
                else
                {
                    focusEnds = DateTime.Now + focusRemaining;
                    focusPaused = false;
                }
                CloseOverlay(auxPanel);
            }));
            auxActions.Children.Add(ActionButton("结束计时", delegate
            {
                focusTimer.Stop();
                focusTimer = null;
                CloseOverlay(auxPanel);
                RefreshWorkspace();
            }));
        }
    }

    void InstallTrayActions()
    {
        if (notifyIcon == null)
        {
            return;
        }
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开日程", null, delegate { RestoreWorkspace(); });
        menu.Items.Add("快速添加 (Ctrl+Alt+N)", null, delegate { ShowQuickAdd(); });
        menu.Items.Add("收起为桌面胶囊", null, delegate { CollapseWorkspace(); });
        menu.Items.Add("提醒稍后 15 分钟", null, delegate
        {
            if (lastReminderIds.Count == 0)
            {
                return;
            }
            foreach (var task in tasks.Where(x => lastReminderIds.Contains(x.Id)))
            {
                task.ReminderSnoozeUntil = DateTime.Now.AddMinutes(15).ToString("o");
                task.Notified = "";
            }
            mutationLabel = "稍后提醒";
            tasksDirty = true;
            SaveTasks();
        });
        menu.Items.Add("退出", null, delegate { window.Close(); });
        notifyIcon.ContextMenuStrip = menu;
        notifyIcon.BalloonTipClicked += delegate
        {
            RestoreWorkspace();
            SetMode(lastBalloonIsFollowUp ? "Review" : "Today");
        };
    }

    void CheckFollowUps()
    {
        if (selfTest || notifyIcon == null)
        {
            return;
        }
        string today = DateTime.Today.ToString("yyyy-MM-dd");
        var waiting = tasks
            .Where(x => !x.IsDeleted
                && x.IsAwaitingReview
                && PlanningRules.IsDateBefore(x.FollowUpDate, DateTime.Today.AddDays(1))
                && x.FollowUpNotified != today)
            .ToList();
        if (waiting.Count == 0)
        {
            return;
        }

        foreach (var task in waiting)
        {
            task.FollowUpNotified = today;
        }
        tasksDirty = true;
        SaveTasks();
        lastReminderIds.Clear();
        lastBalloonIsFollowUp = true;
        notifyIcon.BalloonTipTitle = "待确认工作需要跟进";
        notifyIcon.BalloonTipText = waiting.Count == 1
            ? waiting[0].Title + " · " + (waiting[0].Reviewer ?? "等待确认")
            : waiting.Count + " 项工作到了跟进日期";
        notifyIcon.ShowBalloonTip(8000);
    }

    void ClampToScreen()
    {
        if (window == null || window.ActualWidth <= 0 || window.ActualHeight <= 0)
        {
            return;
        }
        PresentationSource source = PresentationSource.FromVisual(window);
        if (source == null || source.CompositionTarget == null)
        {
            return;
        }
        var screen = Forms.Screen.FromHandle(new WindowInteropHelper(window).Handle);
        var transform = source.CompositionTarget.TransformFromDevice;
        var corner = transform.Transform(new Point(screen.WorkingArea.Left, screen.WorkingArea.Top));
        var end = transform.Transform(new Point(screen.WorkingArea.Right, screen.WorkingArea.Bottom));
        window.Left = Math.Max(corner.X, Math.Min(window.Left, end.X - window.ActualWidth));
        window.Top = Math.Max(corner.Y, Math.Min(window.Top, end.Y - window.ActualHeight));
    }

    void DockWorkspace()
    {
        if (window == null || window.ActualWidth <= 0)
        {
            return;
        }
        PresentationSource source = PresentationSource.FromVisual(window);
        if (source == null || source.CompositionTarget == null)
        {
            return;
        }
        var screen = Forms.Screen.FromHandle(new WindowInteropHelper(window).Handle);
        var transform = source.CompositionTarget.TransformFromDevice;
        var bottomRight = transform.Transform(new Point(screen.WorkingArea.Right, screen.WorkingArea.Bottom));
        window.Left = bottomRight.X - window.ActualWidth - 12;
        ClampToScreen();
    }

    void UpdateCapsuleSummary()
    {
        if (capsuleSummary == null || tasks == null)
        {
            return;
        }
        int pendingCount = tasks.Count(x => !x.IsDeleted && !x.IsDone && !x.IsAwaitingReview);
        int reviewCount = tasks.Count(x => !x.IsDeleted && x.IsAwaitingReview);
        capsuleSummary.Text = pendingCount + " 项待办 · " + reviewCount + " 项待确认";
    }

    void CollapseWorkspace()
    {
        if (capsule != null)
        {
            capsule.Activate();
            return;
        }
        HideOverlays();
        expandedWidth = window.Width;
        expandedHeight = window.Height;

        capsule = new Window
        {
            Title = "流光日程 · 桌面胶囊",
            Width = 278,
            Height = 72,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Topmost = window.Topmost,
            Left = window.Left,
            Top = window.Top
        };
        capsule.Resources.MergedDictionaries.Add(window.Resources);

        var body = new Grid();
        var border = InputFrame(body);
        RenderOptions.SetClearTypeHint(border, ClearTypeHint.Enabled);
        ApplyTextMode(border);
        border.CornerRadius = new CornerRadius(20);
        border.Padding = new Thickness(13, 9, 8, 9);
        border.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        capsule.Content = border;

        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var content = new StackPanel();
        content.Children.Add(CopyText("流光日程", 14));
        capsuleSummary = CopyText("", 11, "TextSecondaryBrush");
        UpdateCapsuleSummary();
        content.Children.Add(capsuleSummary);
        content.MouseLeftButtonDown += delegate { capsule.DragMove(); };
        body.Children.Add(content);

        var open = ActionButton("展开", RestoreWorkspace);
        Grid.SetColumn(open, 1);
        body.Children.Add(open);

        capsule.Closed += delegate
        {
            capsule = null;
            capsuleSummary = null;
            if (!closingWorkspace)
            {
                window.Show();
            }
        };
        capsule.DpiChanged += delegate
        {
            double scale = VisualTreeHelper.GetDpi(capsule).DpiScaleX;
            TextOptions.SetTextFormattingMode(border, scale <= 1.05 ? TextFormattingMode.Display : TextFormattingMode.Ideal);
        };
        capsule.Show();
        window.Hide();
    }

    void RestoreWorkspace()
    {
        if (capsule != null)
        {
            var old = capsule;
            capsule = null;
            capsuleSummary = null;
            old.Close();
        }
        if (window == null)
        {
            return;
        }
        window.Show();
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }
        window.Activate();
    }
}
