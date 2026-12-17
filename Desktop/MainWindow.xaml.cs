using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using WorkMemo.Core;
using Forms = System.Windows.Forms;

namespace WorkMemo.Desktop;

public sealed class TaskCheck:CheckBox
{
    public event RoutedEventHandler? Toggled;
    protected override void OnToggle()=>Toggled?.Invoke(this,new RoutedEventArgs());
}
public partial class MainWindow : Window
{
    private readonly ReminderStore _store;
    private readonly DispatcherTimer _timer;
    private readonly Forms.NotifyIcon _tray;
    private long[] _popupIds = [];
    private Window? _badge;
    private Button? _badgeButton;
    private ReminderWindow? _popup;
    private bool _exiting;
    private bool _trayHintShown;


    private readonly MainPlacement placement;
    public MainWindow(ReminderStore store,string settingsFolder,bool testing=false)
    {
        _store = store;
        InitializeComponent();
        placement=new MainPlacement(this,settingsFolder);

        Scope.SelectedValuePath=Stage.SelectedValuePath="Id";
        LoadStates();
        OnDay.SelectedDate=Through.SelectedDate=DateTime.Today;

        Stage.IsEnabled=false;
        Tasks.SelectionChanged+=(_,_)=>{
            syncing=true;
            var selected=(Tasks.SelectedItem as TaskRow)?.Item.Stage;
            Stage.IsEnabled=selected is not null and not 3;
            Stage.ItemsSource=states.Where(s=>s.Id!=3 && (s.Active || s.Id==selected)).ToArray();
            Stage.SelectedValue=selected;
            syncing=false;
        };
        void CommitStage(){
            if(!syncing && Tasks.SelectedItem is TaskRow row && Stage.SelectedValue is int id && id!=row.Item.Stage)
                ChangeStage(row,id);
        }
        Stage.SelectionChanged+=(_,_)=>{if(!Stage.IsDropDownOpen)CommitStage();};
        Stage.DropDownClosed+=(_,_)=>CommitStage();
        OpenMode.Click+=(_,_)=>ShowTasks(false);
        DoneMode.Click+=(_,_)=>ShowTasks(true);
        Scope.SelectionChanged+=(_,_)=>{if(!syncing){quick=-1;RefreshFilter();}};
        OnDay.SelectedDateChanged+=(_,_)=>RefreshFilter();
        Through.SelectedDateChanged+=(_,_)=>RefreshFilter();
        // Presets use local calendar dates. The two pickers retain the custom range.
        ClearSearch.Click+=(_,_)=>Query.Clear();
        HasDue.Checked+=(_,_)=>RefreshFilter();
        HasDue.Unchecked+=(_,_)=>RefreshFilter();
        Query.TextChanged+=(_,_)=>RefreshFilter();
        Filter.SelectionChanged+=(_,_)=>RefreshFilter();

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开 WorkMemo", null, (_, _) => Dispatcher.Invoke(ShowMain));
        menu.Items.Add("完全退出", null, (_, _) => Dispatcher.BeginInvoke(new Action(ExitApp)));
        _tray = new Forms.NotifyIcon
        {
            Icon = System.Drawing.SystemIcons.Information,
            Text = "WorkMemo · 工作备忘录",
            ContextMenuStrip = menu,
            Visible = !testing
        };
        _tray.DoubleClick += (_, _) => Dispatcher.Invoke(ShowMain);
        _tray.BalloonTipClicked += (_, _) => Dispatcher.Invoke(ShowMain);

        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _timer.Tick += (_, _) => CheckDue();
    }

    public void Start()
    {
        UpdateRows();
        if(ShowActivated) TitleInput.Focus();
        TryAction(()=>_store.Backup(true));
        _timer.Start();
        CheckDue();
    }

