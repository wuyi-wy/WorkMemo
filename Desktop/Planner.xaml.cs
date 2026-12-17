using System;
using System.Linq;
using System.Windows.Controls;
using System.Windows;
using WorkMemo.Core;
namespace WorkMemo.Desktop;

public partial class Planner:Window
{
    readonly ReminderStore store;
    WorkItem? edit;
    WorkItem[] roots=[];
    internal DateTime? RequestedPlan {get;private set;}
    public Planner(ReminderStore store,WorkItem? selected)
    {
        InitializeComponent();
        this.store=store;
        CalendarPane.Visibility=selected==null?Visibility.Visible:Visibility.Collapsed;
        Editor.Visibility=selected==null?Visibility.Collapsed:Visibility.Visible;
        MaxHeight=SystemParameters.WorkArea.Height*.94;
        if(selected==null){
            Title="任务日历";Width=805;Height=540;MinWidth=675;
            Browse.ItemsSource=new[]{"新增与完成","按计划日期","按截止日期"};
            Browse.SelectedIndex=0;
            Month.SelectedDate=Month.DisplayDate=DateTime.Today;
            Browse.SelectionChanged+=(_,_)=>Attempt(RefreshCalendar);
            Month.SelectedDatesChanged+=(_,_)=>Attempt(RefreshCalendar);
            RefreshCalendar();return;
        }
        Retry.ItemsSource=new[]{"未确认时，5 分钟后再提醒一次","未确认时，10 分钟后再提醒一次","未确认时，30 分钟后再提醒一次","仅在到期时提醒一次","不提醒","持续提醒 · 每 5 分钟","持续提醒 · 每 10 分钟","持续提醒 · 每 30 分钟"};
        Retry.SelectionChanged+=(_,_)=>ShowDeadline();
        Mode.ItemsSource=new[]{"手动选日期和时间（可留空）","从收到时间起算（自定义小时，周末不计）"};
        Mode.SelectionChanged+=(_,_)=>{Calculation.Visibility=Mode.SelectedIndex==1?Visibility.Visible:Visibility.Collapsed;RefreshCountdown(DateTimeOffset.Now);};
        Repeat.ItemsSource=new[]{"不重复","每日","每周","每月"};

        Deadline.SelectedDateChanged+=(_,_)=>ShowDeadline();
        Clock.TextChanged+=(_,_)=>ShowDeadline();

        Presets.SelectionChanged+=(_,_)=>{
            if(Presets.SelectedItem is ValueTuple<string,string,int> t){
                LoadItem(null);Subject.Text=t.Item1;ProjectName.Text=t.Item2;Repeat.SelectedIndex=t.Item3;
            }
        };
        Refresh();LoadItem(selected);
    }
    void Refresh(){
        var items=store.All();
        var parent=Master.SelectedIndex>0?roots[Master.SelectedIndex-1].Id:0;
        roots=items.Where(i=>i.Parent==null).ToArray();
        Master.ItemsSource=roots.Select(i=>$"#{i.Id} {i.Title}").Prepend("无").ToArray();
        Master.SelectedIndex=Array.FindIndex(roots,i=>i.Id==parent)+1;

        Presets.ItemsSource=store.Templates();
    }
    void LoadItem(WorkItem? i){
        edit=i;
        StartRow.Visibility=i?.Done==true?Visibility.Collapsed:Visibility.Visible;
        PlanDay.SelectedDate=i?.Planned;
        FinishAt.Visibility=i is {Done:false}?Visibility.Visible:Visibility.Collapsed;
        RefreshNotes();
        Progress.ItemsSource=store.States().Where(s=>(s.Active && s.Id!=3) || s.Id==i?.Stage).ToArray();
        Progress.SelectedValue=i?.Stage??0;
        Progress.IsEnabled=i?.Done!=true;
        Heading.Text=i==null?"新任务内容":"任务内容";
        ChildButton.IsEnabled=i!=null && i.Parent==null;
        Retry.SelectedIndex=Array.IndexOf(Delays,i?.RetryMinutes??5,i?.Continuous==true?5:0);
        Subject.Text=i?.Title??"";
        ProjectName.Text=i?.Project??"";
        Mode.SelectedIndex=i?.Received==null?0:1;
        var arrival=i?.Received?.LocalDateTime??DateTime.Now;
        Arrived.SelectedDate=arrival.Date;ArrivalTime.Text=arrival.ToString("HH:mm");
        calculated=i?.Received;
        calculatedHours=i?.DurationHours??48;
        Hours.Text=calculatedHours==48?"":calculatedHours.ToString(System.Globalization.CultureInfo.CurrentCulture);
        Deadline.SelectedDate=i?.Due?.LocalDateTime.Date;
        Clock.Text=i?.Due?.LocalDateTime.ToString("HH:mm")??"17:30";
        Repeat.SelectedIndex=i?.Cycle??0;
        Master.SelectedIndex=Array.FindIndex(roots,r=>r.Id==i?.Parent)+1;
        Message.Text="";
        ShowDeadline();
        loadedFields=EditorFields();
    }
    object? loadedFields;
    void ClearPlan_Click(object sender,RoutedEventArgs e)=>PlanDay.SelectedDate=null;
    object EditorFields()=>new {Subject.Text,Project=ProjectName.Text,Progress.SelectedValue,ParentIndex=Master.SelectedIndex,
        Cycle=Repeat.SelectedIndex,Reminder=Retry.SelectedIndex,DeadlineMode=Mode.SelectedIndex,
        Due=Deadline.SelectedDate,DueTime=Clock.Text,Received=Arrived.SelectedDate,ReceivedTime=ArrivalTime.Text,Duration=Hours.Text};
    void FinishAt_Click(object sender,RoutedEventArgs e)=>Attempt(()=>{
        if(edit is not {Done:false} item)return;
        if(item.Planned!=PlanDay.SelectedDate || !Equals(loadedFields,EditorFields())){
            Message.Text="任务内容有未保存的修改，请先保存任务，再打开详情指定完成时间。";
            return;
        }
        var dialog=new CompletionWindow(store,item.Title,item){Owner=this,Opacity=Opacity,ShowActivated=ShowActivated};
        if(dialog.ShowDialog()==true)Close();
    });
    void RefreshNotes(){
        NotesPanel.Visibility=edit==null?Visibility.Collapsed:Visibility.Visible;
        if(edit==null)return;
        var notes=store.TaskEntries(edit.Id);
        NotesTitle.Text=notes.Count==0?"进展":$"进展 · {notes.Count} 条";
        NotesHistory.Visibility=notes.Count==0?Visibility.Collapsed:Visibility.Visible;
        NoteRows.Children.Clear();
        foreach(var group in notes.OrderBy(n=>n.Day).ThenBy(n=>n.Id).GroupBy(n=>n.Day)){
            NoteRows.Children.Add(new TextBlock{
                Text=group.Key.ToString("yyyy年M月d日"),FontSize=12,FontWeight=FontWeights.SemiBold,
                Foreground=(System.Windows.Media.Brush)FindResource("Muted"),Margin=new Thickness(0,10,0,0)
            });
            foreach(var note in group){
            var row=new DockPanel{Margin=new Thickness(0,6,0,2)};
            var change=new Button{Content="编辑",Padding=new Thickness(8,3,8,3),FontSize=12,VerticalAlignment=VerticalAlignment.Top};
            var remove=new Button{Content="删除",Padding=change.Padding,FontSize=12,VerticalAlignment=VerticalAlignment.Top,
                Background=System.Windows.Media.Brushes.Transparent,Foreground=System.Windows.Media.Brushes.Firebrick,
                Margin=new Thickness(4,0,0,0),ToolTip="删除这条进展"};
            DockPanel.SetDock(remove,Dock.Right);
            remove.Click+=(_,_)=>Attempt(()=>DeleteProgress(note));
            row.Children.Add(remove);
            DockPanel.SetDock(change,Dock.Right);
            change.Click+=(_,_)=>OpenProgress(note);
            row.Children.Add(change);
            row.Children.Add(new TextBox{
                Text=note.Note,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,
                BorderThickness=new Thickness(0),Padding=new Thickness(0,3,6,3),
                Background=System.Windows.Media.Brushes.Transparent
            });
            NoteRows.Children.Add(row);
            var files=store.FilesFor(note.Id);
            if(files.Count>0){
                var tiles=new WrapPanel();
                foreach(var file in files)tiles.Children.Add(ProgressMedia.Tile(this,store,file));
                NoteRows.Children.Add(tiles);
            }
            }
        }
    }
    void DeleteProgress(Entry note){
        if(edit==null)return;
        var label=$"{note.Day:yyyy年M月d日}  ·  "+(string.IsNullOrWhiteSpace(note.Note)?"仅附件":note.Note.ReplaceLineEndings(" "));
        if(!ConfirmDeletion(this,"删除这条进展？",label,
            "将删除这条进展及其在软件内的附件链接、截图和存档副本。外部原文件、任务和其他进展都会保留。此操作无法撤销。"))return;
        store.DeleteProgress(edit.Id,note.Id);
        RefreshNotes();
        Message.Text="已删除这条进展。";
    }
    // 删除整项任务和单条进展共用确认窗口，调用方分别说明影响范围。默认选中取消。
    internal static bool ConfirmDeletion(Window owner,string title,string label,string explanation){
        var dialog=new Window{Title=title,Owner=owner,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            ShowInTaskbar=false,ShowActivated=owner.ShowActivated,Opacity=owner.Opacity,Width=420,SizeToContent=SizeToContent.Height,
            ResizeMode=ResizeMode.NoResize,FontSize=14,FontFamily=owner.FontFamily};
        var body=new StackPanel{Margin=new Thickness(20)};
        dialog.Content=body;
        body.Children.Add(new TextBlock{Text=label,
            TextTrimming=TextTrimming.CharacterEllipsis,FontWeight=FontWeights.SemiBold});
        body.Children.Add(new TextBlock{Text=explanation,
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,18)});
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        var cancel=new Button{Content="取消",IsCancel=true,IsDefault=true};
        var confirm=new Button{Content="确认删除",Foreground=System.Windows.Media.Brushes.White,
            Background=System.Windows.Media.Brushes.Firebrick,Margin=new Thickness(8,0,0,0)};
        cancel.Click+=(_,_)=>dialog.DialogResult=false;
        confirm.Click+=(_,_)=>dialog.DialogResult=true;
        actions.Children.Add(cancel);actions.Children.Add(confirm);body.Children.Add(actions);
        dialog.Loaded+=(_,_)=>{if(owner.ShowActivated)cancel.Focus();};
        return dialog.ShowDialog()==true;
    }
    void WriteProgress(object sender,RoutedEventArgs e)=>OpenProgress(null);
    void OpenProgress(Entry? entry)=>Attempt(()=>{
        if(edit==null)return;
        var dialog=new ProgressNote(store,edit,entry){Owner=this,ShowActivated=ShowActivated,Opacity=Opacity};
        if(dialog.ShowDialog()!=true)return;
        var offset=NotesHistory.VerticalOffset;
        RefreshNotes();
        if(entry==null)NotesHistory.ScrollToEnd();else NotesHistory.ScrollToVerticalOffset(offset);
        Message.Text="进展已保存到当前任务。";
    });
    static readonly int[] Delays=[5,10,30,0,-1,5,10,30];
    void ClearDeadline(object sender,RoutedEventArgs args){
        Mode.SelectedIndex=0;Deadline.SelectedDate=null;
        Message.Text=Repeat.SelectedIndex>0?"重复任务需要截止日期。如需取消重复，请在更多中调整。":"";
    }
    internal void RefreshCountdown(DateTimeOffset now){
        Countdown.Visibility=Visibility.Collapsed;
        Countdown.Text="";
        if(edit?.Done==true || Deadline.SelectedDate is not DateTime date ||
            !TimeOnly.TryParseExact(Clock.Text,"HH:mm",System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None,out var clock))return;
        var local=date.Date+clock.ToTimeSpan();
        if(TimeZoneInfo.Local.IsInvalidTime(local)||TimeZoneInfo.Local.IsAmbiguousTime(local))return;
        var due=edit?.Due?.LocalDateTime is DateTime old && old.Date==date.Date && old.ToString("HH:mm")==Clock.Text?edit.Due:new DateTimeOffset(local);
        Countdown.Text=WorkItem.FormatDeadline(due,Mode.SelectedIndex==1?calculated:null,now);
        Countdown.Visibility=Visibility.Visible;
    }
    void ShowDeadline(){
        RefreshCountdown(DateTimeOffset.Now);
        var date=Deadline.SelectedDate;
        Clock.Visibility=RemoveDue.Visibility=date.HasValue?Visibility.Visible:Visibility.Collapsed;
        Alerts.Visibility=date.HasValue && edit?.Done!=true?Visibility.Visible:Visibility.Collapsed;
        ReminderHint.Visibility=date.HasValue && edit?.Done!=true?Visibility.Visible:Visibility.Collapsed;
        ReminderHint.Text="";
        if(ReminderHint.Visibility!=Visibility.Visible)return;
        if(Retry.SelectedIndex==4){ReminderHint.Text="保留截止时间和超期标记，不弹窗。";return;}
        var same=edit?.Due?.LocalDateTime is DateTime old && old.Date==date && old.ToString("HH:mm")==Clock.Text;
        if(Retry.SelectedIndex>=5){
            var interval=Delays[Retry.SelectedIndex];
            ReminderHint.Text=$"到期后每 {interval} 分钟提醒，直到完成。30 秒未处理收为角标。点“知道了”后下次等 {interval*2} 分钟，点“10 分钟后提醒”只等 10 分钟。";
            if(same && edit is {Continuous:true,Next:DateTimeOffset scheduled} && edit.RetryMinutes==interval && !edit.IsPopup)
                ReminderHint.Text+=$" 下次提醒 {scheduled.LocalDateTime:MM-dd HH:mm}。";
            return;
        }
        ReminderHint.Text=(same?edit!.Alert:AlertState.Pending) switch{
            AlertState.Acknowledged=>"已确认提醒，任务仍未完成。",
            AlertState.Snoozed when edit?.Next is DateTimeOffset next=>$"将在 {next.LocalDateTime:MM-dd HH:mm} 再次提醒。",
            AlertState.Unread or AlertState.RetryPending=>"有未读提醒。",
            AlertState.FirstPopup or AlertState.RetryPopup=>"正在提醒。",
            _=>Retry.SelectedIndex==3?"到期弹窗，30 秒内未确认则收为角标。":"到期弹窗，30 秒内未确认则收为角标，从收起时开始计时。"
        };
    }
    void Attempt(Action a){try{a();}catch(Exception ex){Message.Text=DayHint.Text=ex.Message;}}
    void Schedule_Click(object sender,RoutedEventArgs e){
        RequestedPlan=Month.SelectedDate?.Date;
        if(RequestedPlan!=null)Close();
    }
    void RefreshCalendar(){
        var day=Month.SelectedDate?.Date;
        var items=store.All();
        Schedule.IsEnabled=day.HasValue;
        DayTitle.Text=day?.ToString("yyyy-MM-dd")??"请选择日期";
        int mode=Browse.SelectedIndex;
        var first=items.Where(t=>day.HasValue && (mode switch{
            1=>t.Planned==day,2=>t.Due?.LocalDateTime.Date==day,_=>t.CreatedDay==day
        })).OrderBy(t=>mode==2?t.Due:null).ThenBy(t=>t.Id).ToArray();
        var complete=items.Where(t=>day.HasValue && t.Done && t.CompletionDate==day).OrderBy(t=>t.CompletedAt).ToArray();
        void Fill(System.Windows.Controls.ItemsControl list,WorkItem[] rows,bool completed){
            list.Items.Clear();
            foreach(var item in rows){
                var prefix=completed?(item.CompletedAt?.ToString("HH:mm  ")??""):mode==2?$"{item.Due?.LocalDateTime:HH:mm}  ":"";
                var row=new System.Windows.Controls.Button{
                    Tag=item.Id,Content=new System.Windows.Controls.TextBlock{Text=prefix+item.Title,TextWrapping=TextWrapping.Wrap},
                    Background=System.Windows.Media.Brushes.White,Foreground=Foreground,Margin=new Thickness(0,2,6,2),
                    HorizontalContentAlignment=HorizontalAlignment.Left,ToolTip="打开任务详情"
                };
                row.Click+=(_,_)=>Attempt(()=>{
                    new Planner(store,store.All().Single(t=>t.Id==item.Id)){Owner=this,Opacity=Opacity,ShowActivated=ShowActivated,ShowInTaskbar=false}.ShowDialog();
                    RefreshCalendar();
                });
                list.Items.Add(row);
            }
        }
        FirstHeading.Text=(mode switch{1=>"当天计划",2=>"当天截止",_=>"当天新增"})+$" · {first.Length} 项";
        SecondHeading.Text=$"当天完成 · {complete.Length} 项";
        Completed.Visibility=SecondHeading.Visibility=mode==0?Visibility.Visible:Visibility.Collapsed;
        Fill(Added,first,false);
        Fill(Completed,mode==0?complete:[],true);
        DayHint.Text=mode==0?"新增按实际录入日，完成按实际完成日。同日新增并完成会分别列出。旧任务缺少日期时不推算。":"点击任务查看或编辑详情。";
    }
    void Child(object s,RoutedEventArgs e){
        if(edit==null || edit.Parent!=null){Message.Text="请先选中已保存的主任务。";return;}
        var main=edit;LoadItem(null);ProjectName.Text=main.Project;
        Master.SelectedIndex=Array.FindIndex(roots,i=>i.Id==main.Id)+1;
    }
    void SaveTemplate(object s,RoutedEventArgs e)=>Attempt(()=>{
        store.Template(Subject.Text,ProjectName.Text,Repeat.SelectedIndex);Refresh();Message.Text="模板已保存";
    });
    DateTimeOffset? calculated;
    double calculatedHours=48;
    double ReadHours(){
        var input=Hours.Text.Trim();
        if(input.Length==0)return 48;
        if(!double.TryParse(input,System.Globalization.NumberStyles.AllowDecimalPoint,System.Globalization.CultureInfo.CurrentCulture,out var h)
            || !double.IsFinite(h) || h<=0)throw new ArgumentException("请输入大于 0 的小时数，留空按 48 小时。");
        return h;
    }
    DateTimeOffset Arrival(){
        var day=Arrived.SelectedDate??throw new ArgumentException("请选择收到日期");
        return new DateTimeOffset(day.Date+TimeOnly.ParseExact(ArrivalTime.Text.Trim(),"HH:mm",System.Globalization.CultureInfo.InvariantCulture).ToTimeSpan());
    }
    internal void Calculate(object s,RoutedEventArgs e)=>Attempt(()=>{
        var arrival=Arrival();
        var hours=ReadHours();
        var end=WorkItem.CountWeekdays(arrival,hours).LocalDateTime;
        calculated=arrival;
        calculatedHours=hours;
        Deadline.SelectedDate=end.Date;Clock.Text=end.ToString("HH:mm");ShowDeadline();
        Message.Text=$"截止 {end:yyyy-MM-dd HH:mm}，可手动调整，确认后保存。";
    });
    internal void Save(object s,RoutedEventArgs e)=>Attempt(()=>{
        if(edit is {Done:false} item && item.Planned!=PlanDay.SelectedDate && Equals(loadedFields,EditorFields())){
            store.Plan(item.Id,PlanDay.SelectedDate);
            Close();
            return;
        }
        DateTimeOffset? due=null;
        if(Deadline.SelectedDate is DateTime date){
            var d=date.Date+TimeOnly.ParseExact(Clock.Text,"HH:mm",System.Globalization.CultureInfo.InvariantCulture).ToTimeSpan();
            if(TimeZoneInfo.Local.IsInvalidTime(d)||TimeZoneInfo.Local.IsAmbiguousTime(d)) throw new ArgumentException("时钟切换，请另选时间");
            due=edit?.Due?.LocalDateTime is DateTime old && old.Date==date.Date && old.ToString("HH:mm")==Clock.Text?edit.Due:new DateTimeOffset(d);
        }
        if(Mode.SelectedIndex==1 && (calculated!=Arrival() || ReadHours()!=calculatedHours || due==null))
            throw new ArgumentException("请先计算截止时间，确认后再保存。");
        store.SaveTask(edit?.Id,Subject.Text,ProjectName.Text,due,Master.SelectedIndex>0?roots[Master.SelectedIndex-1].Id:null,Repeat.SelectedIndex,Mode.SelectedIndex==1?calculated:null,Progress.SelectedValue is int code && code!=edit?.Stage?code:null,Delays[Retry.SelectedIndex],Retry.SelectedIndex>=5,Mode.SelectedIndex==1?calculatedHours:null,
            planned:edit==null?ReminderStore.NewTaskStart(PlanDay.SelectedDate,DateTime.Today):PlanDay.SelectedDate,
            updatePlan:edit is {Done:false} && edit.Planned!=PlanDay.SelectedDate);
        Close();
    });
}














