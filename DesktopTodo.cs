using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;
using Path = System.IO.Path;

[assembly: AssemblyTitle("流光日程")]
[assembly: AssemblyDescription("原生 Windows 桌面日程与待办小组件")]
[assembly: AssemblyProduct("流光日程 · 玻璃版")]
[assembly: AssemblyVersion("3.0.0.0")]
[assembly: AssemblyFileVersion("3.0.0.0")]

public sealed partial class TaskItem : INotifyPropertyChanged
{
    internal static Brush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    internal static Brush PersonalCategoryBrush = CreateFrozenBrush(Color.FromRgb(40, 108, 145));
    static readonly Brush WorkCategoryBrush = CreateFrozenBrush(Color.FromRgb(96, 127, 242));
    static readonly Brush LifeCategoryBrush = CreateFrozenBrush(Color.FromRgb(70, 181, 139));
    static readonly Brush ImportantCategoryBrush = CreateFrozenBrush(Color.FromRgb(240, 109, 109));

    string id, title, dueDate, dueTime, category, repeat, location, notes, notified;
    bool isDone, isAwaitingReview, recurrenceCreated;
    int reminder;

    public TaskItem()
    {
        id = Guid.NewGuid().ToString();
        title = "";
        dueDate = DateTime.Today.ToString("yyyy-MM-dd");
        dueTime = "";
        category = "个人";
        repeat = "不重复";
        location = "";
        notes = "";
        notified = "";
        reminder = -1;
    }

    public string Id
    {
        get { return id; }
        set { Set(ref id, value); }
    }

    public string Title
    {
        get { return title; }
        set { Set(ref title, value ?? ""); }
    }

    public bool IsDone
    {
        get { return isDone; }
        set { SetState(value, value ? false : isAwaitingReview); }
    }

    public bool IsAwaitingReview
    {
        get { return isAwaitingReview; }
        set { SetState(value ? false : isDone, value); }
    }

    public void SetState(bool done, bool awaitingReview)
    {
        if (done)
        {
            awaitingReview = false;
        }
        if (isDone == done && isAwaitingReview == awaitingReview)
        {
            return;
        }
        isDone = done;
        isAwaitingReview = awaitingReview;
        Notify("IsDone");
        Notify("IsAwaitingReview");
        Notify("StatusText");
        RefreshPlanning();
        Notify("State");
    }

    [ScriptIgnore]
    public string StatusText
    {
        get
        {
            return IsDone ? "已完成" : IsAwaitingReview ? "已完成待确认" : "待完成";
        }
    }

    public string DueDate
    {
        get { return dueDate; }
        set
        {
            Set(ref dueDate, value ?? "");
            Notify("Meta");
        }
    }

    public string DueTime
    {
        get { return dueTime; }
        set
        {
            Set(ref dueTime, value ?? "");
            Notify("Meta");
        }
    }

    public string Category
    {
        get { return category; }
        set
        {
            Set(ref category, value ?? "个人");
            Notify("Meta");
            Notify("CategoryBrush");
        }
    }

    public string Repeat
    {
        get { return repeat; }
        set
        {
            Set(ref repeat, value ?? "不重复");
            Notify("Meta");
        }
    }

    public int Reminder
    {
        get { return reminder; }
        set { Set(ref reminder, value); }
    }

    public string Location
    {
        get { return location; }
        set
        {
            Set(ref location, value ?? "");
            Notify("Meta");
        }
    }

    public string Notes
    {
        get { return notes; }
        set
        {
            Set(ref notes, value ?? "");
            Notify("NotePreview");
            Notify("HasNotes");
        }
    }

    public string Notified
    {
        get { return notified; }
        set { Set(ref notified, value ?? ""); }
    }

    public bool RecurrenceCreated
    {
        get { return recurrenceCreated; }
        set { Set(ref recurrenceCreated, value); }
    }

    [ScriptIgnore]
    public Brush CategoryBrush
    {
        get
        {
            if (Category == "工作") return WorkCategoryBrush;
            if (Category == "生活") return LifeCategoryBrush;
            if (Category == "重要") return ImportantCategoryBrush;
            return PersonalCategoryBrush;
        }
    }

    public void RefreshCategoryBrush()
    {
        Notify("CategoryBrush");
    }

    [ScriptIgnore]
    public string Meta
    {
        get
        {
            var parts = new List<string>();
            DateTime date;
            if (Unscheduled)
            {
                parts.Add("尚未安排");
            }
            else if (DateTime.TryParseExact(
                DueDate,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out date))
            {
                parts.Add(date.ToString("M月d日 ddd", CultureInfo.GetCultureInfo("zh-CN")));
            }
            if (!String.IsNullOrEmpty(DueTime)) parts.Add(DueTime);
            if (!String.IsNullOrEmpty(Category)) parts.Add(Category);
            if (!String.IsNullOrEmpty(Location)) parts.Add(Location);
            if (!String.IsNullOrEmpty(Repeat) && Repeat != "不重复") parts.Add(Repeat);
            return String.Join(" · ", parts);
        }
    }

    [ScriptIgnore]
    public bool HasNotes
    {
        get { return !String.IsNullOrWhiteSpace(Notes); }
    }

    [ScriptIgnore]
    public string NotePreview
    {
        get
        {
            return HasNotes
                ? String.Join(" ", Notes.Trim().Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
                : "";
        }
    }

    public event PropertyChangedEventHandler PropertyChanged;

    void Notify(string name)
    {
        var handler = PropertyChanged;
        if (handler != null)
        {
            handler(this, new PropertyChangedEventArgs(name));
        }
    }

    void Set<T>(ref T field, T value, [CallerMemberName] string name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }
        field = value;
        Notify(name);
    }
}

public sealed class WindowSettings
{
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Topmost { get; set; }
    public string Theme { get; set; }
    public double Opacity { get; set; }
    public string AccentColor { get; set; }
}

public sealed class DayEntry
{
    public string Display { get; set; }
    public string NotePreview { get; set; }
    public bool HasNotes { get; set; }
    public TaskItem Task { get; set; }
}

internal static class TaskStorage
{
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
    const string FileMutexName = @"Local\DesktopTodoWidget_Glass_TaskFile_1";

    public static List<TaskItem> Read(string path)
    {
        var result = new List<TaskItem>();
        if (!File.Exists(path))
        {
            return result;
        }

        object raw = Json.DeserializeObject(File.ReadAllText(path, Encoding.UTF8));
        object[] items = raw as object[];
        if (items != null)
        {
            foreach (object item in items)
            {
                TaskItem task = Json.ConvertToType<TaskItem>(item);
                if (task == null)
                {
                    throw new InvalidDataException("任务列表包含空条目");
                }
                Normalize(task);
                result.Add(task);
            }
        }
        else if (raw is Dictionary<string, object>)
        {
            TaskItem task = Json.ConvertToType<TaskItem>(raw);
            Normalize(task);
            result.Add(task);
        }
        else
        {
            throw new InvalidDataException("任务文件不是任务列表或任务对象");
        }

        return result;
    }

    public static void Write(string path, IEnumerable<TaskItem> tasks)
    {
        string temporary = path + ".tmp";
        byte[] bytes = Utf8NoBom.GetBytes(Json.Serialize(tasks.ToList()));
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(true);
        }

        if (File.Exists(path))
        {
            File.Replace(temporary, path, null);
        }
        else
        {
            File.Move(temporary, path);
        }
    }

    public static void Save(string path, IEnumerable<TaskItem> tasks)
    {
        using (var mutex = new Mutex(false, FileMutexName))
        {
            bool acquired = false;
            try
            {
                try
                {
                    acquired = mutex.WaitOne(TimeSpan.FromSeconds(5));
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                }

                if (!acquired)
                {
                    throw new TimeoutException("等待任务文件锁超时");
                }

                var list = tasks.ToList();
                var disk = Read(path).GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First());
                foreach (TaskItem item in list)
                {
                    TaskItem previous;
                    if (disk.TryGetValue(item.Id, out previous)
                        && previous.DueDate == item.DueDate
                        && previous.DueTime == item.DueTime
                        && previous.Reminder == item.Reminder
                        && previous.ReminderSnoozeUntil == item.ReminderSnoozeUntil
                        && !String.IsNullOrEmpty(previous.Notified))
                    {
                        item.Notified = previous.Notified;
                    }
                }

                BackupVault.Capture(path);
                Write(path, list);
            }
            finally
            {
                if (acquired)
                {
                    mutex.ReleaseMutex();
                }
            }
        }
    }

    public static bool IsReminderDue(TaskItem task, DateTime now)
    {
        if (task == null
            || task.IsDeleted
            || task.Unscheduled
            || task.IsDone
            || task.IsAwaitingReview
            || task.Reminder < 0
            || String.IsNullOrEmpty(task.DueTime))
        {
            return false;
        }

        DateTime snoozed;
        if (DateTime.TryParse(task.ReminderSnoozeUntil, out snoozed) && now < snoozed)
        {
            return false;
        }

        DateTime due;
        if (!DateTime.TryParseExact(
            task.DueDate + " " + task.DueTime,
            "yyyy-MM-dd HH:mm",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out due))
        {
            return false;
        }

        string key = due.ToString("s", CultureInfo.InvariantCulture);
        if (now < due.AddMinutes(-task.Reminder)
            || now - due >= TimeSpan.FromHours(24)
            || task.Notified == key)
        {
            return false;
        }

        return true;
    }

    public static TaskItem ClaimReminder(string path, string id, DateTime now)
    {
        using (var mutex = new Mutex(false, FileMutexName))
        {
            bool acquired = false;
            try
            {
                try
                {
                    acquired = mutex.WaitOne(TimeSpan.FromSeconds(5));
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                }

                if (!acquired)
                {
                    throw new TimeoutException("等待任务文件锁超时");
                }

                var list = Read(path);
                TaskItem task = list.FirstOrDefault(t => t.Id == id);
                if (!IsReminderDue(task, now))
                {
                    return null;
                }

                DateTime due = DateTime.ParseExact(
                    task.DueDate + " " + task.DueTime,
                    "yyyy-MM-dd HH:mm",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None);
                task.Notified = due.ToString("s", CultureInfo.InvariantCulture);
                Write(path, list);
                return task;
            }
            finally
            {
                if (acquired)
                {
                    mutex.ReleaseMutex();
                }
            }
        }
    }

    static void Normalize(TaskItem task)
    {
        if (String.IsNullOrEmpty(task.Id)) task.Id = Guid.NewGuid().ToString();
        if (task.Title == null) task.Title = "";
        if (String.IsNullOrEmpty(task.DueDate)) task.DueDate = DateTime.Today.ToString("yyyy-MM-dd");
        if (String.IsNullOrEmpty(task.Category)) task.Category = "个人";
        if (String.IsNullOrEmpty(task.Repeat)) task.Repeat = "不重复";
        if (task.DueTime == null) task.DueTime = "";
        if (task.Location == null) task.Location = "";
        if (task.Notes == null) task.Notes = "";
        if (task.Notified == null) task.Notified = "";
        PlanningRules.Normalize(task);
    }
}

internal sealed partial class DesktopTodoApp
{
    static Brush CreateFrozenBrush(Color color)
    {
        return TaskItem.CreateFrozenBrush(color);
    }

    readonly string folder, taskPath, settingsPath, logPath;
    readonly JavaScriptSerializer json = new JavaScriptSerializer();
    readonly bool selfTest, hoverTest, uiTest, previewTest;
    internal bool workspaceTest;

    Grid tabRailInner;
    Border activeTabPill, overlayScrim;
    Thumb opacityThumb;
    int lastOpacityReadout = -1, accentPickerVersion, scrimVersion;
    bool accentPickerOpen, opacityDragging, svDragging, hueSyncing;
    DateTime lastOpacityMotion = DateTime.MinValue;
    string pillMode = "";
    double pickerHue, pickerSat, pickerVal;

    Window window;
    ObservableCollection<TaskItem> tasks;
    ICollectionView view;
    string mode = "Agenda";
    bool loading, editing, suppressCalendarMouseUp, calendarMarkersQueued, tasksDirty;
    TaskItem editingTask;
    Rect lastNormalBounds = Rect.Empty;
    DateTime observedDate = DateTime.Today;
    EventHandler timeChangedHandler;
    PowerModeChangedEventHandler powerModeChangedHandler;

    Forms.NotifyIcon notifyIcon;
    DispatcherTimer reminderTimer, settingsTimer;
    Grid agendaPanel, calendarPanel;
    Border editorPanel, detailsPanel, settingsPanel, todayBadge, titleInputBorder, successToast, accentPickerPanel, accentLivePreview, svArea, svHueLayer;
    ScrollViewer editorScroll;
    ListBox taskList, dayList;
    TextBlock searchHint, headerTitle, emptyTitle, todayBadgeText, editorError, detailTitle, detailDateTime, detailCategoryRepeat, detailReminder, detailLocation, detailNotes, selectedDayHeading, calendarNavHint, accentColorLabel, accentInputHint, accentLiveHex;
    TextBox searchBox, editTitle, editLocation, editNotes, accentHexInput;
    StackPanel emptyState, pendingDigits, totalDigits, tabStrip;
    WrapPanel accentPalette;
    Slider opacitySlider, hueSlider;
    StackPanel opacityDigits;
    Ellipse svThumb;
    TaskItem detailsTask;
    System.Windows.Shapes.Path successPath;
    DispatcherTimer errorTimer, successTimer;
    int successVersion, errorVersion, lastPending = -1, lastTotal = -1, lastToday = -1, hourIndex, minuteIndex;
    string lastRevealedDay = "";
    Color accentColor = Color.FromRgb(40, 108, 145);

    readonly Dictionary<UIElement, int> overlayVersions = new Dictionary<UIElement, int>();
    readonly Dictionary<TextBlock, int> textVersions = new Dictionary<TextBlock, int>();
    readonly ConditionalWeakTable<Border, ComboBox> dropdownHooks = new ConditionalWeakTable<Border, ComboBox>();

    Button dateTodayButton;
    System.Windows.Controls.Calendar monthCalendar;
    DatePicker editDate;
    Button editHour, editMinute, accentColorButton;
    ComboBox editCategory, editRepeat, editReminder, themeSelect;
    Button agendaTab, todayTab, calendarTab, reviewTab, completedTab, pinButton;

    public DesktopTodoApp(bool test, bool hover = false, bool ui = false, bool preview = false)
    {
        selfTest = test;
        hoverTest = hover;
        uiTest = ui;
        previewTest = preview;
        folder = AppDomain.CurrentDomain.BaseDirectory;
        taskPath = Path.Combine(folder, "tasks.json");
        settingsPath = Path.Combine(folder, "widget-settings.json");
        logPath = Path.Combine(folder, "流光日程-错误日志.txt");
    }

    T Find<T>(string name) where T : class
    {
        T value = window.FindName(name) as T;
        if (value == null)
        {
            throw new InvalidOperationException("找不到控件：" + name);
        }
        return value;
    }

    public void Run()
    {
        using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("UI.xaml"))
        {
            if (stream == null)
            {
                throw new InvalidOperationException("找不到 UI.xaml");
            }
            window = (Window)XamlReader.Load(stream);
        }

        Resolve();
        ResolveGlass();
        LoadSettings();
        if (previewTest)
        {
            LoadPreviewTasks();
        }
        else
        {
            LoadTasks();
        }

        Bind();
        Wire();
        InitializeWorkspace();
        StartNotifications();
        UpdateTabs();
        RefreshDay();
        UpdateSummary();

        if (workspaceTest)
        {
            window.ContentRendered += RunWorkspaceChecks;
        }
        else if (previewTest)
        {
            window.ContentRendered += RunPreview;
        }
        else if (uiTest)
        {
            window.ContentRendered += RunUiTest;
        }
        else if (hoverTest)
        {
            window.ContentRendered += RunHoverTest;
        }
        else if (selfTest)
        {
            window.ContentRendered += RunSelfTest;
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.DispatcherUnhandledException += delegate(object o, DispatcherUnhandledExceptionEventArgs e)
        {
            Log(e.Exception);
            e.Handled = true;
            MessageBox.Show("操作失败，程序已保护性恢复。详情见错误日志。", "流光日程");
        };
        app.Run(window);
    }