    private Window? floating;
    private readonly TextBlock concise=new(){MaxWidth=270,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(10)};
    private void Float_Click(object sender,RoutedEventArgs e){
        if(floating!=null){floating.Close();return;}
        floating=new Window{Title="今日与逾期 · 双击打开",Content=concise,Topmost=true,ShowActivated=false,
            SizeToContent=SizeToContent.WidthAndHeight,MinWidth=245,MaxHeight=350,ShowInTaskbar=false};
        floating.MouseDoubleClick+=(_,_)=>ShowMain();
        floating.Closed+=(_,_)=>{floating!.Content=null;floating=null;};
        floating.Show();
    }
    protected override void OnPreviewKeyDown(KeyEventArgs e){
        base.OnPreviewKeyDown(e);
        if(Keyboard.Modifiers!=ModifierKeys.Control)return;
        switch(e.Key){
            case Key.N:ShowTasks(false);TitleInput.Focus();TitleInput.SelectAll();break;
            case Key.F:if(!Workspace.IsVisible)ShowTasks(false);Query.Focus();Query.SelectAll();break;
            default:return;
        }
        e.Handled=true;
    }
    private void Backup_Click(object sender,RoutedEventArgs e)=>TryAction(()=>{
        var list=new ListBox{Height=230,Margin=new Thickness(10)};
        var make=new Button{Content="立即备份"};
        var restore=new Button{Content="恢复所选版本…"};
        var pane=new StackPanel{Children={list,make,restore}};
        var dialog=new Window{Owner=this,Content=pane,Title="本地备份 · 每日首次运行自动保存",Width=400,Height=390,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        void Reload()=>list.ItemsSource=_store.Backups().Select(p=>new{Path=p,Name=System.IO.Path.GetFileName(p)}).ToArray();
        list.DisplayMemberPath="Name";list.SelectedValuePath="Path";Reload();
        make.Click+=(_,_)=>TryAction(()=>{_store.Backup();Reload();});
        restore.Click+=(_,_)=>TryAction(()=>{
            if(list.SelectedValue is not string path)return;
            if(MessageBox.Show(dialog,"将先备份当前数据，再用所选版本替换所有任务、日志和模板。继续吗？","确认恢复",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            _store.Restore(path);LoadStates();dialog.Close();_popupIds=[];UpdateRows();CheckDue();Feedback.Text="已恢复。";
        });
        dialog.ShowDialog();
    });
    private Func<DateTime> localToday=()=>DateTime.Today;
    private void Planner_Click(object sender,RoutedEventArgs e)=>TryAction(()=>{
        var dialog=new Planner(_store,((sender as Button)?.DataContext as TaskRow)?.Item){Owner=this,ShowActivated=ShowActivated,Opacity=Opacity,ShowInTaskbar=false};
        if(sender is Button {Tag:"Plan"})dialog.Loaded+=(_,_)=>{
            dialog.PlanDay.BringIntoView();
            if(dialog.ShowActivated)dialog.PlanDay.Focus();
        };
        dialog.ShowDialog();
        if(dialog.RequestedPlan is DateTime day){
            ShowTasks(false);
            NewPlan.SelectedDate=day;
            TitleInput.Focus();
        }
        _popupIds=[];
        UpdateRows();CheckDue();
    });
    private void Journal_Click(object sender,RoutedEventArgs e)=>TryAction(()=>{
        new JournalWindow(_store){Owner=this,ShowActivated=ShowActivated,Opacity=Opacity,ShowInTaskbar=false}.ShowDialog();
    });
    private bool syncing;
    private List<ProgressState> states=[];
    private int quick=-1;
    private void Quick_Click(object sender,RoutedEventArgs e)=>Quick(int.Parse((string)((Button)sender).Tag));
    private void Quick(int id){
        syncing=true;
        Scope.SelectedIndex=0;quick=id;
        syncing=false;
        RefreshFilter();
    }
    private void LoadStates(){
        syncing=true;
        try{
            states=_store.States();
            quick=-1;
            Working.Content=states.First(s=>s.Id==1).ToString();
            Scope.ItemsSource=states.Where(s=>s.Id is not (0 or 1 or 3)).Prepend(new ProgressState(-1,"更多筛选"))
                .Append(new ProgressState(-4,"快超期")).Append(new ProgressState(-3,"已超期"))
                .Append(new ProgressState(-2,"收集箱")).ToArray();
            Scope.SelectedIndex=0;
        }finally{syncing=false;}
    }
    private void Manage_Click(object sender,RoutedEventArgs e)=>TryAction(()=>{
        new StateManager(_store){Owner=this}.ShowDialog();
        LoadStates();UpdateRows();
    });
    private enum CompletionRange { Week, Month, All, Custom }
    private CompletionRange completionRange;
    private static (DateTime? Start,DateTime? End) Bounds(CompletionRange range,DateTime today,DateTime? from=null,DateTime? to=null){
        today=today.Date;
        return range switch{
            CompletionRange.Week=>ReminderStore.Period(today),
            CompletionRange.Month=>(today.AddMonths(-1),today),
            CompletionRange.Custom=>(from?.Date,to?.Date),
            _=>(null,null)
        };
    }
    private void Range_Click(object sender,RoutedEventArgs e){
        completionRange=sender==ThisWeek?CompletionRange.Week:sender==RecentMonth?CompletionRange.Month:
            sender==AnyDay?CompletionRange.All:CompletionRange.Custom;
        RefreshFilter();
        if(Tasks.Items.Count>0)Tasks.ScrollIntoView(Tasks.Items[0]);
        FindScroller(Tasks)?.ScrollToTop();
    }
    private static void AddHeadings(TaskRow[] rows){
        // Attach headings to the first matching task so containers stay virtualized.
        var days=rows.GroupBy(r=>r.Item.CompletionDate).ToArray();
        var multiWeek=days.Where(g=>g.Key.HasValue).Select(g=>ReminderStore.Period(g.Key!.Value).Start).Distinct().Take(2).Count()>1;
        DateTime? lastWeek=null;
        foreach(var group in days){
            var first=group.First();
            if(group.Key is not DateTime day){
                first.DayHeading=$"完成日期未记录   ·   {group.Count()} 项";
                continue;
            }
            var week=ReminderStore.Period(day);
            if(multiWeek && lastWeek!=week.Start)
                first.WeekHeading=$"{week.Start:yyyy-MM-dd}  至  {week.End:yyyy-MM-dd}";
            lastWeek=week.Start;
            first.DayHeading=$"{day:yyyy年M月d日}  星期{"日一二三四五六"[(int)day.DayOfWeek]}   ·   {group.Count()} 项";
        }
    }
    private DateTime lastDay;
    private long lastMinute;
    private void RefreshFilter(){if(!syncing)TryAction(UpdateRows);}
    private void TaskNav_Click(object sender,RoutedEventArgs e)=>ShowTasks(false);
    private void Reset_Click(object sender,RoutedEventArgs e)=>ShowTasks(DoneMode.IsChecked==true);
    private void ShowTasks(bool done){

        syncing=true;
        try{
            Settings.Visibility=Visibility.Collapsed;Workspace.Visibility=Visibility.Visible;
            TaskNav.Style=(Style)FindResource("Primary");
            OpenMode.IsChecked=!done;DoneMode.IsChecked=done;
            completionRange=CompletionRange.Week;
            quick=-1;Scope.SelectedIndex=0;OnDay.SelectedDate=Through.SelectedDate=DateTime.Today;
            HasDue.IsChecked=false;
            Query.Clear();Filter.SelectedIndex=0;Feedback.Text="";
        }finally{syncing=false;}
        RefreshFilter();
    }
    private void Settings_Click(object sender,RoutedEventArgs e){

        TaskNav.Style=(Style)FindResource(typeof(Button));Page.Text="设置";Feedback.Text="";
        Settings.Visibility=Visibility.Visible;Workspace.Visibility=Visibility.Collapsed;
    }
 
    private void UpdateRows()=>UpdateRows(false);
    // 重新查询后统一筛选、排序。定时刷新尽量保留选中项和滚动位置。
    private void UpdateRows(bool clockRefresh)
    {
        var items = _store.All();
        var selected=(Tasks.SelectedItem as TaskRow)?.Id;
        var project=Filter.SelectedIndex>0?Filter.SelectedItem as string:null;
        syncing=true;
        var projects=items.Select(i=>i.Project).Where(p=>p!="").Distinct().Order().ToList();
        Filter.ItemsSource=projects.Prepend("全部项目").ToArray();
        Filter.SelectedIndex=project==null?0:projects.IndexOf(project)+1;
        syncing=false;
        lastDay=DateTime.Today;
        bool done=DoneMode.IsChecked==true;
        QuickBar.Visibility=StageBar.Visibility=HasDue.Visibility=done?Visibility.Collapsed:Visibility.Visible;
        var scope=Scope.SelectedValue is int n && n!=-1?n:quick;
        foreach(var button in new[]{AllTasks,NotStarted,Working})
            button.Style=scope==int.Parse((string)button.Tag)?(Style)FindResource("Primary"):(Style)FindResource(typeof(Button));
        Dates.Visibility=done?Visibility.Visible:Visibility.Collapsed;
        var (start,end)=Bounds(completionRange,lastDay,OnDay.SelectedDate,Through.SelectedDate);
        DateFields.Visibility=done && completionRange==CompletionRange.Custom?Visibility.Visible:Visibility.Collapsed;
        if(done){
            var active=completionRange switch{CompletionRange.Week=>ThisWeek,CompletionRange.Month=>RecentMonth,CompletionRange.All=>AnyDay,_=>CustomDays};
            foreach(var button in new[]{ThisWeek,RecentMonth,AnyDay,CustomDays})
                button.Style=(Style)FindResource(button==active?(object)"Primary":typeof(Button));
        }
        bool reversed=done && start>end;
        Guide.Text=done?completionRange switch{
            CompletionRange.All=>"全部完成记录，含未记录完成日期的旧任务。",
            CompletionRange.Custom=>"按实际完成日期筛选，含起止当天。留空一端表示不限。",
            _=>$"完成日期   {start:yyyy-MM-dd}  至  {end:yyyy-MM-dd}"
        }:"回车添加待办，做完打勾。已做过的事直接记为已完成。需要提醒时点详情。";
        var now=DateTimeOffset.Now;
        bool Include(WorkItem i){
            if(i.Done!=done || (HasDue.IsChecked==true && i.Due==null))return false;
            if(done){
                var day=i.CompletionDate;
                return (!start.HasValue || day>=start) && (!end.HasValue || day<=end);
            }
            return scope switch{
                -2=>i.Project=="",-3=>i.Due<=now,-4=>i.Priority(now)==-1,>=0=>i.Stage==scope,_=>true
            };
        }
        var search=Query.Text.Trim();
        var matches=items.Where(i=>Include(i)
            && (Filter.SelectedIndex<=0 || i.Project==project)
            && i.Title.Contains(search,StringComparison.CurrentCultureIgnoreCase));
        var ordered=done
            ?matches.OrderByDescending(i=>i.CompletionDate).ThenByDescending(i=>i.Finished).ThenByDescending(i=>i.Id)
            :matches.OrderBy(i=>i.PendingOrder(now));
        var rows=ordered.Select(x=>new TaskRow(x,now,states.FirstOrDefault(s=>s.Id==x.Stage)?.ToString()??"旧进度")).ToArray();
        concise.Text=string.Join(Environment.NewLine,items.Where(i=>i.Matches(1,DateTimeOffset.Now)||i.Matches(2,DateTimeOffset.Now)).Take(6)
            .Select(i=>$"{i.Due?.LocalDateTime:MM-dd HH:mm}   {i.Title}").DefaultIfEmpty("今天暂无到期任务"));
        if(Workspace.Visibility==Visibility.Visible)Page.Text=$"{(done?"已完成":"未完成")} · {rows.Length} 项";
        for(int index=0;index<rows.Length;index++) rows[index].Number=index+1;
        if(clockRefresh && Tasks.ItemsSource is TaskRow[] previous && previous.Select(r=>r.Item).SequenceEqual(rows.Select(r=>r.Item))){
            foreach(var r in previous)r.RefreshTime(now);
            return;
        }
        if(done)AddHeadings(rows);
        var viewer=clockRefresh?FindScroller(Tasks):null;
        var offset=viewer?.VerticalOffset;
        Tasks.ItemsSource=rows;
        Tasks.SelectedItem=rows.FirstOrDefault(r=>r.Id==selected);
        if(viewer!=null && offset.HasValue)viewer.ScrollToVerticalOffset(offset.Value);
        Empty.Text=Query.Text!=""||Filter.SelectedIndex>0||Scope.SelectedIndex>0||HasDue.IsChecked==true
            ?"没有匹配的事项，试试重置筛选。":done?"暂无完成记录，可切换日期查看。":"暂无待办。写下一件事，按回车添加。";
        if(reversed)Empty.Text="开始日期不能晚于结束日期，请调整日期。";
        Empty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void TitleInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        AddTask();
    }

    private void Add_Click(object sender,RoutedEventArgs e)=>AddTask();
    private void LogDone(object sender,RoutedEventArgs e)=>TryAction(()=>{
        var title=TitleInput.Text.Trim();
        if(title==""){Feedback.Text="先写下事项名称。";TitleInput.Focus();return;}
        Record(new CompletionWindow(_store,title){ShowActivated=ShowActivated,Opacity=Opacity});
    });
    private void Record(CompletionWindow dialog){
        dialog.Owner=this;
        if(dialog.ShowDialog()!=true)return;
        TitleInput.Clear();NewPlan.SelectedDate=null;ShowTasks(true);
        completionRange=CompletionRange.Custom;
        syncing=true;
        try{OnDay.SelectedDate=Through.SelectedDate=dialog.SavedDay;}finally{syncing=false;}
        UpdateRows();
        var row=Tasks.Items.OfType<TaskRow>().FirstOrDefault(r=>r.Id==dialog.SavedId);
        if(row!=null)Tasks.ScrollIntoView(row);
        Feedback.Text=$"已记入 {dialog.SavedDay:yyyy-MM-dd} 的完成清单和工作总结。";
        TitleInput.Focus();
    }
    // 回车和添加按钮共用此入口。写入成功后才清空输入，避免失败时丢失选择。
    private void AddTask()=>TryAction(()=>{
        var title=TitleInput.Text.Trim();
        if(title==""){Feedback.Text="先写下事项名称。";TitleInput.Focus();return;}
        var planned=ReminderStore.NewTaskStart(NewPlan.SelectedDate,localToday());
        var id=_store.Add(title,null,"",planned);
        NewPlan.SelectedDate=null;
        TitleInput.Clear();ShowTasks(false);
        var row=Tasks.Items.OfType<TaskRow>().FirstOrDefault(r=>r.Id==id);
        if(row!=null)Tasks.ScrollIntoView(row);
        TitleInput.Focus();
        Feedback.Text=$"已添加待办，计划于 {planned:yyyy-MM-dd} 开始。";
    });

    private void TestReminder_Click(object sender, RoutedEventArgs e) => TryAction(() =>
    {
        _store.Add("试提醒：验证 WorkMemo 到期弹窗", DateTimeOffset.Now.AddSeconds(15));
        Feedback.Text = "已创建试提醒。现在可以关主窗口，约 15 秒后看主屏幕上方。";
        UpdateRows();
    });

    // 只刷新当前筛选结果，不重置搜索条件、重新排提醒或切换任务状态。
    private void ReviseCompletion_Click(object sender,RoutedEventArgs e)=>TryAction(()=>{
        if(sender is not Button {DataContext:TaskRow {Item:{Done:true} item}})return;
        var dialog=new CompletionWindow(_store,item.Title,item){Owner=this,Opacity=Opacity,ShowActivated=ShowActivated};
        if(dialog.ShowDialog()!=true)return;
        UpdateRows();
        Feedback.Text=$"已保存修改，完成记录归入 {dialog.SavedDay:yyyy-MM-dd}。";
    });

    private void Complete_Click(object sender,RoutedEventArgs e){
        if(sender is FrameworkElement {DataContext:TaskRow row})
            ChangeStage(row,row.Item.Done?null:3);
    }
    private void ChangeStage(TaskRow row,int? stage)=>TryAction(()=>{
        var i=row.Item;
        if(stage==null){
            _store.Reopen(i.Id);
            ShowTasks(false);
            var restored=Tasks.Items.OfType<TaskRow>().Single(r=>r.Id==i.Id);
            Tasks.SelectedItem=restored;
            Tasks.ScrollIntoView(restored);
            Tasks.Focus();
            var name=states.Single(s=>s.Id==restored.Item.Stage).Name;
            Feedback.Text=$"已恢复为未完成 · {name}。"+(i.Cycle>0?"已生成的下一期保留。":"");
            CheckDue();
            return;
        }
        _store.SetStage(i.Id,stage.Value);
        Feedback.Text=stage==3?"已完成，时间已自动记录。":"状态已更新。";
        UpdateRows();CheckDue();
    });
    // 窗口只负责确认和刷新。任务、进展及附件由 Core 在同一事务内处理。
    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.DataContext is not TaskRow row) return;
        if(!Planner.ConfirmDeletion(this,"删除任务？",row.Title,
            "将一并删除此任务的全部进展、已存截图和附件记录（包括存档副本）。电脑上的原文件和其他任务都会保留，子任务将独立保留。此操作无法撤销。"))return;
        TryAction(() =>
        {
            _store.Delete(row.Id);
            CheckDue();
            Feedback.Text = "已删除任务。";
            UpdateRows();
        });
    }

    private static ScrollViewer? FindScroller(DependencyObject node){
        if(node is ScrollViewer viewer)return viewer;
        for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);i++)
            if(FindScroller(System.Windows.Media.VisualTreeHelper.GetChild(node,i)) is ScrollViewer child)return child;
        return null;
    }
    private void CheckDue() => TryAction(() =>
    {
        var dayChanged=lastDay!=DateTime.Today; if(dayChanged) {lastDay=DateTime.Today; TryAction(()=>_store.Backup(true));}
        var changed = _store.Advance(DateTimeOffset.UtcNow);
        var remaining = _store.All().Where(x => !x.Done).ToArray();
        var showing = remaining.Where(x => x.IsPopup).ToArray();
        var ids = showing.Select(x => x.Id).ToArray();
        if (showing.Length == 0)
        {
            _popup?.Hide();
        }
        else
        {
            if (_popup is null)
            {
                _popup = new ReminderWindow(
                    () => ResolvePopup(null),
                    () => ResolvePopup(DateTimeOffset.UtcNow.AddMinutes(10)));
                _popup.Closing += (_, e) =>
                {
                    // Only explicit actions resolve a reminder. Alt+F4 cannot silently ack it.
                    if (!_exiting)
                        e.Cancel = true;
                };
            }
            if (!_popupIds.SequenceEqual(ids) || !_popup.IsVisible)
                _popup.Update(showing);
            if (!_popup.IsVisible) _popup.Show();
        }
        _popupIds = ids;
        UpdateBadge(remaining.Count(x => x.IsUnread));
        var minute=DateTimeOffset.Now.ToUnixTimeSeconds()/60;
        if(lastMinute!=minute)
            foreach(var planner in Application.Current.Windows.OfType<Planner>())planner.RefreshCountdown(DateTimeOffset.Now);
        if ((changed || dayChanged || lastMinute!=minute) && IsVisible) UpdateRows(!dayChanged);
        lastMinute=minute;
    });

    private void ResolvePopup(DateTimeOffset? snooze) => TryAction(() =>
    {
        _store.Resolve(_popupIds, snooze);
        CheckDue();
        if (IsVisible) UpdateRows();
    });

    private void UpdateBadge(int count)
    {
        if (count == 0)
        {
            _badge?.Hide();
            return;
        }
        if (_badge is null)
        {
            var button = new Button { Padding = new Thickness(15, 5, 15, 5) };
            button.Style = (Style)FindResource("Primary");
            _badgeButton = button;
            button.Click += (_, _) => TryAction(() =>
            {
                _store.OpenUnread(DateTimeOffset.UtcNow);
                CheckDue();
                if (IsVisible) UpdateRows();
            });
            _badge = new Window
            {
                Title = "WorkMemo 未读提醒", WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.WidthAndHeight,
                ShowInTaskbar = false, ShowActivated = false, Topmost = true,
                Content = button, FontFamily = FontFamily
            };
            _badge.Closing += (_, args) =>
            {
                if (!_exiting) { args.Cancel = true; _badge.Hide(); }
            };
            void PositionBadge()
            {
                var area = SystemParameters.WorkArea;
                _badge.Left = Math.Max(area.Left, area.Right - _badge.ActualWidth - 16);
                _badge.Top = area.Top + 16;
            }
            _badge.Loaded += (_, _) => PositionBadge();
            _badge.SizeChanged += (_, _) => PositionBadge();
        }
        _badgeButton!.Content = $"{count} 条未读提醒";
        if (!_badge.IsVisible) _badge.Show();
    }

    private void TryAction(Action action)
    {
        if (_exiting) return;
        try { action(); }
        catch (Exception ex)
        {
            Feedback.Text = "操作未完成：" + ex.Message;
        }
    }

    private void ShowMain()
    {
        if (_exiting) return;
        TryAction(UpdateRows);
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_exiting)
        {
            e.Cancel = true;
            Hide();
            if (!_trayHintShown)
            {
                _trayHintShown = true;
                _tray.ShowBalloonTip(2500, "WorkMemo 仍在运行", "双击托盘图标可重新打开。", Forms.ToolTipIcon.Info);
            }
        }
        base.OnClosing(e);
    }

    private void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        _timer.Stop();
        _tray.Visible = false;
        _tray.ContextMenuStrip?.Dispose();
        _tray.Dispose();
        floating?.Close();
        _popup?.Close();
        _badge?.Close();
        Application.Current.Shutdown();
    }

    private sealed class TaskRow(WorkItem item,DateTimeOffset now,string progress):INotifyPropertyChanged
    {
        public WorkItem Item => item;
        public long Id => item.Id;
        public string Title => (item.Parent is long p?$"↳ #{p}  ":"") + item.Title;
        public int Number { get; set; }
        public string? WeekHeading {get;set;}
        public string? DayHeading {get;set;}
        public Visibility WeekVisibility=>WeekHeading==null?Visibility.Collapsed:Visibility.Visible;
        public Visibility DayVisibility=>DayHeading==null?Visibility.Collapsed:Visibility.Visible;
        public Visibility NumberVisibility=>Number>0?Visibility.Visible:Visibility.Collapsed;
        public event PropertyChangedEventHandler? PropertyChanged;
        public string Risk=>item.DeadlineText(now);
        public Visibility RiskVisibility=>item.Done || item.Due==null?Visibility.Collapsed:Visibility.Visible;
        public string RiskColor=>item.Priority(now) switch{-2=>"#BD3434",-1=>"#A45A00",_=>"#59647A"};
        public void RefreshTime(DateTimeOffset instant){
            if(item.Done || item.Due==null)return;
            now=instant;
            PropertyChanged?.Invoke(this,new(nameof(Risk)));
            PropertyChanged?.Invoke(this,new(nameof(RiskColor)));
        }
 
        public Visibility ReviseVisibility=>item.Done?Visibility.Visible:Visibility.Collapsed;
        public Visibility PlanVisibility=>item.Done?Visibility.Collapsed:Visibility.Visible;
        public string Detail
        {
            get
            {
                var status = item.Done ? "已完成" : item.Alert switch
                {
                    AlertState.Acknowledged when item.Continuous && item.Next is DateTimeOffset again => $"已确认，{again.LocalDateTime:MM-dd HH:mm} 再提醒",
                    AlertState.Acknowledged => "已确认",
                    AlertState.Snoozed => item.Next is DateTimeOffset next?$"{next.LocalDateTime:MM-dd HH:mm} 再提醒":"稍后提醒",
                    AlertState.Unread or AlertState.RetryPending => "未读提醒",
                    AlertState.FirstPopup or AlertState.RetryPopup => "提醒中",
                    _ => item.RetryMinutes<0?"不提醒":item.Due is null ? "待办" : "待提醒"
                };
                if(item.Done)return $"{item.CompletedAt?.ToString("HH:mm")??"已完成"}   {item.Project}".TrimEnd();
                return string.Join("   ·   ",new[]{progress,item.Project,item.Received!=null?$"{item.DurationHours} 小时（周末不计）":null,item.Cycle>0?"重复":null,
                    item.Planned is DateTime date?(date==now.LocalDateTime.Date?"今天":$"{date:yyyy-MM-dd}"):null,
                    item.Due is DateTimeOffset due?$"{due.LocalDateTime:MM-dd HH:mm} 截止 · {status}":null}.Where(s=>!string.IsNullOrEmpty(s)));
            }
        }
    }
}
