    void LoadPreviewTasks()
    {
        string day = DateTime.Today.ToString("yyyy-MM-dd");
        string tomorrow = DateTime.Today.AddDays(1).ToString("yyyy-MM-dd");
        tasks = new ObservableCollection<TaskItem>
        {
            new TaskItem
            {
                Title = "产品方案 · 等待评审意见",
                DueDate = day,
                DueTime = "09:00",
                Category = "工作",
                IsAwaitingReview = true,
                Reviewer = "项目负责人",
                SubmittedAt = DateTime.Today.AddDays(-3).ToString("o"),
                ExecutedAt = DateTime.Today.AddDays(-3).ToString("o"),
                FollowUpDate = day,
                ReviewNotes = "材料已发送，确认评审时间后补充最终意见。",
                Project = "产品迭代",
                Priority = 3,
                DeadlineDate = tomorrow,
                Notes = "初版方案与交互说明已完成，等待审核通过后归档。",
                Checklist = new List<ChecklistItem>
                {
                    new ChecklistItem { Text = "准备评审材料", Done = true },
                    new ChecklistItem { Text = "核对最终修改意见" }
                }
            },
            new TaskItem
            {
                Title = "整理本周计划与关键节点",
                DueDate = day,
                DueTime = "10:00",
                Category = "工作",
                Project = "产品迭代",
                DeadlineDate = day,
                Priority = 3,
                EstimateMinutes = 45,
                Notes = "先梳理交付范围，再确认需要协作的事项。",
                Checklist = new List<ChecklistItem>
                {
                    new ChecklistItem { Text = "整理任务范围" },
                    new ChecklistItem { Text = "确认负责人" }
                },
                Repeat = "每周"
            },
            new TaskItem
            {
                Title = "完善交互细节与回归验证",
                DueDate = tomorrow,
                EndDate = DateTime.Today.AddDays(2).ToString("yyyy-MM-dd"),
                DueTime = "14:30",
                Category = "工作",
                Project = "产品迭代",
                EstimateMinutes = 90,
                DeadlineDate = DateTime.Today.AddDays(3).ToString("yyyy-MM-dd"),
                Tags = "设计,本周"
            },
            new TaskItem
            {
                Title = "散步与阅读",
                DueDate = day,
                DueTime = "19:00",
                Category = "生活",
                EstimateMinutes = 30
            },
            new TaskItem
            {
                Title = "有空时整理资料目录",
                Unscheduled = true
            },
            new TaskItem
            {
                Title = "误删的会议准备事项",
                DeletedAt = DateTime.Now.ToString("o"),
                Category = "工作"
            }
        };
    }

    void RunPreview(object sender, EventArgs e)
    {
        window.ContentRendered -= RunPreview;
        var steps = new Queue<Action>();
        steps.Enqueue(delegate
        {
            window.Width = 640;
            window.Height = 880;
            accentColor = Color.FromRgb(40, 108, 145);
            themeSelect.SelectedIndex = 0;
            opacitySlider.Value = 80;
            ApplyAppearance();
            Find<TextBlock>("DateText").Text = DateTime.Today.ToString("M月d日") + " · 演示数据";
            SetMode("Agenda");
        });
        steps.Enqueue(delegate { SavePreview("v3-home"); SetMode("Week"); });
        steps.Enqueue(delegate { SavePreview("v3-week"); SetMode("Review"); });
        steps.Enqueue(delegate { SavePreview("v3-review"); ShowDetails(tasks.First(x => x.IsAwaitingReview)); });
        steps.Enqueue(delegate { SavePreview("v3-details"); HideOverlays(); ShowEditor(tasks.First(x => x.Title.StartsWith("整理本周"))); });
        steps.Enqueue(delegate { SavePreview("v3-editor"); HideOverlays(); ShowQuickAdd(); VisualChild<TextBox>(auxBody).Text = "明天下午三点 提交报告 #工作\n每周三 09:15 项目例会\n有空再整理的想法"; });
        steps.Enqueue(delegate { SavePreview("v3-quick"); HideOverlays(); ShowDataCenter(); });
        steps.Enqueue(delegate { SavePreview("v3-data"); HideOverlays(); window.Width = 1000; window.Height = 800; themeSelect.SelectedIndex = 1; ApplyAppearance(); SetMode("Week"); });
        steps.Enqueue(delegate { SavePreview("v3-week-wide-dark"); window.Width = 380; window.Height = 640; SetMode("Agenda"); });
        steps.Enqueue(delegate { SavePreview("v3-compact-dark"); ShowDetails(tasks.First(x => x.IsAwaitingReview)); });
        steps.Enqueue(delegate { SavePreview("v3-compact-details-dark"); });

        Action advance = null;
        advance = delegate
        {
            try
            {
                if (steps.Count == 0)
                {
                    Environment.ExitCode = 0;
                    window.Close();
                    return;
                }
                steps.Dequeue()();
                RunLater(320, advance);
            }
            catch (Exception ex)
            {
                Log(ex);
                Environment.ExitCode = 53;
                window.Close();
            }
        };
        advance();
    }

    void SavePreview(string name)
    {
        FrameworkElement root = (FrameworkElement)window.Content;
        root.UpdateLayout();
        int width = (int)Math.Ceiling(root.ActualWidth);
        int height = (int)Math.Ceiling(root.ActualHeight);

        var content = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        content.Render(root);

        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            dc.DrawRectangle(
                new LinearGradientBrush(Color.FromRgb(223, 213, 208), Color.FromRgb(123, 151, 177), new Point(0, 0), new Point(1, 1)),
                null,
                new Rect(0, 0, width, height));
            dc.DrawImage(content, new Rect(0, 0, width, height));
        }

        var output = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        output.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(output));
        string preview = Path.Combine(folder, "preview");
        Directory.CreateDirectory(preview);
        using (Stream stream = File.Create(Path.Combine(preview, name + ".png")))
        {
            encoder.Save(stream);
        }
    }

    void RunUiTest(object sender, EventArgs e)
    {
        window.ContentRendered -= RunUiTest;
        SetMode("Today");
        bool blurred = headerTitle.Effect is BlurEffect;
        ShowEditor(null);
        bool tall = editHour.Height > 44 || editMinute.Height > 44;

        IntPtr probe = CreateRectRgn(0, 0, 1, 1);
        int shape = GetWindowRgn(new WindowInteropHelper(window).Handle, probe);
        DeleteObject(probe);
        bool corners = window.AllowsTransparency
            && shape == 0
            && window.Background == Brushes.Transparent
            && CornerPixelsAreTransparent();

        editDate.SelectedDate = DateTime.Today.AddDays(1);
        editDate.IsDropDownOpen = true;

        RunLater(100, delegate
        {
            Popup popup = editDate.Template.FindName("PART_Popup", editDate) as Popup;
            Border shell = popup == null ? null : popup.Child as Border;
            var calendar = popup == null ? null : VisualChild<System.Windows.Controls.Calendar>(popup.Child);
            bool styled = shell != null && shell.Tag as string == "StyledDatePopup" && calendar != null;

            bool headerWorks = false;
            if (calendar != null)
            {
                calendar.ApplyTemplate();
                calendar.UpdateLayout();
                var item = calendar.Template.FindName("PART_CalendarItem", calendar) as CalendarItem;
                if (item != null)
                {
                    item.ApplyTemplate();
                    Button header = item.Template.FindName("PART_HeaderButton", item) as Button;
                    if (header != null)
                    {
                        header.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        headerWorks = calendar.DisplayMode == CalendarMode.Year;
                        calendar.DisplayMode = CalendarMode.Month;
                    }
                }
            }

            if (calendar != null)
            {
                calendar.SelectedDate = DateTime.Today.AddDays(2);
            }
            bool selected = editDate.SelectedDate == DateTime.Today.AddDays(2);

            Button today = dateTodayButton;
            if (today != null)
            {
                today.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }

            accentColor = Color.FromRgb(255, 220, 80);
            themeSelect.SelectedIndex = 1;
            ApplyAppearance();
            bool contrast = TextContrastValid();

            themeSelect.SelectedIndex = 0;
            ApplyAppearance();
            contrast = contrast && TextContrastValid();

            accentColorButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            accentHexInput.Text = "#20C0A0";
            Find<Button>("ApplyAccentButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            bool picker = accentPickerPanel.Visibility == Visibility.Visible
                && accentColor == Color.FromRgb(32, 192, 160)
                && accentColorLabel.Text.Contains("#20C0A0")
                && accentPalette.Children.Count == 8
                && accentLiveHex.Text.Contains("#20C0A0")
                && window.FindName("OpenSystemPalette") != null
                && ((SolidColorBrush)window.Resources["AccentBadgeBrush"]).Color == accentColor
                && window.Resources["SurfaceBrush"] is LinearGradientBrush;

            opacitySlider.Value = 75;
            AttachOpacityThumb();
            MoveTabPill(false);
            double pillX = todayTab.TransformToAncestor(tabRailInner).Transform(new Point(0, 0)).X;
            bool readout = String.Join("", opacityDigits.Children.OfType<TextBlock>().Select(x => x.Text)) == "75"
                && opacityThumb != null;
            bool ambient = window.Resources["GlassAmbientBrush"] is RadialGradientBrush
                && window.Resources["ContentWellBrush"] is SolidColorBrush;
            bool pill = Math.Abs(Motion.Translate(activeTabPill).X - pillX) < 0.5
                && activeTabPill.Width > 0;

            ApplyTextRendering(1.5);
            bool dpiIdeal = TextOptions.GetTextFormattingMode(window) == TextFormattingMode.Ideal;
            ApplyTextRendering(1.0);
            bool dpiDisplay = TextOptions.GetTextFormattingMode(window) == TextFormattingMode.Display;
            ApplyTextRendering(VisualTreeHelper.GetDpi(window).DpiScaleX);

            Environment.ExitCode = blurred ? 41
                : tall ? 42
                : !corners ? 43
                : !styled ? 44
                : !headerWorks ? 50
                : !selected ? 49
                : today == null ? 46
                : editDate.SelectedDate != DateTime.Today ? 47
                : editDate.IsDropDownOpen ? 48
                : !contrast ? 45
                : !picker ? 51
                : !readout ? 52
                : !ambient ? 53
                : !pill ? 54
                : !dpiIdeal ? 55
                : !dpiDisplay ? 56
                : 0;
            window.Close();
        });
    }

    void Resolve()
    {
        agendaPanel = Find<Grid>("AgendaPanel");
        calendarPanel = Find<Grid>("CalendarPanel");
        editorPanel = Find<Border>("EditorPanel");
        detailsPanel = Find<Border>("DetailsPanel");
        settingsPanel = Find<Border>("SettingsPanel");
        todayBadge = Find<Border>("TodayBadge");
        todayBadgeText = Find<TextBlock>("TodayBadgeText");
        titleInputBorder = Find<Border>("TitleInputBorder");
        editorScroll = Find<ScrollViewer>("EditorScroll");
        editorError = Find<TextBlock>("EditorError");
        successToast = Find<Border>("SuccessToast");
        successPath = Find<System.Windows.Shapes.Path>("SuccessPath");
        taskList = Find<ListBox>("TaskList");
        dayList = Find<ListBox>("DayList");
        selectedDayHeading = Find<TextBlock>("SelectedDayHeading");
        calendarNavHint = Find<TextBlock>("CalendarNavHint");
        searchBox = Find<TextBox>("SearchBox");
        searchHint = Find<TextBlock>("SearchHint");
        headerTitle = Find<TextBlock>("HeaderTitle");
        emptyTitle = Find<TextBlock>("EmptyTitle");
        pendingDigits = Find<StackPanel>("PendingDigits");
        totalDigits = Find<StackPanel>("TotalDigits");
        tabStrip = Find<StackPanel>("TabStrip");
        emptyState = Find<StackPanel>("EmptyState");
        monthCalendar = Find<System.Windows.Controls.Calendar>("MonthCalendar");
        editDate = Find<DatePicker>("EditDate");
        editTitle = Find<TextBox>("EditTitle");
        editHour = Find<Button>("EditHour");
        editMinute = Find<Button>("EditMinute");
        accentColorButton = Find<Button>("AccentColorButton");
        accentColorLabel = Find<TextBlock>("AccentColorLabel");
        accentPickerPanel = Find<Border>("AccentPickerPanel");
        accentPalette = Find<WrapPanel>("AccentPalette");
        accentHexInput = Find<TextBox>("AccentHexInput");
        accentInputHint = Find<TextBlock>("AccentInputHint");
        accentLivePreview = Find<Border>("AccentLivePreview");
        accentLiveHex = Find<TextBlock>("AccentLiveHex");
        hueSlider = Find<Slider>("HueSlider");
        svArea = Find<Border>("SvArea");
        svHueLayer = Find<Border>("SvHueLayer");
        svThumb = Find<Ellipse>("SvThumb");
        editLocation = Find<TextBox>("EditLocation");
        editNotes = Find<TextBox>("EditNotes");
        editCategory = Find<ComboBox>("EditCategory");
        editRepeat = Find<ComboBox>("EditRepeat");
        editReminder = Find<ComboBox>("EditReminder");
        themeSelect = Find<ComboBox>("ThemeSelect");
        opacitySlider = Find<Slider>("OpacitySlider");
        opacityDigits = Find<StackPanel>("OpacityDigits");
        detailTitle = Find<TextBlock>("DetailTitle");
        detailDateTime = Find<TextBlock>("DetailDateTime");
        detailCategoryRepeat = Find<TextBlock>("DetailCategoryRepeat");
        detailReminder = Find<TextBlock>("DetailReminder");
        detailLocation = Find<TextBlock>("DetailLocation");
        detailNotes = Find<TextBlock>("DetailNotes");
        agendaTab = Find<Button>("AgendaTab");
        todayTab = Find<Button>("TodayTab");
        calendarTab = Find<Button>("CalendarTab");
        reviewTab = Find<Button>("ReviewTab");
        completedTab = Find<Button>("CompletedTab");
        pinButton = Find<Button>("PinButton");

        observedDate = DateTime.Today;
        Find<TextBlock>("DateText").Text = DateTime.Now.ToString("M月d日 dddd", CultureInfo.GetCultureInfo("zh-CN"));
        monthCalendar.SelectedDate = DateTime.Today;
        BuildTimes();
        BuildAccentPalette();
        window.Resources["GlassNoiseBrush"] = CreateGlassNoiseBrush();
    }

    void ResolveGlass()
    {
        tabRailInner = Find<Grid>("TabRailInner");
        activeTabPill = Find<Border>("ActiveTabPill");
        overlayScrim = Find<Border>("OverlayScrim");
    }

    void UpdateHeaderDate()
    {
        if (previewTest || window == null)
        {
            return;
        }
        TextBlock dateText = window.FindName("DateText") as TextBlock;
        if (dateText != null)
        {
            dateText.Text = DateTime.Now.ToString("M月d日 dddd", CultureInfo.GetCultureInfo("zh-CN"));
        }
    }

    internal void SyncDateRollover(bool forceRefresh)
    {
        if (previewTest || window == null || tasks == null)
        {
            return;
        }

        DateTime today = DateTime.Today;
        bool dateChanged = today != observedDate;
        if (!dateChanged && !forceRefresh)
        {
            return;
        }

        DateTime previousDate = observedDate;
        observedDate = today;
        UpdateHeaderDate();

        if (dateChanged)
        {
            if (monthCalendar != null
                && monthCalendar.SelectedDate.HasValue
                && monthCalendar.SelectedDate.Value.Date == previousDate)
            {
                monthCalendar.SelectedDate = today;
                monthCalendar.DisplayDate = today;
            }

            DateTime previousMonday = previousDate.AddDays(-(((int)previousDate.DayOfWeek + 6) % 7));
            if (weekStart == previousMonday)
            {
                weekStart = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
            }
        }

        RefreshAll();
    }

    void MoveTabPill(bool animate)
    {
        if (tabRailInner == null || !tabRailInner.IsLoaded)
        {
            return;
        }
        Button selected = mode == "Today" ? todayTab
            : mode == "Calendar" ? calendarTab
            : mode == "Review" ? reviewTab
            : mode == "Completed" ? completedTab
            : agendaTab;
        if (selected.ActualWidth < 1)
        {
            return;
        }

        double x = selected.TransformToAncestor(tabRailInner).Transform(new Point(0, 0)).X;
        double width = selected.ActualWidth;
        TranslateTransform shift = Motion.Translate(activeTabPill);
        if (!animate || pillMode == "" || !Motion.Enabled)
        {
            shift.BeginAnimation(TranslateTransform.XProperty, null);
            activeTabPill.BeginAnimation(FrameworkElement.WidthProperty, null);
            shift.X = x;
            activeTabPill.Width = width;
            activeTabPill.Height = selected.ActualHeight;
        }
        else
        {
            Motion.Tween(shift, TranslateTransform.XProperty, shift.X, x, Motion.Fast);
            Motion.Tween(activeTabPill, FrameworkElement.WidthProperty, activeTabPill.Width, width, Motion.Fast);
        }
        pillMode = mode;
    }

    void UpdateOpacityReadout()
    {
        int value = (int)Math.Round(opacitySlider.Value);
        if (value == lastOpacityReadout || opacityDigits == null)
        {
            return;
        }

        bool animate = lastOpacityReadout >= 0
            && opacityDigits.IsLoaded
            && Motion.Enabled
            && (DateTime.UtcNow - lastOpacityMotion).TotalMilliseconds >= 40;
        lastOpacityReadout = value;

        string text = value.ToString(CultureInfo.InvariantCulture);
        opacityDigits.Children.Clear();
        int index = 0;
        foreach (char ch in text)
        {
            var digit = new TextBlock
            {
                Text = ch.ToString(),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                FontFamily = new FontFamily("Consolas")
            };
            digit.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextBrush");
            opacityDigits.Children.Add(digit);

            if (animate)
            {
                int delay = index * Motion.Stagger;
                TextBlock host = digit;
                RunLater(delay, delegate
                {
                    if (host.Parent != opacityDigits)
                    {
                        return;
                    }
                    var shift = Motion.Translate(host);
                    Motion.Tween(host, UIElement.OpacityProperty, 0, 1, Motion.Quick);
                    Motion.Tween(shift, TranslateTransform.YProperty, 8, 0, Motion.Quick);
                });
            }
            index++;
        }

        if (animate)
        {
            lastOpacityMotion = DateTime.UtcNow;
        }
    }

    void AttachOpacityThumb()
    {
        if (opacityThumb != null)
        {
            return;
        }
        opacitySlider.ApplyTemplate();
        opacityThumb = VisualChild<Thumb>(opacitySlider);
        if (opacityThumb == null)
        {
            return;
        }
        opacityThumb.DragStarted += delegate { ScaleOpacityThumb(1.13); };
        opacityThumb.DragCompleted += delegate { ScaleOpacityThumb(1); };
    }

    void ScaleOpacityThumb(double target)
    {
        if (opacityThumb == null)
        {
            return;
        }
        ScaleTransform scale = Motion.Scale(opacityThumb);
        Motion.Tween(scale, ScaleTransform.ScaleXProperty, scale.ScaleX, target, Motion.Quick);
        Motion.Tween(scale, ScaleTransform.ScaleYProperty, scale.ScaleY, target, Motion.Quick);
    }

    static Brush CreateGlassNoiseBrush()
    {
        var random = new Random(20260916);
        byte[] pixels = new byte[64 * 64 * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            byte tone = (byte)(random.Next(2) == 0 ? 0 : 255);
            pixels[i] = pixels[i + 1] = pixels[i + 2] = tone;
            pixels[i + 3] = 8;
        }
        var bitmap = BitmapSource.Create(64, 64, 96, 96, PixelFormats.Bgra32, null, pixels, 64 * 4);
        bitmap.Freeze();
        var brush = new ImageBrush(bitmap)
        {
            TileMode = TileMode.Tile,
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, 64, 64),
            Stretch = Stretch.None
        };
        brush.Freeze();
        return brush;
    }

    void BuildTimes()
    {
        SetTimeValue(false, 0, false);
        SetTimeValue(true, 0, false);
        foreach (Button wheel in new[] { editHour, editMinute })
        {
            wheel.PreviewMouseWheel += ScrollTimeWheel;
            wheel.Click += delegate(object sender, RoutedEventArgs e) { StepTime((Button)sender, 1); };
            wheel.PreviewMouseRightButtonUp += delegate(object sender, MouseButtonEventArgs e)
            {
                StepTime((Button)sender, -1);
                e.Handled = true;
            };
            wheel.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Up || e.Key == Key.Down)
                {
                    StepTime((Button)sender, e.Key == Key.Up ? 1 : -1);
                    e.Handled = true;
                }
            };
        }
    }

    bool CornerPixelsAreTransparent()
    {
        FrameworkElement root = window.Content as FrameworkElement;
        if (root == null)
        {
            return false;
        }
        root.UpdateLayout();
        int width = (int)Math.Ceiling(root.ActualWidth);
        int height = (int)Math.Ceiling(root.ActualHeight);
        if (width < 44 || height < 44)
        {
            return false;
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        byte[] pixels = new byte[width * height * 4];
        bitmap.CopyPixels(pixels, width * 4, 0);

        Func<int, int, byte> alpha = (x, y) => pixels[(y * width + x) * 4 + 3];
        return alpha(0, 0) <= 2
            && alpha(width - 1, 0) <= 2
            && alpha(0, height - 1) <= 2
            && alpha(width - 1, height - 1) <= 2
            && alpha(width / 2, height / 2) > 100;
    }

    void BuildAccentPalette()
    {
        foreach (string hex in new[] { "#286C91", "#6576C7", "#AD6FA0", "#BC7858", "#438C73", "#577AA3", "#C45C6A", "#3F8F5A" })
        {
            Color swatch = (Color)ColorConverter.ConvertFromString(hex);
            var button = new Button
            {
                Background = CreateFrozenBrush(swatch),
                BorderBrush = (Brush)window.FindResource("BorderBrush"),
                Style = (Style)window.FindResource("PaletteButton"),
                Tag = swatch,
                ToolTip = hex,
                Margin = new Thickness(0, 0, 8, 8)
            };
            button.Click += delegate { SetAccent((Color)button.Tag, true); };
            accentPalette.Children.Add(button);
        }
    }

    string AccentHex()
    {
        return String.Format("#{0:X2}{1:X2}{2:X2}", accentColor.R, accentColor.G, accentColor.B);
    }

    void SetAccent(Color color, bool syncPicker)
    {
        accentColor = color;
        if (syncPicker)
        {
            ColorToHsv(color, out pickerHue, out pickerSat, out pickerVal);
            SyncPickerChrome();
        }
        ApplyAppearance();
        QueueSettings();
    }

    void SyncPickerChrome()
    {
        if (hueSlider == null)
        {
            return;
        }
        hueSyncing = true;
        if (Math.Abs(hueSlider.Value - pickerHue) > 0.5)
        {
            hueSlider.Value = pickerHue;
        }
        hueSyncing = false;

        if (svHueLayer != null)
        {
            svHueLayer.Background = CreateFrozenBrush(HsvToColor(pickerHue, 1, 1));
        }
        if (svArea != null && svThumb != null)
        {
            double sw = svArea.ActualWidth > 0 ? svArea.ActualWidth : 220;
            double sh = svArea.ActualHeight > 0 ? svArea.ActualHeight : 112;
            svThumb.Margin = new Thickness(pickerSat * sw - 7, (1 - pickerVal) * sh - 7, 0, 0);
        }
        if (accentLivePreview != null)
        {
            accentLivePreview.Background = CreateFrozenBrush(accentColor);
        }
        if (accentLiveHex != null)
        {
            accentLiveHex.Text = AccentHex();
        }
    }

    static void ColorToHsv(Color color, out double h, out double s, out double v)
    {
        double r = color.R / 255.0;
        double g = color.G / 255.0;
        double b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;
        h = 0;
        if (delta > 0)
        {
            if (max == r) h = 60 * (((g - b) / delta) % 6);
            else if (max == g) h = 60 * (((b - r) / delta) + 2);
            else h = 60 * (((r - g) / delta) + 4);
            if (h < 0) h += 360;
        }
        s = max <= 0 ? 0 : delta / max;
        v = max;
    }

    static Color HsvToColor(double h, double s, double v)
    {
        double c = v * s;
        double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
        double m = v - c;
        double r = 0, g = 0, b = 0;
        if (h < 60) { r = c; g = x; }
        else if (h < 120) { r = x; g = c; }
        else if (h < 180) { g = c; b = x; }
        else if (h < 240) { g = x; b = c; }
        else if (h < 300) { r = x; b = c; }
        else { r = c; b = x; }

        return Color.FromRgb(
            (byte)Math.Round((r + m) * 255),
            (byte)Math.Round((g + m) * 255),
            (byte)Math.Round((b + m) * 255));
    }

    void ApplyAccentFromPicker()
    {
        accentColor = HsvToColor(pickerHue, pickerSat, pickerVal);
        if (accentLivePreview != null)
        {
            accentLivePreview.Background = CreateFrozenBrush(accentColor);
        }
        if (accentLiveHex != null)
        {
            accentLiveHex.Text = AccentHex();
        }
        ApplyAppearance();
        QueueSettings();
    }

    void UpdateSvThumb(Point p)
    {
        double w = svArea.ActualWidth;
        double h = svArea.ActualHeight;
        if (w <= 0 || h <= 0 || svThumb == null)
        {
            return;
        }
        pickerSat = Math.Max(0, Math.Min(1, p.X / w));
        pickerVal = Math.Max(0, Math.Min(1, 1 - p.Y / h));
        svThumb.Margin = new Thickness(pickerSat * w - 7, (1 - pickerVal) * h - 7, 0, 0);
    }

    void HookSvPicker()
    {
        if (svArea == null)
        {
            return;
        }
        svArea.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
        {
            svDragging = true;
            svArea.CaptureMouse();
            UpdateSvThumb(e.GetPosition(svArea));
            ApplyAccentFromPicker();
            e.Handled = true;
        };
        svArea.MouseMove += delegate(object sender, MouseEventArgs e)
        {
            if (!svDragging)
            {
                return;
            }
            UpdateSvThumb(e.GetPosition(svArea));
            ApplyAccentFromPicker();
        };
        svArea.MouseLeftButtonUp += delegate(object sender, MouseButtonEventArgs e)
        {
            if (!svDragging)
            {
                return;
            }
            svDragging = false;
            svArea.ReleaseMouseCapture();
            SyncPickerChrome();
        };

        if (hueSlider != null)
        {
            hueSlider.ValueChanged += delegate
            {
                if (hueSyncing || svHueLayer == null)
                {
                    return;
                }
                pickerHue = hueSlider.Value;
                svHueLayer.Background = CreateFrozenBrush(HsvToColor(pickerHue, 1, 1));
                ApplyAccentFromPicker();
            };
        }

        Button openSystem = window.FindName("OpenSystemPalette") as Button;
        if (openSystem != null)
        {
            openSystem.Click += delegate
            {
                using (var dialog = new Forms.ColorDialog
                {
                    FullOpen = true,
                    Color = Drawing.Color.FromArgb(accentColor.R, accentColor.G, accentColor.B)
                })
                {
                    if (dialog.ShowDialog() == Forms.DialogResult.OK)
                    {
                        SetAccent(Color.FromRgb(dialog.Color.R, dialog.Color.G, dialog.Color.B), true);
                    }
                }
            };
        }
    }

    void ApplyAccentInput()
    {
        Color parsed;
        if (!TryAccent((accentHexInput.Text ?? "").Trim(), out parsed))
        {
            accentInputHint.Text = "请输入 #RRGGBB 格式的颜色";
            accentInputHint.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
            return;
        }
        SetAccent(parsed, true);
    }

    void ScrollTimeWheel(object sender, MouseWheelEventArgs e)
    {
        StepTime((Button)sender, e.Delta > 0 ? -1 : 1);
        e.Handled = true;
    }

    void StepTime(Button wheel, int step)
    {
        if (wheel == editMinute && hourIndex == 0)
        {
            return;
        }
        bool minute = wheel == editMinute;
        int count = minute ? 60 : 25;
        int delta = step * (minute && (Keyboard.Modifiers & ModifierKeys.Shift) == 0 ? 15 : 1);
        int index = (minute ? minuteIndex : hourIndex) + delta;
        SetTimeValue(minute, (index % count + count) % count, true);
    }

    void SetTimeValue(bool minute, int index, bool animate)
    {
        Button wheel = minute ? editMinute : editHour;
        if (minute)
        {
            minuteIndex = index;
        }
        else
        {
            hourIndex = index;
        }

        string next = minute
            ? (hourIndex == 0 ? "—" : index.ToString("00"))
            : index == 0 ? "全天" : (index - 1).ToString("00");

        if (!minute)
        {
            editMinute.IsEnabled = index > 0;
            editMinute.Content = index > 0 ? minuteIndex.ToString("00") : "—";
        }
        if (Convert.ToString(wheel.Content) == next)
        {
            return;
        }

        wheel.Content = next;
        if (animate && Motion.Enabled)
        {
            wheel.ApplyTemplate();
            ContentPresenter content = VisualChild<ContentPresenter>(wheel);
            if (content != null)
            {
                Motion.Enter(content, 150, 0, 4, 1, 0);
            }
        }
    }

    static T VisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            T match = child as T ?? VisualChild<T>(child);
            if (match != null)
            {
                return match;
            }
        }
        return null;
    }

    void LoadTasks()
    {
        loading = true;
        try
        {
            tasks = new ObservableCollection<TaskItem>(TaskStorage.Read(taskPath));
            foreach (TaskItem task in tasks)
            {
                task.PropertyChanged += Changed;
            }
        }
        catch (Exception ex)
        {
            Log(ex);
            if (selfTest || !TryRecoverAtStartup())
            {
                throw new InvalidDataException("无法读取 tasks.json；原数据已保留。可以从 backups 文件夹中的历史恢复点恢复。", ex);
            }
        }
        finally
        {
            loading = false;
        }
    }

    void Bind()
    {
        view = CollectionViewSource.GetDefaultView(tasks);
        view.Filter = Filter;
        view.SortDescriptions.Add(new SortDescription("DueDate", ListSortDirection.Ascending));
        view.SortDescriptions.Add(new SortDescription("SortOrder", ListSortDirection.Ascending));
        view.SortDescriptions.Add(new SortDescription("DueTime", ListSortDirection.Ascending));
        view.GroupDescriptions.Add(new PropertyGroupDescription("SectionHeading"));
        taskList.ItemsSource = view;
    }

    bool Filter(object o)
    {
        TaskItem task = o as TaskItem;
        return task != null && FilterWorkspace(task);
    }

    static bool Has(string source, string query)
    {
        return (source ?? "").IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0;
    }

    void Changed(object sender, PropertyChangedEventArgs e)
    {
        if (loading || editing || e.PropertyName != "State")
        {
            return;
        }
        TaskItem task = (TaskItem)sender;
        StampState(task);
        if (task.IsDone)
        {
            Next(task);
            if (!selfTest)
            {
                ShowSuccess();
            }
        }
        mutationLabel = "切换任务状态";
        tasksDirty = true;
        if (!selfTest)
        {
            SaveTasks();
        }
        UpdateSummary();
        window.Dispatcher.BeginInvoke(new Action(delegate
        {
            view.Refresh();
            RefreshDay();
            UpdateSummary();
            RefreshWorkspace();
        }), DispatcherPriority.ContextIdle);
    }

    void Next(TaskItem task)
    {
        if (task.RecurrenceCreated || task.Repeat == "不重复")
        {
            return;
        }
        PlanningRules.Normalize(task);
        TaskItem next = PlanningRules.CreateNext(task, DateTime.Today);
        if (next == null)
        {
            return;
        }
        loading = true;
        try
        {
            task.RecurrenceCreated = true;
            if (!tasks.Any(x => x.SeriesId == next.SeriesId && x.OccurrenceIndex == next.OccurrenceIndex))
            {
                next.PropertyChanged += Changed;
                tasks.Add(next);
                tasksDirty = true;
            }
        }
        finally
        {
            loading = false;
        }
    }

    void RunHoverTest(object s, EventArgs e)
    {
        window.ContentRendered -= RunHoverTest;
        var first = new TaskItem { Title = "Hover test first" };
        var second = new TaskItem { Title = "Hover test second" };
        tasks.Add(first);
        tasks.Add(second);
        view.Refresh();
        taskList.UpdateLayout();

        var row = taskList.ItemContainerGenerator.ContainerFromItem(first) as ListBoxItem;
        var next = taskList.ItemContainerGenerator.ContainerFromItem(second) as ListBoxItem;
        if (row == null || next == null)
        {
            Environment.ExitCode = 21;
            window.Close();
            return;
        }

        double before = next.PointToScreen(new Point(0, 0)).Y;
        row.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = UIElement.PreviewMouseMoveEvent });
        todayTab.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = UIElement.MouseEnterEvent });

        RunLater(420, delegate
        {
            double after = next.PointToScreen(new Point(0, 0)).Y;
            bool stable = Math.Abs(after - before) < 0.5
                && Math.Abs(Motion.Translate(todayTab).Y) < 0.01
                && Math.Abs(Motion.Scale(todayTab).ScaleX - 1) < 0.01;

            ShowEditor(null);
            editTitle.Text = "Time wheel test";
            SetTimeValue(false, 10, false);
            SetTimeValue(true, 30, false);
            ScrollTimeWheel(editHour, new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
            RunLater(280, delegate
            {
                SaveEditor();
                bool time = tasks.Any(x => x.Title == "Time wheel test" && x.DueTime == "10:30");
                Environment.ExitCode = !stable ? 22 : time ? 0 : 23;
                window.Close();
            });
        });
    }

    void RunSelfTest(object s, EventArgs e)
    {
        window.ContentRendered -= RunSelfTest;
        SetMode("Calendar");
        monthCalendar.ApplyTemplate();
        monthCalendar.UpdateLayout();
        var calendarItem = monthCalendar.Template.FindName("PART_CalendarItem", monthCalendar) as CalendarItem;
        if (calendarItem != null)
        {
            calendarItem.ApplyTemplate();
        }
        Grid monthView = calendarItem == null ? null : calendarItem.Template.FindName("PART_MonthView", calendarItem) as Grid;
        Grid yearView = calendarItem == null ? null : calendarItem.Template.FindName("PART_YearView", calendarItem) as Grid;
        Button headerButton = calendarItem == null ? null : calendarItem.Template.FindName("PART_HeaderButton", calendarItem) as Button;

        DateTime original = monthCalendar.SelectedDate ?? DateTime.Today;
        DateTime next = original.AddMonths(1);
        monthCalendar.DisplayDate = next;
        SyncDisplayedMonth();
        bool calendar = monthCalendar.SelectedDate.HasValue
            && monthCalendar.SelectedDate.Value.Year == next.Year
            && monthCalendar.SelectedDate.Value.Month == next.Month
            && selectedDayHeading.Text.Contains(next.ToString("yyyy年M月"));
        int calendarFailure = calendar ? 0 : 4;

        if (headerButton != null)
        {
            if (!TestCalendarPress(headerButton) && calendarFailure == 0) calendarFailure = 5;
        }
        else if (calendarFailure == 0)
        {
            calendarFailure = 6;
        }

        monthCalendar.UpdateLayout();
        UpdateCalendarNavigation();
        calendar = monthCalendar.DisplayMode == CalendarMode.Year
            && dayList.Visibility == Visibility.Collapsed
            && calendarNavHint.Visibility == Visibility.Visible
            && monthView != null
            && monthView.Visibility != Visibility.Visible
            && yearView != null
            && yearView.Visibility == Visibility.Visible
            && yearView.Children.Count >= 12;
        if (!calendar && calendarFailure == 0) calendarFailure = 7;

        if (headerButton != null)
        {
            if (!TestCalendarPress(headerButton) && calendarFailure == 0) calendarFailure = 8;
        }
        monthCalendar.UpdateLayout();
        calendar = monthCalendar.DisplayMode == CalendarMode.Decade
            && monthView.Visibility != Visibility.Visible
            && yearView.Visibility == Visibility.Visible
            && yearView.Children.Count >= 12;
        if (!calendar && calendarFailure == 0) calendarFailure = 9;

        var yearCell = yearView.Children.OfType<CalendarButton>().FirstOrDefault(x => x.DataContext is DateTime);
        if (yearCell != null)
        {
            DateTime chosen = (DateTime)yearCell.DataContext;
            if ((!TestCalendarPress(yearCell) || monthCalendar.DisplayMode != CalendarMode.Year || monthCalendar.DisplayDate.Year != chosen.Year) && calendarFailure == 0)
            {
                calendarFailure = 10;
            }
        }
        else if (calendarFailure == 0)
        {
            calendarFailure = 11;
        }

        var monthCell = yearView.Children.OfType<CalendarButton>().FirstOrDefault(x => x.DataContext is DateTime);
        if (monthCell != null)
        {
            DateTime chosen = (DateTime)monthCell.DataContext;
            if ((!TestCalendarPress(monthCell) || monthCalendar.DisplayMode != CalendarMode.Month || monthCalendar.SelectedDate.Value.Month != chosen.Month) && calendarFailure == 0)
            {
                calendarFailure = 12;
            }
        }
        else if (calendarFailure == 0)
        {
            calendarFailure = 13;
        }

        monthCalendar.DisplayMode = CalendarMode.Month;
        monthCalendar.DisplayDate = original;
        SyncDisplayedMonth();
        calendar = monthView.Visibility == Visibility.Visible && yearView.Visibility != Visibility.Visible;
        if (!calendar && calendarFailure == 0) calendarFailure = 14;

        SetMode("Agenda");
        SetMode("Calendar");
        SetMode("Today");
        SetMode("Completed");
        SetMode("Review");
        SetMode("Agenda");
        bool navigationStable = agendaPanel.Visibility == Visibility.Visible
            && calendarPanel.Visibility == Visibility.Collapsed
            && agendaPanel.Opacity == 1
            && VirtualizingPanel.GetScrollUnit(taskList) == ScrollUnit.Pixel
            && VirtualizingPanel.GetScrollUnit(dayList) == ScrollUnit.Pixel;

        var p = new TaskItem { Title = "__TEST__", Notes = "会议记录与下步安排", Repeat = "每天" };
        p.PropertyChanged += Changed;
        tasks.Add(p);
        SetMode("Calendar");
        monthCalendar.UpdateLayout();
        UpdateCalendarMarkers();

        var marked = monthView.Children.OfType<CalendarDayButton>().FirstOrDefault(x => x.DataContext is DateTime && ((DateTime)x.DataContext).Date == DateTime.Today);
        bool marker = marked != null && Convert.ToString(marked.Tag) == "HasEvents" && Convert.ToString(marked.ToolTip).Contains("项日程");
        bool note = dayList.ItemsSource.Cast<DayEntry>().Any(x => x.Task == p && x.HasNotes && x.NotePreview.Contains("会议记录"));

        int beforeReview = tasks.Count;
        p.IsAwaitingReview = true;
        RefreshDay();
        SetMode("Review");
        bool reviewList = view.Cast<object>().Contains(p);
        SetMode("Agenda");
        bool excludedFromAgenda = !view.Cast<object>().Contains(p);
        SetMode("Calendar");
        bool reviewState = !p.IsDone
            && p.IsAwaitingReview
            && tasks.Count == beforeReview
            && reviewList
            && excludedFromAgenda
            && dayList.ItemsSource.Cast<DayEntry>().Any(x => x.Task == p && x.Task.StatusText == "已完成待确认");

        var overflow = new List<TaskItem>();
        for (int i = 0; i < 14; i++)
        {
            var extra = new TaskItem { Title = "测试日程 " + i, DueDate = DateTime.Today.ToString("yyyy-MM-dd") };
            overflow.Add(extra);
            tasks.Add(extra);
        }
        RefreshDay();
        dayList.UpdateLayout();
        ScrollViewer dayViewer = VisualChild<ScrollViewer>(dayList);
        ListBoxItem firstDay = dayList.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem;
        ListBoxItem secondDay = dayList.ItemContainerGenerator.ContainerFromIndex(1) as ListBoxItem;
        bool dayLayout = dayViewer != null
            && dayViewer.ScrollableHeight > 0
            && firstDay != null
            && secondDay != null
            && Math.Abs(firstDay.ActualWidth - secondDay.ActualWidth) < 1
            && Find<Border>("DayScrollHint").Visibility == Visibility.Visible;

        foreach (TaskItem extra in overflow)
        {
            tasks.Remove(extra);
        }
        RefreshDay();

        SetMode("Agenda");
        view.Refresh();
        ShowDetails(p);
        bool detail = detailsPanel.Visibility == Visibility.Visible
            && detailTitle.Text == p.Title
            && Find<Button>("DetailPending").FontSize == Find<Button>("DetailReview").FontSize
            && Find<Button>("DetailReview").FontSize == Find<Button>("DetailDone").FontSize
            && ((SolidColorBrush)Find<Button>("DetailReview").Background).Color == ((SolidColorBrush)window.Resources["AccentBrush"]).Color;
        HideOverlays();

        ShowEditor(null);
        ShowTitleError();
        ClearTitleError();
        editCategory.ApplyTemplate();
        editCategory.IsDropDownOpen = true;
        Popup testPopup = editCategory.Template.FindName("PART_Popup", editCategory) as Popup;
        Border testBorder = testPopup == null ? null : testPopup.Child as Border;
        ScrollViewer testContent = testBorder == null ? null : testBorder.Child as ScrollViewer;
        if (testContent != null)
        {
            CloseDropdown(editCategory, testContent, false);
        }
        else
        {
            editCategory.IsDropDownOpen = false;
        }
        HideOverlays();
        ShowSuccess();
        SwapIcon(pinButton, Convert.ToString(pinButton.Content));

        window.Dispatcher.BeginInvoke(new Action(delegate
        {
            p.IsDone = true;
            window.Dispatcher.BeginInvoke(new Action(delegate
            {
                bool a = !view.Cast<object>().Contains(p);
                mode = "Completed";
                view.Refresh();
                bool b = view.Cast<object>().Contains(p);
                bool doneRepeats = p.IsDone
                    && !p.IsAwaitingReview
                    && tasks.Any(x => x != p && x.Title == p.Title && x.DueDate == DateTime.Today.AddDays(1).ToString("yyyy-MM-dd"));
                p.PropertyChanged -= Changed;
                tasks.Remove(p);
                RunLater(2100, delegate
                {
                    bool motion = editorPanel.Visibility == Visibility.Collapsed
                        && editorError.Visibility == Visibility.Collapsed
                        && successToast.Visibility == Visibility.Collapsed
                        && !editCategory.IsDropDownOpen;
                    Environment.ExitCode = a && b && detail && motion && marker && note && dayLayout && reviewState && navigationStable && doneRepeats && calendarFailure == 0
                        ? 0
                        : calendarFailure == 0 ? 3 : calendarFailure;
                    window.Close();
                });
            }), DispatcherPriority.ApplicationIdle);
        }), DispatcherPriority.Background);
    }

    bool TestCalendarPress(Button button)
    {
        var down = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = Mouse.PreviewMouseDownEvent
        };
        button.RaiseEvent(down);

        var up = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = Mouse.PreviewMouseUpEvent
        };
        button.RaiseEvent(up);
        return down.Handled && up.Handled;
    }

    void Wire()
    {
        Find<Grid>("DragBar").MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            }
            else
            {
                window.DragMove();
            }
        };

        Find<Button>("CloseButton").Click += delegate { window.Close(); };
        Find<Button>("MinButton").Click += delegate { window.WindowState = WindowState.Minimized; };
        pinButton.Click += delegate
        {
            window.Topmost = !window.Topmost;
            SwapIcon(pinButton, window.Topmost ? "◆" : "◇");
            SaveSettings();
        };

        Find<Button>("NewButton").Click += delegate { HideOverlays(); ShowEditor(null); };
        Find<Button>("CancelEditor").Click += delegate { CloseOverlay(editorPanel); };
        Find<Button>("SaveEditor").Click += delegate { SaveEditor(); };
        Find<Button>("SettingsButton").Click += delegate { HideOverlays(); OpenOverlay(settingsPanel, true); };
        Find<Button>("CloseSettings").Click += delegate { CloseOverlay(settingsPanel); SaveSettings(); };

        accentColorButton.Click += delegate
        {
            int version = ++accentPickerVersion;
            accentPickerOpen = !accentPickerOpen;
            if (accentPickerOpen)
            {
                accentPickerPanel.Visibility = Visibility.Visible;
                accentPickerPanel.IsHitTestVisible = true;
                accentHexInput.Text = AccentHex();
                ColorToHsv(accentColor, out pickerHue, out pickerSat, out pickerVal);
                SyncPickerChrome();
                Motion.Enter(accentPickerPanel, Motion.Fast, 0, 4, 0.97, 0);
            }
            else
            {
                accentPickerPanel.IsHitTestVisible = false;
                Motion.Exit(accentPickerPanel, delegate
                {
                    if (version == accentPickerVersion)
                    {
                        accentPickerPanel.Visibility = Visibility.Collapsed;
                        accentPickerPanel.IsHitTestVisible = true;
                    }
                }, Motion.Quick, 0, -4, 0.99, 0);
            }
        };

        Find<Button>("ApplyAccentButton").Click += delegate { ApplyAccentInput(); };
        accentHexInput.KeyDown += delegate(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                ApplyAccentInput();
                e.Handled = true;
            }
        };
        accentHexInput.TextChanged += delegate
        {
            accentInputHint.Text = "输入 #RRGGBB，可使用任意主题色";
            accentInputHint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        };

        Find<Button>("CloseDetails").Click += delegate { CloseOverlay(detailsPanel); };
        Find<Button>("DetailEdit").Click += delegate
        {
            TaskItem task = detailsTask;
            HideOverlays();
            if (task != null)
            {
                ShowEditor(task);
            }
        };
        Find<Button>("DetailPending").Click += delegate { ChangeDetailState(false, false, "Agenda"); };
        Find<Button>("DetailReview").Click += delegate { ChangeDetailState(false, true, "Review"); };
        Find<Button>("DetailDone").Click += delegate { ChangeDetailState(true, false, "Completed"); };

        themeSelect.SelectionChanged += delegate { ApplyAppearance(); QueueSettings(); };
        opacitySlider.PreviewMouseLeftButtonDown += delegate { opacityDragging = true; };
        opacitySlider.PreviewMouseLeftButtonUp += delegate
        {
            opacityDragging = false;
            ApplyAppearance();
            QueueSettings();
        };
        opacitySlider.ValueChanged += delegate
        {
            if (opacityDragging)
            {
                ApplyGlassOnly();
            }
            else
            {
                ApplyAppearance();
                QueueSettings();
            }
        };
        HookSvPicker();

        opacitySlider.Loaded += delegate { AttachOpacityThumb(); };
        window.ContentRendered += delegate
        {
            MoveTabPill(false);
            CaptureNormalBounds();
        };

        searchBox.TextChanged += delegate
        {
            searchHint.Visibility = searchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            view.Refresh();
            UpdateSummary();
            RefreshWorkspace();
        };

        agendaTab.Click += delegate { SetMode("Agenda"); };
        todayTab.Click += delegate { SetMode("Today"); };
        calendarTab.Click += delegate { SetMode("Calendar"); };
        reviewTab.Click += delegate { SetMode("Review"); };
        completedTab.Click += delegate { SetMode("Completed"); };

        monthCalendar.SelectedDatesChanged += delegate { RefreshDay(); };
        monthCalendar.PreviewMouseDown += CalendarHeaderMouseDown;
        monthCalendar.PreviewMouseUp += CalendarMouseUp;
        monthCalendar.PreviewKeyDown += CalendarHeaderKeyDown;
        monthCalendar.DisplayDateChanged += delegate { QueueCalendarSync(); };
        monthCalendar.DisplayModeChanged += delegate { UpdateCalendarNavigation(); QueueCalendarSync(); };
        monthCalendar.Loaded += delegate { QueueCalendarMarkers(); };

        editDate.CalendarOpened += delegate
        {
            window.Dispatcher.BeginInvoke(new Action(HookDatePickerCalendar), DispatcherPriority.Loaded);
        };

        taskList.AddHandler(Button.ClickEvent, new RoutedEventHandler(TaskButton));
        taskList.PreviewMouseLeftButtonUp += TaskCardClick;
        dayList.PreviewMouseLeftButtonUp += DayCardClick;
        taskList.Loaded += delegate { HookTransientScroll(taskList, Find<Border>("TaskScrollHint")); };
        dayList.Loaded += delegate { HookTransientScroll(dayList, Find<Border>("DayScrollHint")); };

        editTitle.TextChanged += delegate { ClearTitleError(); };
        foreach (ComboBox combo in new[] { editCategory, editRepeat, editReminder, themeSelect })
        {
            ComboBox local = combo;
            local.DropDownOpened += delegate { AnimateDropdown(local); };
        }

        window.SourceInitialized += delegate
        {
            HwndSource source = (HwndSource)PresentationSource.FromVisual(window);
            source.AddHook(WindowProc);
            EnableNativeResize();
            ApplyAppearance();
            ApplyTextRendering();
        };

        window.DpiChanged += delegate(object sender, DpiChangedEventArgs e)
        {
            ApplyTextRendering(e.NewDpi.DpiScaleX);
            window.Dispatcher.BeginInvoke(new Action(delegate { ClampToScreen(); }), DispatcherPriority.Loaded);
        };

        window.Activated += delegate { SyncDateRollover(false); };

        settingsTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        settingsTimer.Tick += delegate
        {
            settingsTimer.Stop();
            SaveSettings();
        };
        window.LocationChanged += ScheduleSettings;
        window.SizeChanged += ScheduleSettings;

        window.Closing += delegate
        {
            if (settingsTimer != null) settingsTimer.Stop();
            if (reminderTimer != null) reminderTimer.Stop();
            if (timeChangedHandler != null)
            {
                SystemEvents.TimeChanged -= timeChangedHandler;
                timeChangedHandler = null;
            }
            if (powerModeChangedHandler != null)
            {
                SystemEvents.PowerModeChanged -= powerModeChangedHandler;
                powerModeChangedHandler = null;
            }
            if (notifyIcon != null)
            {
                notifyIcon.Visible = false;
                notifyIcon.Dispose();
            }
            if (!selfTest)
            {
                if (tasksDirty)
                {
                    SaveTasks();
                }
                SaveSettings();
            }
        };
    }

    void TaskButton(object sender, RoutedEventArgs e)
    {
        DependencyObject d = e.OriginalSource as DependencyObject;
        while (d != null && !(d is Button))
        {
            d = VisualTreeHelper.GetParent(d);
        }
        Button button = d as Button;
        TaskItem task = button == null ? null : button.Tag as TaskItem;
        if (task == null)
        {
            return;
        }
        ClearDragState();
        if (button.Name == "EditTask")
        {
            HideOverlays();
            ShowEditor(task);
        }
        else if (button.Name == "DeleteTask")
        {
            DeleteOrRestore(task);
        }
        e.Handled = true;
    }

    void HookTransientScroll(ListBox list, Border hint)
    {
        if (Convert.ToString(list.Tag) == "TransientScrollHooked")
        {
            return;
        }
        list.ApplyTemplate();
        ScrollViewer viewer = VisualChild<ScrollViewer>(list);
        if (viewer == null)
        {
            return;
        }
        viewer.ApplyTemplate();
        ScrollBar bar = FindVerticalBar(viewer);
        if (bar == null)
        {
            return;
        }

        list.Tag = "TransientScrollHooked";
        bar.Opacity = 0;
        bar.IsHitTestVisible = false;

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(950) };
        timer.Tick += delegate
        {
            if (bar.IsMouseOver)
            {
                timer.Stop();
                timer.Start();
                return;
            }
            timer.Stop();
            Motion.Tween(bar, UIElement.OpacityProperty, bar.Opacity, 0, Motion.Quick, false, delegate
            {
                bar.IsHitTestVisible = false;
            });
        };

        viewer.ScrollChanged += delegate(object sender, ScrollChangedEventArgs e)
        {
            hint.Visibility = viewer.ScrollableHeight > 5 && viewer.VerticalOffset < viewer.ScrollableHeight - 4
                ? Visibility.Visible
                : Visibility.Collapsed;
            if (Math.Abs(e.VerticalChange) < 0.5 || viewer.ScrollableHeight <= 0)
            {
                return;
            }
            bar.IsHitTestVisible = true;
            Motion.Tween(bar, UIElement.OpacityProperty, bar.Opacity, 1, Motion.Quick);
            timer.Stop();
            timer.Start();
        };

        list.SizeChanged += delegate
        {
            hint.Visibility = viewer.ScrollableHeight > 5 && viewer.VerticalOffset < viewer.ScrollableHeight - 4
                ? Visibility.Visible
                : Visibility.Collapsed;
        };

        window.Dispatcher.BeginInvoke(new Action(delegate
        {
            hint.Visibility = viewer.ScrollableHeight > 5 && viewer.VerticalOffset < viewer.ScrollableHeight - 4
                ? Visibility.Visible
                : Visibility.Collapsed;
        }), DispatcherPriority.ContextIdle);
    }

    static ScrollBar FindVerticalBar(DependencyObject root)
    {
        if (root == null)
        {
            return null;
        }
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            ScrollBar candidate = child as ScrollBar;
            if (candidate != null && candidate.Orientation == Orientation.Vertical)
            {
                return candidate;
            }
            ScrollBar nested = FindVerticalBar(child);
            if (nested != null)
            {
                return nested;
            }
        }
        return null;
    }

    void HookDatePickerCalendar()
    {
        editDate.ApplyTemplate();
        Popup popup = editDate.Template.FindName("PART_Popup", editDate) as Popup;
        if (popup == null)
        {
            return;
        }
        Border existing = popup.Child as Border;
        if (existing != null && existing.Tag as string == "StyledDatePopup")
        {
            Motion.Enter(existing, 250, 0, 6, 0.97, 0);
            return;
        }

        var calendar = popup.Child as System.Windows.Controls.Calendar;
        if (calendar == null)
        {
            return;
        }

        popup.Child = null;
        calendar.Style = (Style)window.FindResource("ModernCalendar");

        var header = new Grid { Margin = new Thickness(7, 3, 7, 6) };
        var heading = new TextBlock
        {
            Text = "选择日期",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        header.Children.Add(heading);

        var label = new Border
        {
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(9, 4, 9, 4),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        label.SetResourceReference(Border.BackgroundProperty, "AccentTintBrush");
        var labelText = new TextBlock { Text = "DATE", FontSize = 10, FontWeight = FontWeights.SemiBold };
        labelText.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextBrush");
        label.Child = labelText;
        header.Children.Add(label);

        dateTodayButton = new Button
        {
            Content = "回到今天",
            Style = (Style)window.FindResource("IconButton"),
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 3, 4, 0)
        };
        dateTodayButton.SetResourceReference(Button.ForegroundProperty, "AccentTextBrush");
        dateTodayButton.Click += delegate
        {
            editDate.SelectedDate = DateTime.Today;
            editDate.IsDropDownOpen = false;
        };

        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(calendar);
        stack.Children.Add(dateTodayButton);

        var shell = new Border
        {
            Tag = "StyledDatePopup",
            Margin = new Thickness(0, 7, 0, 10),
            CornerRadius = new CornerRadius(17),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8),
            Child = stack
        };
        RenderOptions.SetClearTypeHint(shell, ClearTypeHint.Enabled);
        ApplyTextMode(shell);
        shell.SetResourceReference(Border.BackgroundProperty, "PopupSurfaceBrush");
        shell.SetResourceReference(Border.BorderBrushProperty, "GlassEdgeBrush");
        popup.Child = shell;
        Motion.Enter(shell, 250, 0, 6, 0.97, 0);
    }

    void HideOverlays()
    {
        ClearDragState();
        foreach (Border panel in AllPanels())
        {
            overlayVersions[panel] = OverlayVersion(panel) + 1;
            panel.Visibility = Visibility.Collapsed;
            panel.IsHitTestVisible = true;
        }
        scrimVersion++;
        overlayScrim.BeginAnimation(UIElement.OpacityProperty, null);
        overlayScrim.Visibility = Visibility.Collapsed;
        overlayScrim.Opacity = 1;
    }

    static T Parent<T>(DependencyObject d) where T : DependencyObject
    {
        while (d != null)
        {
            T found = d as T;
            if (found != null)
            {
                return found;
            }
            d = VisualTreeHelper.GetParent(d);
        }
        return null;
    }

    void CalendarHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }
        suppressCalendarMouseUp = false;
        Button button = Parent<Button>(e.OriginalSource as DependencyObject);
        if (button != null && button.Name == "PART_HeaderButton")
        {
            e.Handled = true;
            suppressCalendarMouseUp = true;
            AdvanceCalendarMode();
            return;
        }

        var cell = Parent<CalendarButton>(e.OriginalSource as DependencyObject);
        if (cell != null && cell.DataContext is DateTime)
        {
            e.Handled = true;
            suppressCalendarMouseUp = true;
            ChooseCalendarCell((DateTime)cell.DataContext);
        }
    }

    void CalendarMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && suppressCalendarMouseUp)
        {
            suppressCalendarMouseUp = false;
            e.Handled = true;
        }
    }

    void CalendarHeaderKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter && e.Key != Key.Space)
        {
            return;
        }
        Button button = Parent<Button>(Keyboard.FocusedElement as DependencyObject);
        if (button != null && button.Name == "PART_HeaderButton")
        {
            e.Handled = true;
            AdvanceCalendarMode();
            return;
        }

        var cell = Parent<CalendarButton>(Keyboard.FocusedElement as DependencyObject);
        if (cell != null && cell.DataContext is DateTime)
        {
            e.Handled = true;
            ChooseCalendarCell((DateTime)cell.DataContext);
        }
    }

    void AdvanceCalendarMode()
    {
        if (monthCalendar.DisplayMode == CalendarMode.Month)
        {
            monthCalendar.DisplayMode = CalendarMode.Year;
        }
        else if (monthCalendar.DisplayMode == CalendarMode.Year)
        {
            monthCalendar.DisplayMode = CalendarMode.Decade;
        }
    }

    void ChooseCalendarCell(DateTime choice)
    {
        DateTime displayed = monthCalendar.DisplayDate;
        if (monthCalendar.DisplayMode == CalendarMode.Year)
        {
            int day = Math.Min(displayed.Day, DateTime.DaysInMonth(choice.Year, choice.Month));
            monthCalendar.DisplayDate = new DateTime(choice.Year, choice.Month, day);
            monthCalendar.DisplayMode = CalendarMode.Month;
            SyncDisplayedMonth();
        }
        else if (monthCalendar.DisplayMode == CalendarMode.Decade)
        {
            int day = Math.Min(displayed.Day, DateTime.DaysInMonth(choice.Year, displayed.Month));
            monthCalendar.DisplayDate = new DateTime(choice.Year, displayed.Month, day);
            monthCalendar.DisplayMode = CalendarMode.Year;
        }
    }

    void TaskCardClick(object sender, MouseButtonEventArgs e)
    {
        if (dragConsumed)
        {
            return;
        }
        DependencyObject d = e.OriginalSource as DependencyObject;
        if (Parent<CheckBox>(d) != null || Parent<Button>(d) != null || Parent<ScrollBar>(d) != null)
        {
            return;
        }
        ListBoxItem row = Parent<ListBoxItem>(d);
        TaskItem task = row == null ? null : row.DataContext as TaskItem;
        if (task != null)
        {
            ShowDetails(task);
        }
    }

    void DayCardClick(object sender, MouseButtonEventArgs e)
    {
        if (dragConsumed)
        {
            return;
        }
        DependencyObject d = e.OriginalSource as DependencyObject;
        if (Parent<ScrollBar>(d) != null)
        {
            return;
        }
        ListBoxItem row = Parent<ListBoxItem>(d);
        DayEntry item = row == null ? null : row.DataContext as DayEntry;
        if (item != null && item.Task != null)
        {
            ShowDetails(item.Task);
        }
    }

    void ShowDetails(TaskItem task)
    {
        detailsTask = task;
        HideOverlays();
        detailTitle.Text = task.Title;
        UpdateDetailState();

        DateTime d;
        string date = DateTime.TryParseExact(task.DueDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)
            ? d.ToString("yyyy年M月d日 dddd", CultureInfo.GetCultureInfo("zh-CN"))
            : task.DueDate;
        detailDateTime.Text = (task.Unscheduled
            ? "尚未安排"
            : date + (String.IsNullOrEmpty(task.DueTime) ? " · 全天" : " · " + task.DueTime))
            + (String.IsNullOrEmpty(task.DeadlineDate) ? "" : "\n截止：" + task.DeadlineDate);

        detailCategoryRepeat.Text = task.Category + " · " + task.Repeat;
        detailReminder.Text = ReminderText(task.Reminder);
        detailLocation.Text = String.IsNullOrWhiteSpace(task.Location) ? "未设置" : task.Location;
        detailNotes.Text = String.IsNullOrWhiteSpace(task.Notes) ? "无备注" : task.Notes;
        RefreshDetailExtras(task);
        OpenOverlay(detailsPanel, false);
    }

    void UpdateDetailState()
    {
        if (detailsTask == null)
        {
            return;
        }
        SetDetailChoice(Find<Button>("DetailPending"), !detailsTask.IsDone && !detailsTask.IsAwaitingReview);
        SetDetailChoice(Find<Button>("DetailReview"), detailsTask.IsAwaitingReview);
        SetDetailChoice(Find<Button>("DetailDone"), detailsTask.IsDone);
    }

    void SetDetailChoice(Button button, bool selected)
    {
        button.SetResourceReference(Button.BackgroundProperty, selected ? "AccentBrush" : "InputBrush");
        button.SetResourceReference(Button.ForegroundProperty, selected ? "OnAccentBrush" : "TextSecondaryBrush");
        button.SetResourceReference(Button.BorderBrushProperty, selected ? "AccentBrush" : "BorderBrush");
        AutomationProperties.SetHelpText(button, selected ? "当前状态" : "点击切换状态");
    }

    void ChangeDetailState(bool done, bool review, string target)
    {
        bool followUpChanged;
        if (detailsTask == null || detailsTask.IsDeleted || !SaveDetailFollowUp(false, out followUpChanged))
        {
            return;
        }

        bool stateChanged = detailsTask.IsDone != done || detailsTask.IsAwaitingReview != review;
        if (stateChanged)
        {
            detailsTask.SetState(done, review);
        }
        else if (followUpChanged)
        {
            mutationLabel = "更新跟进";
            tasksDirty = true;
            SaveTasks();
        }

        UpdateDetailState();
        CloseOverlay(detailsPanel);
        SetMode(target);
    }

    static string ReminderText(int value)
    {
        return value < 0 ? "不提醒"
            : value == 0 ? "准时提醒"
            : value == 10 ? "提前 10 分钟"
            : value == 30 ? "提前 30 分钟"
            : value == 60 ? "提前 1 小时"
            : value == 1440 ? "提前 1 天"
            : "提前 " + value + " 分钟";
    }

    void QueueSettings()
    {
        if (selfTest || settingsTimer == null)
        {
            return;
        }
        settingsTimer.Stop();
        settingsTimer.Start();
    }

    void ApplyGlassOnly()
    {
        if (themeSelect == null || opacitySlider == null || themeSelect.SelectedIndex < 0)
        {
            return;
        }
        bool dark = themeSelect.SelectedIndex == 1;
        byte glass = (byte)Math.Round(190 + (opacitySlider.Value - 55) * 1.22);
        UpdateOpacityReadout();
        window.Background = Brushes.Transparent;

        Color glassBase = dark ? Color.FromRgb(24, 35, 53) : Color.FromRgb(246, 250, 255);
        Color upper = Mix(glassBase, accentColor, dark ? 0.13 : 0.07);
        Color lower = Mix(glassBase, accentColor, dark ? 0.035 : 0.02);
        var surfaceBrush = new LinearGradientBrush(new GradientStopCollection
        {
            new GradientStop(Color.FromArgb(glass, upper.R, upper.G, upper.B), 0),
            new GradientStop(Color.FromArgb((byte)Math.Min(250, glass + 3), glassBase.R, glassBase.G, glassBase.B), 0.54),
            new GradientStop(Color.FromArgb((byte)Math.Min(252, glass + 7), lower.R, lower.G, lower.B), 1)
        }, new Point(0, 0), new Point(1, 1));
        surfaceBrush.Freeze();
        window.Resources["SurfaceBrush"] = surfaceBrush;
        SetBrush("InputBrush", dark, Color.FromRgb(43, 57, 78), Colors.White);
        SetBrush("ItemBrush", dark, Color.FromRgb(38, 52, 74), Colors.White);
    }

    void ApplyAppearance()
    {
        if (themeSelect == null || opacitySlider == null || themeSelect.SelectedIndex < 0)
        {
            return;
        }
        bool dark = themeSelect.SelectedIndex == 1;
        byte glass = (byte)Math.Round(190 + (opacitySlider.Value - 55) * 1.22);
        UpdateOpacityReadout();
        window.Background = Brushes.Transparent;

        Color glassBase = dark ? Color.FromRgb(24, 35, 53) : Color.FromRgb(246, 250, 255);
        Color upper = Mix(glassBase, accentColor, dark ? 0.13 : 0.07);
        Color lower = Mix(glassBase, accentColor, dark ? 0.035 : 0.02);
        var surfaceBrush = new LinearGradientBrush(new GradientStopCollection
        {
            new GradientStop(Color.FromArgb(glass, upper.R, upper.G, upper.B), 0),
            new GradientStop(Color.FromArgb((byte)Math.Min(250, glass + 3), glassBase.R, glassBase.G, glassBase.B), 0.54),
            new GradientStop(Color.FromArgb((byte)Math.Min(252, glass + 7), lower.R, lower.G, lower.B), 1)
        }, new Point(0, 0), new Point(1, 1));
        surfaceBrush.Freeze();
        window.Resources["SurfaceBrush"] = surfaceBrush;

        Color secondaryGlow = Mix(accentColor, dark ? Color.FromRgb(150, 169, 226) : Color.FromRgb(174, 203, 234), 0.48);
        window.Resources["GlassAmbientBrush"] = AmbientBrush(accentColor, (byte)(dark ? 40 : 46), new Point(0.85, 0.04));
        window.Resources["GlassAmbientSecondaryBrush"] = AmbientBrush(secondaryGlow, (byte)(dark ? 25 : 28), new Point(0.08, 0.92));

        SetBrush("PanelBrush", dark, Color.FromRgb(27, 38, 57), Color.FromRgb(249, 251, 255));
        SetBrush("PopupSurfaceBrush", dark, Color.FromRgb(33, 45, 65), Color.FromRgb(251, 253, 255));
        SetBrush("InputBrush", dark, Color.FromRgb(43, 57, 78), Colors.White);
        SetBrush("ItemBrush", dark, Color.FromRgb(38, 52, 74), Colors.White);
        SetBrush("ContentWellBrush", dark, Color.FromRgb(27, 42, 66), Color.FromRgb(245, 248, 252));
        SetBrush("TabRailBrush", dark, Color.FromRgb(28, 44, 69), Color.FromRgb(247, 250, 254));
        SetBrush("OverlayScrimBrush", dark, Color.FromArgb(83, 4, 12, 24), Color.FromArgb(72, 42, 67, 93));
        SetBrush("GlassEdgeBrush", dark, Color.FromArgb(110, 192, 217, 241), Color.FromArgb(220, 255, 255, 255));
        SetBrush("TextPrimaryBrush", dark, Color.FromRgb(246, 250, 255), Color.FromRgb(31, 47, 67));
        SetBrush("TextSecondaryBrush", dark, Color.FromRgb(207, 221, 237), Color.FromRgb(75, 95, 120));
        SetBrush("TextMutedBrush", dark, Color.FromRgb(188, 205, 224), Color.FromRgb(96, 114, 137));
        SetBrush("ErrorBrush", dark, Color.FromRgb(255, 150, 159), Color.FromRgb(198, 61, 75));
        SetBrush("BorderBrush", dark, Color.FromRgb(103, 128, 157), Color.FromRgb(195, 210, 228));
        SetBrush("CardEdgeBrush", dark, Color.FromRgb(58, 78, 102), Color.FromRgb(225, 231, 239));

        Color surface = dark ? Color.FromRgb(27, 38, 57) : Color.FromRgb(249, 251, 255);
        Color hoverSurface = Mix(surface, accentColor, dark ? 0.20 : 0.10);
        Color selectedSurface = Mix(surface, accentColor, dark ? 0.31 : 0.19);
        window.Resources["HoverBrush"] = CreateFrozenBrush(hoverSurface);
        window.Resources["SelectedBrush"] = CreateFrozenBrush(selectedSurface);

        Color accentText = AccessibleAccent(accentColor, surface);
        Color onAccent = Contrast(accentColor, Colors.White) >= Contrast(accentColor, Colors.Black) ? Colors.White : Colors.Black;
        Color hover = Mix(accentColor, onAccent == Colors.White ? Colors.Black : Colors.White, 0.08);
        window.Resources["AccentBrush"] = CreateFrozenBrush(accentColor);
        window.Resources["AccentHoverBrush"] = CreateFrozenBrush(hover);

        Color gradientStart = EnsureOnAccentContrast(Mix(accentColor, Colors.White, 0.08), onAccent);
        Color gradientEnd = EnsureOnAccentContrast(Mix(accentColor, Colors.Black, 0.06), onAccent);
        var accentGradient = new LinearGradientBrush(gradientStart, gradientEnd, new Point(0, 0), new Point(1, 1));
        accentGradient.Freeze();
        window.Resources["AccentGradientBrush"] = accentGradient;

        var accentHoverGradient = new LinearGradientBrush(
            EnsureOnAccentContrast(Mix(gradientStart, Colors.White, 0.09), onAccent),
            EnsureOnAccentContrast(accentColor, onAccent),
            new Point(0, 0),
            new Point(1, 1));
        accentHoverGradient.Freeze();
        window.Resources["AccentHoverGradientBrush"] = accentHoverGradient;

        window.Resources["AccentTextBrush"] = CreateFrozenBrush(accentText);
        window.Resources["AccentTintBrush"] = CreateFrozenBrush(Color.FromArgb(dark ? (byte)70 : (byte)35, accentColor.R, accentColor.G, accentColor.B));
        window.Resources["OnAccentBrush"] = CreateFrozenBrush(onAccent);
        window.Resources["AccentBadgeBrush"] = CreateFrozenBrush(accentColor);

        if (((SolidColorBrush)TaskItem.PersonalCategoryBrush).Color != accentColor)
        {
            TaskItem.PersonalCategoryBrush = CreateFrozenBrush(accentColor);
            if (tasks != null)
            {
                foreach (TaskItem task in tasks)
                {
                    task.RefreshCategoryBrush();
                }
            }
        }

        if (accentColorLabel != null) accentColorLabel.Text = AccentHex() + "  ·  自由选择颜色  ▾";
        if (accentLivePreview != null) accentLivePreview.Background = CreateFrozenBrush(accentColor);
        if (accentLiveHex != null) accentLiveHex.Text = AccentHex();
        if (svHueLayer != null && !svDragging) svHueLayer.Background = CreateFrozenBrush(HsvToColor(pickerHue, 1, 1));
        if (accentPalette != null)
        {
            foreach (Button swatch in accentPalette.Children.OfType<Button>())
            {
                Color color = (Color)swatch.Tag;
                swatch.BorderBrush = CreateFrozenBrush(
                    color == accentColor
                        ? accentColor
                        : (dark ? Color.FromRgb(90, 102, 122) : Color.FromRgb(207, 215, 226)));
                swatch.BorderThickness = new Thickness(color == accentColor ? 2.5 : 1.4);
            }
        }
        UpdateTabs();
    }

    static Brush AmbientBrush(Color hue, byte alpha, Point center)
    {
        var brush = new RadialGradientBrush
        {
            Center = center,
            GradientOrigin = center,
            RadiusX = 0.72,
            RadiusY = 0.75,
            GradientStops = new GradientStopCollection
            {
                new GradientStop(Color.FromArgb(alpha, hue.R, hue.G, hue.B), 0),
                new GradientStop(Color.FromArgb(0, hue.R, hue.G, hue.B), 1)
            }
        };
        brush.Freeze();
        return brush;
    }

    static Color Mix(Color a, Color b, double fraction)
    {
        return Color.FromRgb(
            (byte)Math.Round(a.R + (b.R - a.R) * fraction),
            (byte)Math.Round(a.G + (b.G - a.G) * fraction),
            (byte)Math.Round(a.B + (b.B - a.B) * fraction));
    }

    static double Channel(byte value)
    {
        double x = value / 255.0;
        return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
    }

    static double Luminance(Color color)
    {
        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }

    static double Contrast(Color a, Color b)
    {
        double x = Luminance(a);
        double y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    static Color AccessibleAccent(Color accent, Color background)
    {
        Color target = Luminance(background) > 0.5 ? Colors.Black : Colors.White;
        for (double f = 0; f <= 1; f += 0.02)
        {
            Color candidate = Mix(accent, target, f);
            if (Contrast(candidate, background) >= 4.5)
            {
                return candidate;
            }
        }
        return target;
    }

    static Color EnsureOnAccentContrast(Color background, Color foreground)
    {
        Color target = foreground == Colors.White ? Colors.Black : Colors.White;
        for (double f = 0; f <= 1; f += 0.02)
        {
            Color candidate = Mix(background, target, f);
            if (Contrast(candidate, foreground) >= 4.5)
            {
                return candidate;
            }
        }
        return target;
    }

    bool TextContrastValid()
    {
        var panel = (SolidColorBrush)window.Resources["PanelBrush"];
        foreach (string key in new[] { "TextPrimaryBrush", "TextSecondaryBrush", "TextMutedBrush", "AccentTextBrush", "ErrorBrush" })
        {
            if (Contrast(((SolidColorBrush)window.Resources[key]).Color, panel.Color) < 4.5)
            {
                return false;
            }
        }
        Color onAccent = ((SolidColorBrush)window.Resources["OnAccentBrush"]).Color;
        if (Contrast(onAccent, accentColor) < 4.5)
        {
            return false;
        }
        foreach (string key in new[] { "AccentGradientBrush", "AccentHoverGradientBrush" })
        {
            foreach (GradientStop stop in ((LinearGradientBrush)window.Resources[key]).GradientStops)
            {
                if (Contrast(onAccent, stop.Color) < 4.5)
                {
                    return false;
                }
            }
        }
        return true;
    }

    void SetBrush(string key, bool dark, Color darkColor, Color lightColor)
    {
        window.Resources[key] = CreateFrozenBrush(dark ? darkColor : lightColor);
    }

    void ApplyTextRendering()
    {
        if (window == null)
        {
            return;
        }
        double scale = 1;
        try
        {
            scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
        }
        catch
        {
        }
        ApplyTextRendering(scale);
    }

    void ApplyTextRendering(double scale)
    {
        if (window == null)
        {
            return;
        }
        TextOptions.SetTextFormattingMode(window, scale <= 1.05 ? TextFormattingMode.Display : TextFormattingMode.Ideal);
        TextOptions.SetTextHintingMode(window, TextHintingMode.Fixed);
    }

    void ApplyTextMode(DependencyObject target)
    {
        if (target == null || window == null)
        {
            return;
        }
        TextOptions.SetTextFormattingMode(target, TextOptions.GetTextFormattingMode(window));
        TextOptions.SetTextHintingMode(target, TextHintingMode.Fixed);
    }

    void SetMode(string nextMode)
    {
        ClearDragState();
        mode = nextMode;
        agendaPanel.BeginAnimation(UIElement.OpacityProperty, null);
        calendarPanel.BeginAnimation(UIElement.OpacityProperty, null);
        agendaPanel.Opacity = 1;
        calendarPanel.Opacity = 1;
        agendaPanel.Visibility = nextMode == "Calendar" ? Visibility.Collapsed : Visibility.Visible;
        calendarPanel.Visibility = nextMode == "Calendar" ? Visibility.Visible : Visibility.Collapsed;

        view.Refresh();
        RefreshDay();
        UpdateTabs();
        UpdateSummary();
        ApplyWorkspaceMode();
        SwapText(
            headerTitle,
            WorkspaceTitle() ?? (nextMode == "Calendar" ? "月历" : nextMode == "Today" ? "今天" : nextMode == "Review" ? "待确认" : nextMode == "Completed" ? "已完成" : "我的日程"));
    }

    void UpdateTabs()
    {
        SetTab(agendaTab, mode == "Agenda");
        SetTab(todayTab, mode == "Today");
        SetTab(calendarTab, mode == "Calendar");
        SetTab(reviewTab, mode == "Review");
        SetTab(completedTab, mode == "Completed");
        if (tabRailInner != null)
        {
            MoveTabPill(pillMode != "" && pillMode != mode);
        }
    }

    static void SetTab(Button button, bool on)
    {
        button.Background = Brushes.Transparent;
        button.SetResourceReference(Button.ForegroundProperty, on ? "AccentTextBrush" : "TextSecondaryBrush");
    }

    void ShowEditor(TaskItem task)
    {
        ClearDragState();
        editingTask = task;
        Find<TextBlock>("EditorHeading").Text = task == null ? "新建日程" : "编辑日程";
        editTitle.Text = task == null ? "" : task.Title;
        ClearTitleError();

        DateTime d;
        DateTime chosenDate = task != null && DateTime.TryParseExact(task.DueDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)
            ? d
            : (mode == "Calendar" && monthCalendar.SelectedDate.HasValue ? monthCalendar.SelectedDate.Value : DateTime.Today);
        editDate.Text = "";
        editDate.SelectedDate = chosenDate;
        editDate.DisplayDate = chosenDate;

        SelectTime(task == null ? "" : task.DueTime);
        Select(editCategory, task == null ? "个人" : task.Category);
        Select(editRepeat, task == null ? "不重复" : task.Repeat);
        SelectReminder(task == null ? -1 : task.Reminder);
        editLocation.Text = task == null ? "" : task.Location;
        editNotes.Text = task == null ? "" : task.Notes;
        LoadEditorExtras(task);
        if (editorScroll != null)
        {
            editorScroll.ScrollToTop();
        }
        OpenOverlay(editorPanel, false);
        editTitle.Focus();
    }

    void SelectTime(string value)
    {
        if (String.IsNullOrEmpty(value))
        {
            SetTimeValue(false, 0, false);
            SetTimeValue(true, 0, false);
            return;
        }
        string[] parts = value.Split(':');
        int h, m;
        if (parts.Length != 2 || !Int32.TryParse(parts[0], out h) || !Int32.TryParse(parts[1], out m))
        {
            SetTimeValue(false, 0, false);
            SetTimeValue(true, 0, false);
            return;
        }
        SetTimeValue(false, Math.Max(1, Math.Min(24, h + 1)), false);
        SetTimeValue(true, Math.Max(0, Math.Min(59, m)), false);
    }

    static void Select(ComboBox combo, string value)
    {
        for (int i = 0; i < combo.Items.Count; i++)
        {
            ComboBoxItem item = (ComboBoxItem)combo.Items[i];
            if (Convert.ToString(item.Content) == value)
            {
                combo.SelectedIndex = i;
                return;
            }
        }
        combo.SelectedIndex = 0;
    }

    void SelectReminder(int value)
    {
        for (int i = 0; i < editReminder.Items.Count; i++)
        {
            ComboBoxItem item = (ComboBoxItem)editReminder.Items[i];
            if (Convert.ToString(item.Tag) == value.ToString())
            {
                editReminder.SelectedIndex = i;
                return;
            }
        }
        editReminder.SelectedIndex = 0;
    }

    static string ComboText(ComboBox combo)
    {
        return Convert.ToString(((ComboBoxItem)combo.SelectedItem).Content);
    }

    void SaveEditor()
    {
        string title = editTitle.Text.Trim();
        if (title.Length == 0)
        {
            ShowTitleError();
            return;
        }
        if (!ValidateEditorExtras())
        {
            return;
        }

        editing = true;
        TaskItem task = editingTask;
        string previousDueDate = task == null ? "" : task.DueDate;
        try
        {
            if (task == null)
            {
                task = new TaskItem();
                task.PropertyChanged += Changed;
                tasks.Add(task);
            }
            task.Title = title;
            task.DueDate = (editDate.SelectedDate ?? DateTime.Today).ToString("yyyy-MM-dd");
            task.DueTime = hourIndex <= 0 ? "" : (hourIndex - 1).ToString("00") + ":" + minuteIndex.ToString("00");
            task.Category = ComboText(editCategory);
            task.Repeat = ComboText(editRepeat);
            task.Reminder = Int32.Parse(Convert.ToString(((ComboBoxItem)editReminder.SelectedItem).Tag));
            task.Location = editLocation.Text.Trim();
            task.Notes = editNotes.Text.Trim();
            task.Notified = "";
            bool dueDateChanged = editingTask == null || previousDueDate != task.DueDate;
            SaveEditorExtras(task, dueDateChanged);
        }
        finally
        {
            editing = false;
        }

        CloseOverlay(editorPanel);
        mutationLabel = editingTask == null ? "新建日程" : "编辑日程";
        tasksDirty = true;
        SaveTasks();
        RefreshAll();
        ShowSuccess();
    }

    void QueueCalendarSync()
    {
        window.Dispatcher.BeginInvoke(new Action(SyncDisplayedMonth), DispatcherPriority.Loaded);
    }

    void SyncDisplayedMonth()
    {
        if (monthCalendar.DisplayMode == CalendarMode.Month)
        {
            DateTime displayed = monthCalendar.DisplayDate;
            DateTime selected = monthCalendar.SelectedDate ?? DateTime.Today;
            if (displayed.Year != selected.Year || displayed.Month != selected.Month)
            {
                int day = Math.Min(selected.Day, DateTime.DaysInMonth(displayed.Year, displayed.Month));
                monthCalendar.SelectedDate = new DateTime(displayed.Year, displayed.Month, day);
            }
        }
        RefreshDay();
    }

    void UpdateCalendarNavigation()
    {
        bool datesVisible = monthCalendar.DisplayMode == CalendarMode.Month;
        dayList.Visibility = datesVisible ? Visibility.Visible : Visibility.Collapsed;
        if (!datesVisible)
        {
            Find<Border>("DayScrollHint").Visibility = Visibility.Collapsed;
        }
        selectedDayHeading.Visibility = datesVisible ? Visibility.Visible : Visibility.Collapsed;
        calendarNavHint.Visibility = datesVisible ? Visibility.Collapsed : Visibility.Visible;

        if (datesVisible)
        {
            selectedDayHeading.Text = (monthCalendar.SelectedDate ?? DateTime.Today)
                .ToString("yyyy年M月d日 dddd", CultureInfo.GetCultureInfo("zh-CN")) + " 的日程";
        }
        else
        {
            calendarNavHint.Text = monthCalendar.DisplayMode == CalendarMode.Year
                ? "请选择月份，随后可点选具体日期。"
                : "请选择年份，再选择月份和日期。";
        }
    }

    void RefreshDay()
    {
        if (dayList == null)
        {
            return;
        }
        UpdateCalendarNavigation();
        var list = new ObservableCollection<DayEntry>();
        DateTime date = monthCalendar.SelectedDate ?? DateTime.Today;
        string day = date.ToString("yyyy-MM-dd");

        foreach (TaskItem task in tasks
            .Where(x => PlanningRules.Occurs(x, date) && MatchesWorkspaceQuery(x))
            .OrderBy(x => x.DueTime))
        {
            string prefix = String.IsNullOrEmpty(task.DueTime) ? "全天  " : task.DueTime + "  ";
            list.Add(new DayEntry
            {
                Display = prefix + task.Title + "  ·  " + task.Category,
                NotePreview = task.NotePreview,
                HasNotes = task.HasNotes,
                Task = task
            });
        }
        if (list.Count == 0)
        {
            list.Add(new DayEntry { Display = "这一天没有日程" });
        }

        dayList.ItemsSource = list;
        QueueCalendarMarkers();

        if (mode == "Calendar" && monthCalendar.DisplayMode == CalendarMode.Month && lastRevealedDay != day)
        {
            lastRevealedDay = day;
            Motion.Enter(dayList, Motion.Fast, 0, 8, 1, 0);
        }
    }

    void QueueCalendarMarkers()
    {
        if (calendarMarkersQueued || monthCalendar == null)
        {
            return;
        }
        calendarMarkersQueued = true;
        window.Dispatcher.BeginInvoke(new Action(delegate
        {
            calendarMarkersQueued = false;
            UpdateCalendarMarkers();
        }), DispatcherPriority.Loaded);
    }

    void UpdateCalendarMarkers()
    {
        if (!monthCalendar.IsVisible || monthCalendar.DisplayMode != CalendarMode.Month)
        {
            return;
        }
        monthCalendar.ApplyTemplate();
        monthCalendar.UpdateLayout();
        var item = monthCalendar.Template.FindName("PART_CalendarItem", monthCalendar) as CalendarItem;
        if (item == null)
        {
            return;
        }
        item.ApplyTemplate();
        Grid monthView = item.Template.FindName("PART_MonthView", item) as Grid;
        if (monthView == null)
        {
            return;
        }

        foreach (CalendarDayButton cell in monthView.Children.OfType<CalendarDayButton>())
        {
            if (!(cell.DataContext is DateTime))
            {
                cell.Tag = null;
                cell.ToolTip = null;
                AutomationProperties.SetHelpText(cell, "");
                continue;
            }
            DateTime date = (DateTime)cell.DataContext;
            int count = tasks.Count(t => PlanningRules.Occurs(t, date));
            HookCalendarDrop(cell);
            cell.Tag = count > 0 ? "HasEvents" : null;
            cell.ToolTip = count > 0 ? date.ToString("M月d日", CultureInfo.GetCultureInfo("zh-CN")) + " · " + count + " 项日程" : null;
            AutomationProperties.SetHelpText(
                cell,
                count > 0 ? date.ToString("yyyy年M月d日", CultureInfo.GetCultureInfo("zh-CN")) + "，有" + count + "项日程" : "");
        }
    }

    void UpdateSummary()
    {
        var live = tasks.Where(x => !x.IsDeleted).ToList();
        int pending = live.Count(x => !x.IsDone && !x.IsAwaitingReview);
        int review = live.Count(x => x.IsAwaitingReview);
        int total = live.Count;
        int today = live.Count(x => !x.IsDone && !x.IsAwaitingReview && PlanningRules.Occurs(x, DateTime.Today));

        if (pending != lastPending)
        {
            UpdateDigits(pendingDigits, pending);
            lastPending = pending;
        }
        if (total != lastTotal)
        {
            UpdateDigits(totalDigits, total);
            lastTotal = total;
        }

        Find<TextBlock>("ReviewSummary").Text = review > 0 ? " · " + review + " 项待确认" : "";
        UpdateBadge(today);
        UpdateCapsuleSummary();

        if (mode != "Calendar" && mode != "Week")
        {
            emptyState.Visibility = view.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
            SwapText(
                emptyTitle,
                searchBox.Text.Length > 0 ? "没有匹配的日程"
                    : mode == "Review" ? "没有待确认日程"
                    : mode == "Recycle" ? "回收站是空的"
                    : mode == "Inbox" ? "收集箱是空的"
                    : mode == "Overdue" ? "没有逾期任务"
                    : mode == "Completed" ? "没有已完成日程"
                    : "没有日程");
        }
    }

    int OverlayVersion(UIElement element)
    {
        int value;
        return overlayVersions.TryGetValue(element, out value) ? value : 0;
    }

    void ShowOverlayScrim()
    {
        scrimVersion++;
        if (overlayScrim.Visibility != Visibility.Visible)
        {
            overlayScrim.Visibility = Visibility.Visible;
            Motion.Tween(overlayScrim, UIElement.OpacityProperty, 0, 1, Motion.Quick);
        }
        else
        {
            Motion.Tween(overlayScrim, UIElement.OpacityProperty, overlayScrim.Opacity, 1, Motion.Quick);
        }
    }

    void HideOverlayScrimIfClear()
    {
        if (AllPanels().Any(x => x.Visibility == Visibility.Visible))
        {
            return;
        }
        int version = ++scrimVersion;
        Motion.Tween(overlayScrim, UIElement.OpacityProperty, overlayScrim.Opacity, 0, Motion.Quick, false, delegate
        {
            if (version == scrimVersion)
            {
                overlayScrim.Visibility = Visibility.Collapsed;
            }
        });
    }

    void OpenOverlay(Border panel, bool reveal)
    {
        overlayVersions[panel] = OverlayVersion(panel) + 1;
        panel.Visibility = Visibility.Visible;
        panel.IsHitTestVisible = true;
        ShowOverlayScrim();
        if (reveal)
        {
            Motion.Enter(panel, Motion.Fast, 0, 8, 1, 0);
        }
        else
        {
            Motion.Enter(panel, Motion.Fast, 0, 0, 0.96, 0);
        }
    }

    void CloseOverlay(Border panel)
    {
        if (panel.Visibility != Visibility.Visible)
        {
            return;
        }
        int version = OverlayVersion(panel) + 1;
        overlayVersions[panel] = version;
        panel.IsHitTestVisible = false;
        Motion.Exit(
            panel,
            delegate
            {
                if (OverlayVersion(panel) == version)
                {
                    panel.Visibility = Visibility.Collapsed;
                    panel.IsHitTestVisible = true;
                    HideOverlayScrimIfClear();
                }
            },
            Motion.Quick,
            0,
            panel == settingsPanel ? 8 : 0,
            panel == settingsPanel ? 1 : 0.96,
            0);
    }

    void SwapText(TextBlock block, string value)
    {
        if (block.Text == value)
        {
            return;
        }
        int version;
        textVersions.TryGetValue(block, out version);
        version++;
        textVersions[block] = version;

        if (!Motion.Enabled)
        {
            block.Text = value;
            block.Opacity = 1;
            Motion.Translate(block).Y = 0;
            return;
        }

        bool title = block == headerTitle;
        int exit = title ? 75 : 80;
        int enter = title ? 150 : 80;
        if (title)
        {
            Motion.Tween(Motion.Translate(block), TranslateTransform.YProperty, Motion.Translate(block).Y, -4, exit);
        }
        Motion.Tween(block, UIElement.OpacityProperty, block.Opacity, 0, exit, false, delegate
        {
            int current;
            if (!textVersions.TryGetValue(block, out current) || current != version)
            {
                return;
            }
            block.Text = value;
            if (title)
            {
                Motion.Translate(block).Y = 4;
                Motion.Tween(Motion.Translate(block), TranslateTransform.YProperty, 4, 0, enter);
            }
            Motion.Tween(block, UIElement.OpacityProperty, 0, 1, enter);
        });
    }

    void UpdateDigits(StackPanel host, int value)
    {
        host.Children.Clear();
        string digits = value.ToString(CultureInfo.InvariantCulture);
        for (int i = 0; i < digits.Length; i++)
        {
            var digit = new TextBlock { Text = digits[i].ToString(), FontSize = 11.5 };
            digit.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            host.Children.Add(digit);
            int delay = i * Motion.Stagger;
            TextBlock captured = digit;
            RunLater(delay, delegate
            {
                if (captured.Parent == host)
                {
                    Motion.Enter(captured, Motion.Fast, 0, 4, 1, 0);
                }
            });
        }
    }

    void UpdateBadge(int today)
    {
        if (today == lastToday)
        {
            return;
        }
        lastToday = today;
        if (today <= 0)
        {
            if (todayBadge.Visibility == Visibility.Visible)
            {
                Motion.Exit(todayBadge, delegate
                {
                    if (lastToday == 0)
                    {
                        todayBadge.Visibility = Visibility.Collapsed;
                    }
                }, 150, 4, -4, 0.98, 0);
            }
            return;
        }

        todayBadgeText.Text = today > 99 ? "99+" : today.ToString();
        todayBadge.Visibility = Visibility.Visible;
        Motion.Enter(todayBadge, 250, -4, 8, 0.96, 0);
    }

    void SwapIcon(Button button, string value)
    {
        if (Convert.ToString(button.Content) == value)
        {
            return;
        }
        button.Content = value;
        if (!Motion.Enabled)
        {
            return;
        }
        button.ApplyTemplate();
        ContentPresenter content = VisualChild<ContentPresenter>(button);
        if (content != null)
        {
            Motion.Enter(content, 250, 0, 0, 0.96, 0);
        }
    }

    static bool IsDropdownAbove(ComboBox combo)
    {
        try
        {
            Point screen = combo.PointToScreen(new Point(0, combo.ActualHeight));
            return screen.Y + 230 > SystemParameters.WorkArea.Bottom;
        }
        catch
        {
            return false;
        }
    }

    void AnimateDropdown(ComboBox combo)
    {
        combo.ApplyTemplate();
        Popup popup = combo.Template.FindName("PART_Popup", combo) as Popup;
        Border border = popup == null ? null : popup.Child as Border;
        ScrollViewer content = border == null ? null : border.Child as ScrollViewer;
        if (content == null)
        {
            return;
        }

        ApplyTextMode(border);
        bool above = IsDropdownAbove(combo);
        content.RenderTransformOrigin = new Point(0.5, above ? 1 : 0);
        Motion.Enter(content, 250, 0, above ? -6 : 6, 0.97, 2);

        ComboBox hookedCombo;
        if (!dropdownHooks.TryGetValue(border, out hookedCombo))
        {
            dropdownHooks.Add(border, combo);
            border.AddHandler(
                UIElement.PreviewMouseLeftButtonUpEvent,
                new MouseButtonEventHandler(delegate(object sender, MouseButtonEventArgs e)
                {
                    ComboBoxItem item = Parent<ComboBoxItem>(e.OriginalSource as DependencyObject);
                    if (item == null || !item.IsEnabled)
                    {
                        return;
                    }
                    e.Handled = true;
                    combo.SelectedItem = item;
                    CloseDropdown(combo, content, IsDropdownAbove(combo));
                }),
                true);

            combo.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (combo.IsDropDownOpen && (e.Key == Key.Escape || e.Key == Key.Enter))
                {
                    e.Handled = true;
                    CloseDropdown(combo, content, IsDropdownAbove(combo));
                }
            };
        }
    }

    void CloseDropdown(ComboBox combo, ScrollViewer content, bool above)
    {
        if (!combo.IsDropDownOpen)
        {
            return;
        }
        content.IsHitTestVisible = false;
        Motion.Exit(content, delegate
        {
            combo.IsDropDownOpen = false;
            content.IsHitTestVisible = true;
        }, 150, 0, above ? -4 : 4, 0.99, 2);
    }

    void RunLater(int ms, Action action)
    {
        if (ms <= 0)
        {
            action();
            return;
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += delegate
        {
            timer.Stop();
            action();
        };
        timer.Start();
    }

    void ShowSuccess()
    {
        int version = ++successVersion;
        if (successTimer != null)
        {
            successTimer.Stop();
        }
        successToast.Visibility = Visibility.Visible;
        successPath.StrokeDashOffset = 12;
        Motion.Enter(successToast, Motion.Medium, 0, 8, 0.96, 0);
        Motion.Tween(Motion.Rotate(successToast), RotateTransform.AngleProperty, 12, 0, Motion.Medium);
        Motion.Tween(successPath, Shape.StrokeDashOffsetProperty, 12, 0, Motion.Medium);

        successTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
        successTimer.Tick += delegate
        {
            successTimer.Stop();
            if (version == successVersion)
            {
                Motion.Exit(successToast, delegate
                {
                    if (version == successVersion)
                    {
                        successToast.Visibility = Visibility.Collapsed;
                    }
                }, Motion.Quick, 0, -8, 0.96, 0);
            }
        };
        successTimer.Start();
    }

    void ShowTitleError()
    {
        errorVersion++;
        if (errorTimer != null)
        {
            errorTimer.Stop();
        }
        editorError.Text = "请填写日程标题";
        editorError.Visibility = Visibility.Visible;
        if (editorScroll != null)
        {
            editorScroll.ScrollToTop();
        }
        titleInputBorder.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E15E66"));
        Motion.Shake(titleInputBorder);
        Motion.Enter(editorError, 250, 0, 4, 1, 2);
        editTitle.Focus();

        errorTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        errorTimer.Tick += delegate
        {
            errorTimer.Stop();
            ClearTitleError();
        };
        errorTimer.Start();
    }

    void ClearTitleError()
    {
        if (editorError == null || editorError.Visibility != Visibility.Visible)
        {
            return;
        }
        int version = ++errorVersion;
        if (errorTimer != null)
        {
            errorTimer.Stop();
        }
        Motion.Exit(editorError, delegate
        {
            if (version == errorVersion)
            {
                editorError.Visibility = Visibility.Collapsed;
            }
        }, 280, 0, -4, 1, 2);

        var current = titleInputBorder.BorderBrush as SolidColorBrush;
        var neutral = window.Resources["BorderBrush"] as SolidColorBrush;
        if (Motion.Enabled && current != null && neutral != null)
        {
            var copy = current.Clone();
            titleInputBorder.BorderBrush = copy;
            var fade = new ColorAnimation(neutral.Color, TimeSpan.FromMilliseconds(280));
            fade.Completed += delegate
            {
                if (version == errorVersion)
                {
                    titleInputBorder.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
                }
            };
            copy.BeginAnimation(SolidColorBrush.ColorProperty, fade);
        }
        else
        {
            titleInputBorder.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        }
    }

    void StartNotifications()
    {
        if (selfTest)
        {
            return;
        }
        notifyIcon = new Forms.NotifyIcon
        {
            Icon = Drawing.SystemIcons.Information,
            Text = "流光日程",
            Visible = true
        };
        InstallTrayActions();

        reminderTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        reminderTimer.Tick += delegate
        {
            SyncDateRollover(false);
            CheckReminders();
        };
        reminderTimer.Start();

        timeChangedHandler = delegate
        {
            if (window != null)
            {
                window.Dispatcher.BeginInvoke(new Action(delegate { SyncDateRollover(true); }));
            }
        };
        powerModeChangedHandler = delegate(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume && window != null)
            {
                window.Dispatcher.BeginInvoke(new Action(delegate
                {
                    SyncDateRollover(true);
                    CheckReminders();
                }));
            }
        };
        SystemEvents.TimeChanged += timeChangedHandler;
        SystemEvents.PowerModeChanged += powerModeChangedHandler;

        window.Dispatcher.BeginInvoke(new Action(CheckReminders), DispatcherPriority.ApplicationIdle);
    }

    void CheckReminders()
    {
        var due = new List<TaskItem>();
        DateTime now = DateTime.Now;
        foreach (TaskItem task in tasks.Where(x => TaskStorage.IsReminderDue(x, now)).ToList())
        {
            try
            {
                TaskItem claimed = TaskStorage.ClaimReminder(taskPath, task.Id, now);
                if (claimed != null)
                {
                    task.Notified = claimed.Notified;
                    due.Add(claimed);
                }
            }
            catch (Exception ex)
            {
                Log(ex);
            }
        }

        if (due.Count == 0)
        {
            CheckFollowUps();
            return;
        }

        lastReminderIds = due.Select(x => x.Id).ToList();
        lastBalloonIsFollowUp = false;
        notifyIcon.BalloonTipTitle = due.Count == 1 ? "日程提醒" : "有 " + due.Count + " 项日程需要留意";
        notifyIcon.BalloonTipText = due.Count == 1
            ? due[0].Title + Environment.NewLine + due[0].DueTime + "  " + due[0].Location
            : due[0].Title + " 等日程已到提醒时间";
        notifyIcon.ShowBalloonTip(8000);
    }

    void SaveTasks()
    {
        if (loading)
        {
            return;
        }
        if (selfTest)
        {
            tasksDirty = false;
            RecordHistory();
            return;
        }
        try
        {
            TaskStorage.Save(taskPath, tasks);
            tasksDirty = false;
            RecordHistory();
        }
        catch (Exception ex)
        {
            Log(ex);
            MessageBox.Show("日程保存失败，原有 tasks.json 未被覆盖。请检查文件权限与磁盘空间。", "流光日程");
        }
    }

    void CaptureNormalBounds()
    {
        if (window == null || window.WindowState != WindowState.Normal)
        {
            return;
        }
        if (!Double.IsNaN(window.Left)
            && !Double.IsNaN(window.Top)
            && window.Width >= 380
            && window.Height >= 540)
        {
            lastNormalBounds = new Rect(window.Left, window.Top, window.Width, window.Height);
        }
    }

    void LoadSettings()
    {
        try
        {
            WindowSettings settings = File.Exists(settingsPath)
                ? json.Deserialize<WindowSettings>(File.ReadAllText(settingsPath, Encoding.UTF8))
                : new WindowSettings();

            if (settings.Width >= 380) window.Width = settings.Width;
            if (settings.Height >= 540) window.Height = settings.Height;
            if (settings.Left != 0 || settings.Top != 0)
            {
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = settings.Left;
                window.Top = settings.Top;
                lastNormalBounds = new Rect(window.Left, window.Top, window.Width, window.Height);
            }

            window.Topmost = settings.Topmost;
            pinButton = window.FindName("PinButton") as Button;
            if (pinButton != null)
            {
                pinButton.Content = window.Topmost ? "◆" : "◇";
            }

            Color parsed;
            if (TryAccent(settings.AccentColor, out parsed))
            {
                accentColor = parsed;
            }

            themeSelect.SelectedIndex = String.Equals(settings.Theme, "Dark", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            opacitySlider.Value = settings.Opacity >= 55 && settings.Opacity <= 100 ? settings.Opacity : 80;
            ApplyAppearance();
        }
        catch (Exception ex)
        {
            themeSelect.SelectedIndex = 0;
            opacitySlider.Value = 80;
            ApplyAppearance();
            Log(ex);
        }
    }

    static bool TryAccent(string value, out Color color)
    {
        color = Colors.Transparent;
        if (String.IsNullOrEmpty(value) || value.Length != 7 || value[0] != '#')
        {
            return false;
        }
        try
        {
            color = (Color)ColorConverter.ConvertFromString(value);
            return true;
        }
        catch
        {
            return false;
        }
    }

    void ScheduleSettings(object s, EventArgs e)
    {
        if (selfTest || settingsTimer == null)
        {
            return;
        }
        CaptureNormalBounds();
        settingsTimer.Stop();
        settingsTimer.Start();
    }

    void SaveSettings()
    {
        if (selfTest || window == null)
        {
            return;
        }
        try
        {
            CaptureNormalBounds();
            Rect bounds = Rect.Empty;
            if (window.WindowState == WindowState.Normal
                && !Double.IsNaN(window.Left)
                && !Double.IsNaN(window.Top)
                && window.Width >= 380
                && window.Height >= 540)
            {
                bounds = new Rect(window.Left, window.Top, window.Width, window.Height);
            }
            else if (window.RestoreBounds != Rect.Empty
                && window.RestoreBounds.Width >= 380
                && window.RestoreBounds.Height >= 540)
            {
                bounds = window.RestoreBounds;
            }
            else if (lastNormalBounds != Rect.Empty)
            {
                bounds = lastNormalBounds;
            }

            double left = bounds != Rect.Empty ? bounds.Left : 0;
            double top = bounds != Rect.Empty ? bounds.Top : 0;
            double width = bounds != Rect.Empty ? bounds.Width : Math.Max(380, window.Width);
            double height = bounds != Rect.Empty ? bounds.Height : Math.Max(540, window.Height);

            File.WriteAllText(
                settingsPath,
                json.Serialize(new WindowSettings
                {
                    Left = left,
                    Top = top,
                    Width = width,
                    Height = height,
                    Topmost = window.Topmost,
                    Theme = themeSelect.SelectedIndex == 1 ? "Dark" : "Light",
                    Opacity = opacitySlider.Value,
                    AccentColor = AccentHex()
                }),
                new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            Log(ex);
        }
    }

    void Log(Exception ex)
    {
        try
        {
            File.AppendAllText(
                logPath,
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + Environment.NewLine + ex + Environment.NewLine + Environment.NewLine,
                Encoding.UTF8);
        }
        catch
        {
        }
    }

    [DllImport("gdi32.dll")]
    static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr handle);

    [DllImport("user32.dll")]
    static extern int GetWindowRgn(IntPtr hwnd, IntPtr region);

    [DllImport("user32.dll")]
    static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    static extern int SetWindowLong(IntPtr hwnd, int index, int newLong);

    const int GWL_STYLE = -16, WS_THICKFRAME = 0x00040000, WS_MINIMIZEBOX = 0x00020000;

    void EnableNativeResize()
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }
        int style = GetWindowLong(hwnd, GWL_STYLE);
        style |= WS_THICKFRAME | WS_MINIMIZEBOX;
        SetWindowLong(hwnd, GWL_STYLE, style);
    }

    const int WM_NCHITTEST = 0x84;
    const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;

    IntPtr WindowProc(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == 0x0312 && w.ToInt32() == QuickHotkeyId)
        {
            handled = true;
            ShowQuickAdd();
            return IntPtr.Zero;
        }
        if (msg != WM_NCHITTEST || window.WindowState == WindowState.Maximized || window.ActualWidth <= 0)
        {
            return IntPtr.Zero;
        }

        long packed = l.ToInt64();
        int x = (short)(packed & 65535);
        int y = (short)((packed >> 16) & 65535);
        Point p;
        try
        {
            p = window.PointFromScreen(new Point(x, y));
        }
        catch
        {
            return IntPtr.Zero;
        }

        double z = 12;
        bool left = p.X < z;
        bool right = p.X > window.ActualWidth - z;
        bool top = p.Y < z;
        bool bottom = p.Y > window.ActualHeight - z;
        int hit = left && top ? HTTOPLEFT
            : right && top ? HTTOPRIGHT
            : left && bottom ? HTBOTTOMLEFT
            : right && bottom ? HTBOTTOMRIGHT
            : left ? HTLEFT
            : right ? HTRIGHT
            : top ? HTTOP
            : bottom ? HTBOTTOM
            : 0;
        if (hit != 0)
        {
            handled = true;
            return new IntPtr(hit);
        }
        return IntPtr.Zero;
    }
}

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        AppContext.SetSwitch("Switch.System.Windows.DoNotScaleForDpiChanges", false);
        if (args != null && args.Any(x => String.Equals(x, "--data-test", StringComparison.OrdinalIgnoreCase)))
        {
            Environment.ExitCode = RunDataTest();
            return;
        }
        if (args != null && args.Contains("--planning-test"))
        {
            Environment.ExitCode = PlanningChecks.Run();
            return;
        }

        bool workspace = args != null && args.Contains("--workspace-test");
        bool hover = args != null && args.Any(x => String.Equals(x, "--hover-test", StringComparison.OrdinalIgnoreCase));
        bool ui = args != null && args.Any(x => String.Equals(x, "--ui-test", StringComparison.OrdinalIgnoreCase));
        bool preview = args != null && args.Any(x => String.Equals(x, "--preview", StringComparison.OrdinalIgnoreCase));
        bool test = workspace || hover || ui || preview
            || (args != null && args.Any(x => String.Equals(x, "--self-test", StringComparison.OrdinalIgnoreCase)));

        bool created;
        string mutexName = test
            ? @"Local\DesktopTodoWidget_Glass_Test_" + Guid.NewGuid().ToString("N")
            : @"Local\DesktopTodoWidget_Glass_1";

        using (var mutex = new Mutex(true, mutexName, out created))
        {
            if (!created)
            {
                MessageBox.Show("流光日程已经在运行，请先关闭旧窗口后再启动新版。", "流光日程");
                return;
            }

            try
            {
                var program = new DesktopTodoApp(test, hover, ui, preview);
                program.workspaceTest = workspace;
                program.Run();
            }
            catch (Exception ex)
            {
                string log = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "流光日程-错误日志.txt");
                try
                {
                    File.AppendAllText(log, DateTime.Now + Environment.NewLine + ex + Environment.NewLine, Encoding.UTF8);
                }
                catch
                {
                }
                if (test)
                {
                    Environment.ExitCode = 90;
                }
                else
                {
                    MessageBox.Show(ex is InvalidDataException ? ex.Message : "程序启动失败，详情见错误日志。", "流光日程");
                }
            }
        }
    }

    static int RunDataTest()
    {
        string path = Path.GetTempFileName();
        try
        {
            string malformed = "[{\"Title\":\"keep\"},null]";
            File.WriteAllText(path, malformed);
            bool rejected = false;
            try
            {
                TaskStorage.Read(path);
            }
            catch
            {
                rejected = true;
            }
            if (!rejected || File.ReadAllText(path) != malformed) return 31;

            TaskStorage.Write(path, new[] { new TaskItem { Title = "saved", IsAwaitingReview = true } });
            TaskItem review = TaskStorage.Read(path).Single();
            if (review.Title != "saved" || !review.IsAwaitingReview || review.IsDone || review.StatusText != "已完成待确认") return 32;

            TaskStorage.Write(path, new[] { new TaskItem { Title = "review roundtrip", IsAwaitingReview = true } });
            TaskItem roundtrip = TaskStorage.Read(path).Single();
            if (!roundtrip.IsAwaitingReview || roundtrip.IsDone || roundtrip.StatusText != "已完成待确认") return 37;

            review.IsDone = true;
            if (!review.IsDone || review.IsAwaitingReview) return 35;

            TaskStorage.Write(path, new[] { review });
            review = TaskStorage.Read(path).Single();
            if (!review.IsDone || review.IsAwaitingReview) return 36;

            DateTime now = DateTime.Now;
            DateTime missed = now.AddHours(-2);
            DateTime stale = now.AddHours(-26);
            var recent = new TaskItem { Title = "missed", DueDate = missed.ToString("yyyy-MM-dd"), DueTime = missed.ToString("HH:mm"), Reminder = 10 };
            var old = new TaskItem { Title = "stale", DueDate = stale.ToString("yyyy-MM-dd"), DueTime = stale.ToString("HH:mm"), Reminder = 10 };
            var waiting = new TaskItem { Title = "waiting", DueDate = missed.ToString("yyyy-MM-dd"), DueTime = missed.ToString("HH:mm"), Reminder = 10, IsAwaitingReview = true };
            TaskStorage.Write(path, new[] { recent, old, waiting });

            if (TaskStorage.ClaimReminder(path, recent.Id, now) == null
                || TaskStorage.ClaimReminder(path, recent.Id, now) != null
                || TaskStorage.ClaimReminder(path, old.Id, now) != null
                || TaskStorage.ClaimReminder(path, waiting.Id, now) != null)
            {
                return 34;
            }
            return 0;
        }
        catch
        {
            return 33;
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".tmp")) File.Delete(path + ".tmp");
        }
    }
}
