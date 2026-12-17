using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using WorkMemo.Core;

namespace WorkMemo.Desktop;

// 仅由 App 的 --smoke 分支调用，使用独立测试库和透明窗口。
public partial class MainWindow
{
    private static void CheckSizing(string samplePath){
        var path=System.IO.Path.ChangeExtension(samplePath,"json");
        var target=PixelSize.Default;
        if(PixelSize.Read(path)!=target || target.Fit(2560,1600,1).Logical(1)!=new Size(1877,1326) ||
           target.Fit(3840,2160,1.5).Logical(1.5)!=new Size(1877/1.5,884))
            throw new Exception("物理像素与 DPI");
        var small=target.Fit(1366,728,1.5);
        if(small.Width>=1366 || small.Height>=728 || small.Width<1250 || small.Height<650)
            throw new Exception("小屏限制");
        var manual=new PixelSize(1456,912);
        if(!manual.Save(path,WindowState.Normal,true,true))throw new Exception("无法保存正常大小");
        foreach(var state in new[]{WindowState.Maximized,WindowState.Minimized})
            target.Save(path,state,true,true);
        target.Save(path,WindowState.Normal,false,true);
        target.Save(path,WindowState.Normal,true,false);
        if(PixelSize.Read(path)!=manual)throw new Exception("保存大小被覆盖");
        foreach(var bad in new[]{"broken","{}","{\"Width\":-5,\"Height\":999999}"}){
            System.IO.File.WriteAllText(path,bad);
            if(PixelSize.Read(path)!=target)throw new Exception("配置回退");
        }
    }
    internal void FinishSmoke()=>ExitApp();
    [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    static extern bool CreateHardLink(string link,string source,IntPtr security);

    internal void Smoke(string samplePath)
    {
        CheckSizing(samplePath);
        ShowActivated=false;ShowInTaskbar=false;Opacity=0;Show();UpdateLayout();
        var reopen=System.IO.Directory.CreateDirectory(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(samplePath)!,"reopen"));
        placement.CheckShown();
        MainPlacement.VerifyReopen(reopen.FullName);
        Start();
        void VerifyCount(int n){
            if(Page.Text!=$"{(DoneMode.IsChecked==true?"已完成":"未完成")} · {n} 项" || !Tasks.Items.OfType<TaskRow>().Select(r=>r.Number).SequenceEqual(Enumerable.Range(1,n)))
                throw new Exception($"待办计数与序号错误 {n}");
        }
        VerifyCount(0);
        var old=_store.Add("无计划旧事项",null);
        var later=_store.Add("未来计划",null,"",DateTime.Today.AddDays(3));
        var waiting=_store.Add("未排期反馈",null,"示例");
        _store.SetStage(waiting,1);
        var yesterday=_store.Add("昨天的待办",null,"",DateTime.Today.AddDays(-1));
        UpdateRows();VerifyCount(4);
        if(!Tasks.Items.OfType<TaskRow>().Select(r=>r.Id).SequenceEqual(new[]{old,later,waiting,yesterday}))throw new Exception("普通事项按创建顺序");
        _store.Plan(waiting,DateTime.Today.AddDays(-1));
        UpdateRows();VerifyCount(4);
        if(!Tasks.Items.OfType<TaskRow>().Any(r=>r.Id==waiting))throw new Exception("跨日进行中");
        TitleInput.Text="今天新事项";AddTask();VerifyCount(5);
        var added=(TaskRow)Tasks.Items[4];
        if(added.Title!="今天新事项" || added.Item.Planned!=DateTime.Today)throw new Exception("新普通事项应在末尾");
        var now=DateTimeOffset.Now;
        var rush=new[]{2,-1,1,-2}.Select(h=>_store.Add("紧急排序",now.AddHours(h))).ToArray();
        UpdateRows();VerifyCount(9);
        if(!Tasks.Items.OfType<TaskRow>().Take(4).Select(r=>r.Id).SequenceEqual(new[]{rush[3],rush[1],rush[2],rush[0]}))throw new Exception("紧急排序");
        var originalHeight=Tasks.MaxHeight;
        Tasks.MaxHeight=180;UpdateLayout();
        var scroller=FindScroller(Tasks)??throw new Exception("清单滚动条");
        scroller.ScrollToEnd();UpdateLayout();
        var beforeRefresh=scroller.VerticalOffset;
        TitleInput.Text="未保存的内容";
        UpdateRows(true);UpdateLayout();
        if(beforeRefresh<=0 || scroller.VerticalOffset!=beforeRefresh || TitleInput.Text!="未保存的内容")throw new Exception("刷新保留滚动与输入");
        TitleInput.Clear();Tasks.MaxHeight=originalHeight;
        foreach(var id in rush)_store.Delete(id);
        _store.Delete(added.Id);UpdateRows();
        Quick(1);VerifyCount(1);Quick(-1);
        if(Tasks.Items.Count!=4)throw new Exception("全部任务");
        foreach(var id in new[]{old,later,waiting,yesterday})_store.Delete(id);
        ShowTasks(false);VerifyCount(0);
        void EnterNew(string name){
            TitleInput.Text=name;
            var enter=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(TitleInput)!,Environment.TickCount,Key.Enter){RoutedEvent=Keyboard.KeyDownEvent};
            TitleInput.RaiseEvent(enter);
            if(!enter.Handled || TitleInput.Text!="")throw new Exception("回车新增");
            UpdateLayout();
        }
        void CheckTodayPrompt(){
            NewPlan.ApplyTemplate();
            var box=(System.Windows.Controls.Primitives.DatePickerTextBox)NewPlan.Template.FindName("PART_TextBox",NewPlan);
            box.ApplyTemplate();
            var prompt=(TextBlock)box.Template.FindName("Prompt",box);
            if(!prompt.IsVisible || prompt.Text!="今天" || NewPlan.SelectedDate!=null)throw new Exception("新增日期空值应显示今天");
        }
        UpdateLayout();CheckTodayPrompt();
        var systemToday=localToday;
        var simulatedDay=DateTime.Today.AddDays(-1);
        localToday=()=>simulatedDay;
        PickDate(NewPlan,DateTime.Today.AddDays(7));
        TypeDate(NewPlan,"");
        EnterNew("跨日前");
        var priorTask=_store.All().Single();
        if(priorTask.Planned!=simulatedDay)throw new Exception("清空后默认本地日期");
        _store.Delete(priorTask.Id);
        lastDay=simulatedDay;simulatedDay=DateTime.Today;CheckDue();
        EnterNew("虚构任务");
        localToday=systemToday;
        var first=_store.All().Single();
        if(first.Due!=null || first.Planned!=DateTime.Today || first.TodayGroup(DateTime.Today.AddDays(1))!=1 || Tasks.Items.Count!=1)throw new Exception("跨日计划");
        _store.Advance(DateTimeOffset.Now.AddDays(2));
        if(_store.All().Single().IsPopup)throw new Exception("无期限不提醒");
        _store.Assign(first.Id,"项目甲");UpdateRows();
        Tasks.SelectedIndex=0;Stage.SelectedValue=1;Quick(1);
        if(Tasks.Items.Count!=1)throw new Exception("进行中");
        PickDate(NewPlan,DateTime.Today.AddDays(3));
        EnterNew("独立事项");CheckTodayPrompt();
        if(NewPlan.SelectedDate!=null || Tasks.Items.Count!=2 || ((TaskRow)Tasks.Items[1]).Item.Planned!=DateTime.Today.AddDays(3))
            throw new Exception("未来计划仍在全部未完成末尾，新增后重置");
        EnterNew("连续回车");
        var nextTask=((TaskRow)Tasks.Items[2]).Item;
        if(nextTask.Planned!=DateTime.Today || nextTask.Due!=null)throw new Exception("连续新增沿用上次日期");
        if(!((TaskRow)Tasks.Items[2]).Detail.Contains("今天") || ((TaskRow)Tasks.Items[2]).Detail.Contains("计划开始"))
            throw new Exception("今天标签");
        var source=System.IO.Path.ChangeExtension(samplePath,"txt");
        System.IO.File.WriteAllText(source,"fixture");
        var fixture=System.Windows.Media.Imaging.BitmapSource.Create(1,1,96,96,System.Windows.Media.PixelFormats.Bgra32,null,new byte[]{1,2,3,255},4);
        var linkedEntry=_store.SaveProgress(nextTask.Id,null,"删除验证记录",[ProgressMedia.Import(source),ProgressMedia.Screenshot(fixture)]);
        void DeleteFromList(bool confirm){
            var selectedTask=Tasks.Items.OfType<TaskRow>().Single(r=>r.Id==nextTask.Id);
            Tasks.ScrollIntoView(selectedTask);UpdateLayout();
            var check=FindBox(Tasks,selectedTask)??throw new Exception("删除入口");
            var remove=((DockPanel)check.Parent).Children.OfType<Button>().Single(b=>Equals(b.Content,"删除"));
            TestRoute(remove,w=>{
                var body=(StackPanel)w.Content;
                if(!confirm)CaptureDateUI(body,"DeleteTask.png");
                var buttons=body.Children.OfType<StackPanel>().Single();
                buttons.Children.OfType<Button>().Single(b=>Equals(b.Content,confirm?"确认删除":"取消"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return !w.IsVisible;
            });
        }
        DeleteFromList(false);
        if(_store.FilesFor(linkedEntry).Count!=2 || !_store.Report(DateTime.Today).Contains("删除验证记录"))throw new Exception("取消删除");
        DeleteFromList(true);
        if(_store.FilesFor(linkedEntry).Count!=0 || _store.Report(DateTime.Today).Contains("删除验证记录") ||
           _store.TaskEntries(nextTask.Id).Count!=0 || Tasks.Items.Count!=2 || System.IO.File.ReadAllText(source)!="fixture")
            throw new Exception("任务删除范围");
        Scope.SelectedValue=-2;
        if(Tasks.Items.Count!=1)throw new Exception("收集箱");
        var unplanned=(TaskRow)Tasks.Items[0];
        UpdateLayout();
        void EditStart(bool cancel,bool clear){
            Tasks.ScrollIntoView(unplanned);UpdateLayout();
            var box=FindBox(Tasks,unplanned)??throw new Exception("计划入口");
            var button=((DockPanel)box.Parent).Children.OfType<Button>().Single(b=>Equals(b.Tag,"Plan"));
            TestRoute(button,w=>{
                var editor=(Planner)w;
                if(!editor.PlanDay.IsVisible || editor.PlanDay.SelectedDate!=unplanned.Item.Planned)return false;
                if(cancel)CaptureDateUI((FrameworkElement)editor.Content,"PlanStart.png");
                if(clear)editor.ClearPlan.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                else PickDate(editor.PlanDay,DateTime.Today.AddDays(5));
                if(!cancel)editor.SaveTaskButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return editor.IsVisible==cancel;
            });
            unplanned=Tasks.Items.OfType<TaskRow>().Single(r=>r.Id==unplanned.Id);
        }
        _store.Advance(DateTimeOffset.Now.AddDays(9));
        if(_store.All().Any(t=>t.IsPopup || t.Due!=null || t.Priority(DateTimeOffset.Now.AddDays(9))<0))throw new Exception("计划日不应触发到期");
        var initialPlan=unplanned.Item;
        EditStart(true,false);
        if(unplanned.Item!=initialPlan)throw new Exception("取消修改计划");
        EditStart(false,false);
        if(unplanned.Item!=(initialPlan with{Planned=DateTime.Today.AddDays(5)}))throw new Exception("修改计划影响其他设置");
        EditStart(false,true);
        if(unplanned.Item!=(initialPlan with{Planned=null}))throw new Exception("未清除计划");
        Scope.SelectedIndex=0;
        var row=Tasks.Items.OfType<TaskRow>().Single(r=>r.Id==unplanned.Id);
        UpdateLayout();
        static CheckBox? FindBox(DependencyObject root,TaskRow target){
            if(root is CheckBox box && box.DataContext==target)return box;
            for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);i++){
                var child=System.Windows.Media.VisualTreeHelper.GetChild(root,i);
                if(FindBox(child,target) is CheckBox result)return result;
            }
            return null;
        }
        var rendered=FindBox(Tasks,row)??throw new Exception("清单未渲染");
        var peer=new System.Windows.Automation.Peers.CheckBoxAutomationPeer(rendered);
        VerifyCount(2);
        ((System.Windows.Automation.Provider.IToggleProvider)peer).Toggle();
        VerifyCount(1);

        void TryRecord(string label,int offset,string clock){
            TitleInput.Text=label;
            CompletionWindow? dialog=null;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                dialog=OwnedWindows.OfType<CompletionWindow>().Single();
                if(dialog.Heading.Text!="补录已完成事项" || dialog.Day.SelectedDate!=DateTime.Today)throw new Exception("顶部补录日期");
                if(offset==-1)dialog.Yesterday.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(offset==-2)dialog.Earlier.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                dialog.Clock.Text=clock;
                dialog.UpdateLayout();
                if(offset==-1){
                    var body=(FrameworkElement)dialog.Content;
                    var shot=new System.Windows.Media.Imaging.RenderTargetBitmap((int)body.ActualWidth*2,(int)body.ActualHeight*2,192,192,System.Windows.Media.PixelFormats.Pbgra32);
                    shot.Render(body);
                    var pngShot=new System.Windows.Media.Imaging.PngBitmapEncoder();
                    pngShot.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(shot));
                    using var output=System.IO.File.Create(System.IO.Path.Combine(AppContext.BaseDirectory,"Completion.png"));
                    pngShot.Save(output);
                }
                dialog.Confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(dialog.IsVisible)dialog.Close();
            }));
            LogCompleted.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(dialog==null || dialog.SavedId==0 || dialog.SavedDay!=DateTime.Today.AddDays(offset))throw new Exception("补录快捷日期");
        }
        void CustomToday(){
            CustomDays.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            OnDay.SelectedDate=Through.SelectedDate=DateTime.Today;
        }
        NewPlan.SelectedDate=DateTime.Today.AddDays(5);
        TryRecord("直接补录",0,"");UpdateLayout();
        if(NewPlan.SelectedDate!=null || _store.All().Single(t=>t.Title=="直接补录").Planned!=null)throw new Exception("补录混入计划日");
        VerifyCount(2);
        if(!Tasks.Items.OfType<TaskRow>().All(r=>r.Item.CompletionDate==DateTime.Today && r.Item.Due==null))throw new Exception("打勾和直接补录");
        TryRecord("核对控制器测点",-1,"14:30");VerifyCount(1);
        var timedRow=(TaskRow)Tasks.Items[0];
        if(!timedRow.Detail.Contains("14:30") || timedRow.Item.Due!=null)throw new Exception("具体时刻回看");
        TryRecord("整理仪器记录",-2,"");VerifyCount(1);
        var plainRow=(TaskRow)Tasks.Items[0];
        if(plainRow.Detail.Contains(':') || plainRow.Item.Finished!=null)throw new Exception("仅日期不显示时刻");
        OnDay.SelectedDate=DateTime.Today.AddDays(-2);Through.SelectedDate=DateTime.Today.AddDays(-1);
        Query.Text="测点";VerifyCount(1);Query.Clear();VerifyCount(2);
        CustomToday();VerifyCount(2);
        _store.Delete(timedRow.Id);_store.Delete(plainRow.Id);
        using(var fake=new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={samplePath};Pooling=False")){
            fake.Open();
            using var cmd=fake.CreateCommand();
            cmd.CommandText="INSERT INTO work_item(title,project,done,stage,finished) VALUES ('范围甲','',1,3,$a),('范围乙','',1,3,$b),('旧项','范围',1,3,NULL)";
            cmd.Parameters.AddWithValue("$a",new DateTimeOffset(DateTime.Today.AddDays(-2)).ToUnixTimeMilliseconds());
            cmd.Parameters.AddWithValue("$b",new DateTimeOffset(DateTime.Today).ToUnixTimeMilliseconds()-1);
            cmd.ExecuteNonQuery();
        }
        UpdateRows();VerifyCount(2);
        Through.SelectedDate=DateTime.Today.AddDays(-1);VerifyCount(0);
        if(!Empty.Text.Contains("不能晚于"))throw new Exception("日期倒置");
        OnDay.SelectedDate=DateTime.Today.AddDays(-2);VerifyCount(2);
        Query.Text="围乙";VerifyCount(1);
        ClearSearch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        OnDay.SelectedDate=null;VerifyCount(2);
        Through.SelectedDate=null;VerifyCount(5);
        Query.Text="范围";VerifyCount(2);
        Query.Text="旧";VerifyCount(1);
        OnDay.SelectedDate=DateTime.Today.AddDays(-2);VerifyCount(0);
        Query.Clear();VerifyCount(4);
        CustomToday();VerifyCount(2);
        AnyDay.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));VerifyCount(5);
        CustomToday();
        static void TypeDate(DatePicker picker,string text){
            picker.ApplyTemplate();
            var box=(System.Windows.Controls.Primitives.DatePickerTextBox)picker.Template.FindName("PART_TextBox",picker);
            box.Text=text;
            var key=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(box)!,Environment.TickCount,Key.Enter){RoutedEvent=Keyboard.KeyDownEvent};
            box.RaiseEvent(key);
        }
        static void PickDate(DatePicker picker,DateTime date,string? imageName=null){
            picker.ApplyTemplate();
            var popup=(System.Windows.Controls.Primitives.Popup)picker.Template.FindName("PART_Popup",picker);
            var calendar=(System.Windows.Controls.Calendar)popup.Child;
            var button=(Button)picker.Template.FindName("PART_Button",picker);
            calendar.Opacity=0;
            try{
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(!picker.IsDropDownOpen || !popup.IsOpen)throw new Exception("日历按钮未展开");
                calendar.DisplayDate=date;
                calendar.SelectedDate=date;
                calendar.UpdateLayout();
                if(picker.SelectedDate!=date)throw new Exception("日历选日");
            }finally{picker.IsDropDownOpen=false;calendar.Opacity=1;}
            if(imageName!=null){
                calendar.Measure(new Size(480,480));calendar.Arrange(new Rect(calendar.DesiredSize));calendar.UpdateLayout();
                CaptureDateUI(calendar,imageName);
            }
        }
        static void CaptureDateUI(FrameworkElement panel,string name){
            panel.UpdateLayout();
            var shot=new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(panel.ActualWidth*2),(int)Math.Ceiling(panel.ActualHeight*2),192,192,System.Windows.Media.PixelFormats.Pbgra32);
            shot.Render(panel);
            var output=new System.Windows.Media.Imaging.PngBitmapEncoder();
            output.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(shot));
            using var file=System.IO.File.Create(System.IO.Path.Combine(AppContext.BaseDirectory,name));
            output.Save(file);
        }
        UpdateLayout();
        TypeDate(OnDay,DateTime.Today.AddDays(-2).ToString("d",OnDay.Language.GetSpecificCulture()));
        if(OnDay.SelectedDate!=DateTime.Today.AddDays(-2))throw new Exception("键盘录入开始日期");
        VerifyCount(4);
        PickDate(Through,DateTime.Today.AddDays(-1),"Calendar.png");VerifyCount(2);
        TypeDate(OnDay,"");TypeDate(Through,"");VerifyCount(5);
        CustomToday();
        VerifyCount(2);
        void CaptureCompleted(){
            UpdateLayout();
            var pane=(FrameworkElement)Content;
            var img=new System.Windows.Media.Imaging.RenderTargetBitmap((int)pane.ActualWidth,(int)pane.ActualHeight,96,96,System.Windows.Media.PixelFormats.Pbgra32);
            img.Render(pane);
            var output=new System.Windows.Media.Imaging.PngBitmapEncoder();
            output.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(img));
            using var stream=System.IO.File.Create(System.IO.Path.Combine(AppContext.BaseDirectory,"Completed.png"));
            output.Save(stream);
        }
        OnDay.SelectedDate=DateTime.Today.AddDays(-2);Query.Text="范围";CaptureCompleted();
        Query.Clear();CustomToday();
        if(_store.All().Any(i=>i.Done && i.TodayGroup(DateTime.Today.AddDays(1))!=3)) throw new Exception("跨日完成");
        Settings_Click(this,new RoutedEventArgs());UpdateLayout();
        if(!Backups.IsVisible || !CalendarButton.IsVisible)throw new Exception("设置");
        _store.Write(DateTime.Today,"",null,"独立历史示例");
        void TestRoute(Button button,Func<Window,bool> check){
            bool passed=false;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                var modal=OwnedWindows.OfType<Window>().FirstOrDefault(w=>w.IsVisible);
                if(modal==null)return;
                try{passed=check(modal);}finally{if(modal.IsVisible)modal.Close();}
            }));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(!passed)throw new Exception("入口验证 "+button.Content);
        }
        var past=DateTime.Today.AddDays(-4);
        var logged=_store.RecordCompleted("整理复测结论",past);
        var historical=_store.Add("核对试验记录",DateTimeOffset.Now.AddDays(3),"",past);
        using(var db=new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={samplePath};Pooling=False")){
            db.Open();using var cmd=db.CreateCommand();
            cmd.CommandText="UPDATE work_item SET created_day=$day WHERE id=$id";
            cmd.Parameters.AddWithValue("$id",historical);
            cmd.Parameters.AddWithValue("$day",past.AddDays(-1).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture));cmd.ExecuteNonQuery();
        }
        TaskNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));UpdateLayout();
        if(!CalendarButton.IsVisible || Settings.IsVisible || CalendarButton.Parent!=TaskNav.Parent || Report.Parent!=TaskNav.Parent)throw new Exception("日历及工作总结一级导航");
        TestRoute(CalendarButton,w=>{
            var cal=(Planner)w;
            bool Has(ItemsControl list,long id)=>list.Items.OfType<Button>().Any(b=>(long)b.Tag==id);
            if(!cal.CalendarPane.IsVisible || cal.Editor.IsVisible || !Has(cal.Added,logged) || Has(cal.Completed,logged))return false;
            cal.Month.SelectedDate=past.AddDays(-1);
            if(!Has(cal.Added,historical))return false;
            cal.Month.SelectedDate=past;
            if(Has(cal.Added,historical) || Has(cal.Added,logged) || !Has(cal.Completed,logged))return false;
            bool opened=false;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                var detail=cal.OwnedWindows.OfType<Planner>().Single();
                opened=detail.Editor.IsVisible && detail.Subject.Text=="整理复测结论";
                detail.Close();
            }));
            cal.Completed.Items.OfType<Button>().Single(b=>(long)b.Tag==logged).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(!opened)return false;
            cal.Browse.SelectedIndex=1;if(!Has(cal.Added,historical))return false;
            cal.Browse.SelectedIndex=2;cal.Month.SelectedDate=DateTime.Today.AddDays(3);
            if(!Has(cal.Added,historical))return false;
            cal.Browse.SelectedIndex=0;cal.Month.SelectedDate=DateTime.Today;
            cal.UpdateLayout();CaptureDateUI((FrameworkElement)cal.Content,"DayReview.png");
            cal.Month.SelectedDate=past;
            cal.Schedule.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return true;
        });
        if(NewPlan.SelectedDate!=past || !Workspace.IsVisible)throw new Exception("日历预填");
        TitleInput.Text="按日安排";AddTask();
        var plannedTask=Tasks.Items.OfType<TaskRow>().Single(r=>r.Title=="按日安排").Item;
        if(plannedTask.CreatedDay!=DateTime.Today || plannedTask.Planned!=past || plannedTask.Due!=null || NewPlan.SelectedDate!=null)throw new Exception("日期混淆");
        _store.SetStage(plannedTask.Id,1);
        UpdateRows();UpdateLayout();
        var originalTasks=_store.All();
        var actualDay=DateTime.Today.AddDays(-1);
        void FinishFromDetail(bool cancel){
            var targetRow=Tasks.Items.OfType<TaskRow>().Single(r=>r.Id==plannedTask.Id);
            Tasks.ScrollIntoView(targetRow);UpdateLayout();
            var check=FindBox(Tasks,targetRow)??throw new Exception("未渲染原任务");
            var detailButton=((DockPanel)check.Parent).Children.OfType<Button>().Single(b=>Equals(b.Content,"详情"));
            TestRoute(detailButton,w=>{
                var taskDetail=(Planner)w;
                if(!taskDetail.FinishAt.IsVisible || !taskDetail.FinishAt.IsTabStop)return false;
                bool opened=false;
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                    var dialog=taskDetail.OwnedWindows.OfType<CompletionWindow>().Single();
                    opened=dialog.Day.SelectedDate==DateTime.Today && dialog.Subject.Text==plannedTask.Title &&
                        dialog.Heading.Text=="完成当前任务" && dialog.Day.CalendarStyle==dialog.FindResource("PickerCalendar");
                    PickDate(dialog.Day,actualDay,"FinishCalendar.png");
                    TypeDate(dialog.Day,actualDay.AddDays(-1).ToString("d",dialog.Day.Language.GetSpecificCulture()));
                    opened&=dialog.Day.SelectedDate==actualDay.AddDays(-1);
                    TypeDate(dialog.Day,actualDay.ToString("d",dialog.Day.Language.GetSpecificCulture()));
                    dialog.Clock.Text="25:00";
                    dialog.Confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    opened&=dialog.IsVisible && dialog.Error.Text!="";
                    dialog.Clock.Clear();
                    if(cancel){
                        var peerCancel=new System.Windows.Automation.Peers.ButtonAutomationPeer(dialog.Cancel);
                        ((System.Windows.Automation.Provider.IInvokeProvider)peerCancel).Invoke();
                    }else{
                        dialog.Error.Text="";
                        CaptureDateUI((FrameworkElement)dialog.Content,"FinishAt.png");
                        dialog.Confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        opened&=dialog.SavedId==plannedTask.Id;
                        if(dialog.IsVisible)dialog.Close();
                    }
                }));
                taskDetail.FinishAt.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return opened && taskDetail.IsVisible==cancel;
            });
        }
        FinishFromDetail(true);
        if(!_store.All().SequenceEqual(originalTasks))throw new Exception("取消完成改变任务");
        FinishFromDetail(false);
        var datedTask=_store.All().Single(i=>i.Id==plannedTask.Id);
        if(_store.All().Count!=originalTasks.Count || datedTask.CompletedDay!=actualDay || datedTask.Finished!=null ||
           !_store.Report(actualDay).Contains(plannedTask.Title+"  ✓ 已完成"))throw new Exception("指定完成日期及总结");
        TestRoute(CalendarButton,w=>{
            var cal=(Planner)w;
            cal.Month.SelectedDate=actualDay;
            return cal.Completed.Items.OfType<Button>().Any(b=>(long)b.Tag==plannedTask.Id);
        });
        DoneMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        RecentMonth.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Query.Text=plannedTask.Title;UpdateLayout();
        var normalWidth=Width;
        Width=820;UpdateLayout();
        CaptureDateUI((FrameworkElement)Content,"CompletedNarrow.png");
        void ReviseFromRow(DateTime expected,string clock,DateTime revised,string nextClock,bool cancel=false){
            UpdateLayout();
            var target=Tasks.Items.OfType<TaskRow>().Single();
            var check=FindBox(Tasks,target)??throw new Exception("未找到已完成行");
            var actions=((DockPanel)check.Parent).Children.OfType<Button>().Where(b=>b.IsVisible).ToArray();
            var button=actions.Single(b=>Equals(b.Content,"修改完成时间"));
            var details=actions.Single(b=>Equals(b.Content,"详情"));
            if(!button.IsTabStop || !button.Focusable || actions.Any(b=>Equals(b.Content,"恢复为未完成")) ||
                button.TranslatePoint(new Point(),Tasks).X<0 || details.TranslatePoint(new Point(details.ActualWidth,0),Tasks).X>Tasks.ActualWidth)
                throw new Exception("窄窗口完成操作布局");
            TestRoute(button,w=>{
                var dialog=(CompletionWindow)w;
                if(dialog.Day.SelectedDate!=expected || dialog.Clock.Text!=clock || dialog.Title!="修改完成时间")return false;
                if(cancel){
                    dialog.Day.SelectedDate=DateTime.Today.AddDays(1);
                    dialog.Confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if(!dialog.IsVisible || dialog.Error.Text=="")return false;
                }
                PickDate(dialog.Day,revised);
                dialog.Clock.Text=nextClock;
                if(cancel){
                    dialog.Close();
                    return dialog.SavedId==0;
                }
                if(nextClock!="")CaptureDateUI((FrameworkElement)dialog.Content,"ReviseCompletion.png");
                dialog.Confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return dialog.SavedId==target.Id && !dialog.IsVisible;
            });
            // 关闭详情会刷新并重建行容器，因此最后检查详情，避免测试复用旧按钮。
            if(cancel)TestRoute(details,w=>!((Planner)w).FinishAt.IsVisible);
        }
        var olderDay=DateTime.Today.AddDays(-45);
        ReviseFromRow(actualDay,"",olderDay,"14:25",true);
        if(_store.All().Single(i=>i.Id==plannedTask.Id)!=datedTask)throw new Exception("取消修改完成时间");
        ReviseFromRow(actualDay,"",olderDay,"14:25");
        if(Tasks.Items.Count!=0 || !Feedback.Text.Contains(olderDay.ToString("yyyy-MM-dd")) ||
           _store.All().Single(i=>i.Id==plannedTask.Id).CompletedAt!=olderDay.AddHours(14).AddMinutes(25))
            throw new Exception("超出筛选范围后应显示实际归属日");
        TestRoute(CalendarButton,w=>{
            var cal=(Planner)w;
            bool Listed(DateTime day){
                cal.Month.SelectedDate=day;
                return cal.Completed.Items.OfType<Button>().Any(b=>(long)b.Tag==plannedTask.Id);
            }
            return !Listed(actualDay) && Listed(olderDay);
        });
        TestRoute(Report,w=>{
            var summary=(JournalWindow)w;
            summary.Custom.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            bool Included(DateTime day){
                summary.FromDay.SelectedDate=summary.ToDay.SelectedDate=day;
                return summary.Weekly.Text.Contains(plannedTask.Title+"  ✓ 已完成");
            }
            return !Included(actualDay) && Included(olderDay);
        });
        AnyDay.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ReviseFromRow(olderDay,"14:25",actualDay,"");
        if(_store.All().Single(i=>i.Id==plannedTask.Id)!=datedTask)throw new Exception("清除时分应仅保留日期");
        Query.Text="旧项";
        ReviseFromRow(DateTime.Today,"",olderDay,"",true);
        Query.Text=plannedTask.Title;
        RecentMonth.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));UpdateLayout();
        var completedRow=Tasks.Items.OfType<TaskRow>().Single();
        if(completedRow.DayHeading?.Contains(actualDay.ToString("yyyy年M月d日"))!=true)throw new Exception("完成日分组");
        var completedCheck=FindBox(Tasks,completedRow)??throw new Exception("已完成任务未渲染");
        if(completedCheck.IsChecked!=true || !completedCheck.IsTabStop || !completedCheck.Focusable)
            throw new Exception("已完成行复选框不可用");
        ((System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.CheckBoxAutomationPeer(completedCheck)).Toggle();
        Width=normalWidth;UpdateLayout();
        if(OpenMode.IsChecked!=true || Tasks.SelectedItem is not TaskRow restored || restored.Id!=plannedTask.Id ||
           restored.Item.Stage!=1 || restored.Item.CompletionDate!=null || restored.Item.Planned!=past)
            throw new Exception("恢复原任务及进度 "+Feedback.Text);
        DoneMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(Tasks.Items.OfType<TaskRow>().Any(r=>r.Id==plannedTask.Id))throw new Exception("恢复后仍在完成日期列表");
        TestRoute(CalendarButton,w=>!((Planner)w).Completed.Items.OfType<Button>().Any(b=>(long)b.Tag==plannedTask.Id));
        TestRoute(Report,w=>!((JournalWindow)w).Weekly.Text.Contains(plannedTask.Title+"  ✓ 已完成"));
        ShowTasks(false);
        var restoredCheck=FindBox(Tasks,Tasks.Items.OfType<TaskRow>().Single(r=>r.Id==plannedTask.Id));
        if(restoredCheck==null){UpdateLayout();restoredCheck=FindBox(Tasks,Tasks.Items.OfType<TaskRow>().Single(r=>r.Id==plannedTask.Id));}
        if(restoredCheck==null)throw new Exception("恢复后无法重新勾选");
        ((System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.CheckBoxAutomationPeer(restoredCheck)).Toggle();
        if(_store.All().Single(i=>i.Id==plannedTask.Id).Finished==null)throw new Exception("再次完成");
        foreach(var id in new[]{logged,historical,plannedTask.Id})_store.Delete(id);
        Settings_Click(this,new RoutedEventArgs());UpdateLayout();

        TaskNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));UpdateLayout();
        if(!Workspace.IsVisible || Settings.IsVisible)throw new Exception("返回任务");
        Filter.SelectedItem="项目甲";
        if(Tasks.Items.Count!=1)throw new Exception("项目筛选");
        var item=_store.All().Single(i=>i.Stage==1);
        _store.Write(DateTime.Today,"",item.Id,"测试内容");
        var report=new JournalWindow(_store);
        if(!report.Weekly.Text.Contains("独立历史示例"))throw new Exception("保留未关联旧记录");
        if(!report.Weekly.Text.Contains("直接补录"))throw new Exception("周报");
        if(report.RangeFields.Visibility!=Visibility.Collapsed || !report.Weekly.Text.StartsWith("本周总结"))throw new Exception("默认总结");
        report.Month.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(report.RangeFields.Visibility!=Visibility.Collapsed || !report.Weekly.Text.StartsWith("本月总结"))throw new Exception("本月总结");
        report.Custom.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        report.FromDay.SelectedDate=DateTime.Today.AddDays(1);report.ToDay.SelectedDate=DateTime.Today;
        if(report.CopySummary.IsEnabled || report.Weekly.Text!="" || !report.Hint.Text.Contains("不能晚于"))throw new Exception("倒置范围");
        report.FromDay.SelectedDate=DateTime.Today;
        if(!report.CopySummary.IsEnabled || !report.Weekly.Text.StartsWith("自定义总结") || !report.Weekly.Text.Contains("直接补录"))throw new Exception("单日总结");
        report.Close();
        var planner=new Planner(_store,item);
        if(planner.Deadline.SelectedDate!=null || planner.Clock.Visibility!=Visibility.Collapsed ||
            planner.ReminderHint.Visibility!=Visibility.Collapsed || planner.Month.SelectedDate!=null || planner.Alerts.Visibility!=Visibility.Collapsed || planner.More.IsExpanded || planner.CalendarPane.Visibility!=Visibility.Collapsed)
            throw new Exception("无期限详情不展示提醒");
        var snoozed=DateTimeOffset.Now.AddMinutes(10);
        var timed=new Planner(_store,item with{Due=DateTimeOffset.Now,Alert=AlertState.Snoozed,Next=snoozed});
        if(!timed.ReminderHint.Text.Contains(snoozed.ToLocalTime().ToString("HH:mm")) || timed.Clock.Visibility!=Visibility.Visible)
            throw new Exception("稍后提醒时间");
        timed.Subject.Text="正在输入";
        timed.Deadline.SelectedDate=new DateTime(2026,5,8);
        timed.Clock.Text="14:00";
        timed.RefreshCountdown(new DateTimeOffset(new DateTime(2026,5,8,11,45,0)));
        if(timed.Subject.Text!="正在输入" || timed.Clock.Text!="14:00")throw new Exception("详情输入被覆盖");
        if(!timed.Countdown.Text.StartsWith("快超期 · 还剩 2 小时 15 分"))throw new Exception("详情余时");
        timed.Deadline.SelectedDate=null;
        if(timed.Countdown.Visibility!=Visibility.Collapsed)throw new Exception("无截止隐藏余时");
        if(timed.ReminderHint.Visibility!=Visibility.Collapsed)throw new Exception("清空日期隐藏提醒");
        timed.Close();
        var popup=new ReminderWindow(()=>{},()=>{});
        popup.Update([item]);
        foreach(Window w in new Window[]{planner,popup}){
            w.ShowActivated=false;w.ShowInTaskbar=false;w.Opacity=0;w.Show();w.UpdateLayout();
        }
        if(!report.Weekly.Text.Contains("测试内容") || planner.Subject.Text!=item.Title || popup.IsActive || Math.Abs(popup.Top-SystemParameters.WorkArea.Top-24)>2)
            throw new Exception("窗口内容或位置");
        static string NotesText(Planner owner)=>string.Join("\n\n",owner.NoteRows.Children.OfType<DockPanel>().Select(r=>r.Children.OfType<TextBox>().Single().Text));
        void EditFromDetail(Planner owner,int index,string content,bool cancel=false){
            var row=(DockPanel)owner.NoteRows.Children.OfType<DockPanel>().ElementAt(index);
            var prior=row.Children.OfType<TextBox>().Single().Text;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                var modal=owner.OwnedWindows.OfType<ProgressNote>().Single();
                if(modal.FindName("Day")!=null || modal.Note.Text!=prior)throw new Exception("编辑进展应仅有原文");
                modal.Note.Text=content;
                if(!cancel)modal.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(modal.IsVisible)modal.Close();
            }));
            row.Children.OfType<Button>().Single(b=>Equals(b.Content,"编辑")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        void WriteFromDetail(Planner owner,string note){
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                var modal=owner.OwnedWindows.OfType<ProgressNote>().Single();
                if(modal.FindName("Day")!=null || modal.Note.Text!="")throw new Exception("进展应直接输入正文");
                modal.Note.Text=note;
                modal.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(modal.IsVisible)modal.Close();
            }));
            owner.AddNote.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(!NotesText(owner).Contains(note))throw new Exception("详情保存进展");
        }
        if(!NotesText(planner).Contains("测试内容"))throw new Exception("旧关联记录");
        _store.Write(DateTime.Today.AddDays(-1),"",item.Id,"已核对测点位置。");
        const string body="  完成首轮测量，等待复核。\r\n    已整理结果";
        WriteFromDetail(planner,body);
        var timeline=_store.TaskEntries(item.Id);
        if(timeline.Count!=3 || timeline[0].Day!=DateTime.Today || timeline[0].Note!=body || NotesText(planner).Replace("\r","")!=string.Join("\n\n",timeline.AsEnumerable().Reverse().Select(t=>t.Note)).Replace("\r","") || timeline[2].Day!=DateTime.Today.AddDays(-1))
            throw new Exception("进展关联与排序");
        const string revision="12月1日 我自己写的日期\r\n  修改后正文";
        EditFromDetail(planner,0,"取消的内容",true);
        if(!_store.TaskEntries(item.Id).SequenceEqual(timeline))throw new Exception("取消进展编辑");
        EditFromDetail(planner,0,revision);
        var revised=_store.TaskEntries(item.Id);
        if(revised.Count!=3 || revised[2]!=(timeline[2] with{Note=revision}) || !NotesText(planner).StartsWith(revision) ||
            _store.Report(timeline[2].Day).Split("修改后正文").Length!=2)throw new Exception("编辑保留日期和周报归属");
        void CheckGroups(string firstToday){
            var headers=planner.NoteRows.Children.OfType<TextBlock>().Select(x=>x.Text);
            if(!headers.SequenceEqual(new[]{DateTime.Today.AddDays(-1),DateTime.Today}.Select(x=>x.ToString("yyyy年M月d日"))) ||
               NotesText(planner)!=string.Join("\n\n",new[]{revision,firstToday,body}))
                throw new Exception("同日仅一个标题，正文按日期和原顺序追加");
        }
        CheckGroups("测试内容");
        EditFromDetail(planner,1,"核对控制器测点位置。");
        CheckGroups("核对控制器测点位置。");
        if(!_store.TaskEntries(item.Id).Select(n=>n.Id).SequenceEqual(timeline.Select(n=>n.Id)))throw new Exception("修改后进展顺序");
        EditFromDetail(planner,0,"已整理测量清单。");
        var doneItem=_store.All().First(i=>i.Done && i.CompletedAt!=null);
        var doneDetail=new Planner(_store,doneItem){ShowActivated=false,Opacity=0,ShowInTaskbar=false};
        doneDetail.Show();WriteFromDetail(doneDetail,"初稿");EditFromDetail(doneDetail,0,"归档记录已核验。");doneDetail.Close();
        var again=new Planner(_store,doneItem);
        if(NotesText(again)!="归档记录已核验。" || NotesText(again).Contains("测点位置") ||
           _store.All().Single(i=>i.Id==doneItem.Id)!=doneItem)throw new Exception("已完成任务回看或状态变化");
        again.Close();
        void CheckFiles(){
            var sandbox=System.IO.Path.GetDirectoryName(samplePath)!;
            var path=System.IO.Path.Combine(sandbox,"media.db");
            var store=new ReminderStore(path);
            var task=store.Add("核对控制器复测结果",null);
            store.Complete(task);
            var detail=new Planner(store,store.All().Single()){Opacity=0,ShowActivated=false,ShowInTaskbar=false};
            detail.Show();
            var image=new System.Windows.Media.Imaging.RenderTargetBitmap(320,160,96,96,System.Windows.Media.PixelFormats.Pbgra32);
            var visual=new System.Windows.Media.DrawingVisual();
            using(var drawing=visual.RenderOpen()){
                drawing.DrawRectangle(System.Windows.Media.Brushes.AliceBlue,null,new Rect(0,0,320,160));
                var pen=new System.Windows.Media.Pen(System.Windows.Media.Brushes.RoyalBlue,3);
                for(int x=1;x<320;x++)drawing.DrawLine(pen,new Point(x-1,80+35*Math.Sin((x-1)/16d)),new Point(x,80+35*Math.Sin(x/16d)));
            }
            image.Render(visual);
            var snap=ProgressMedia.Screenshot(image);
            var png=System.IO.Path.Combine(sandbox,"曲线.png");
            var text=System.IO.Path.Combine(sandbox,"复测结果.txt");
            System.IO.File.WriteAllBytes(png,snap.Content!);
            System.IO.File.WriteAllText(text,"虚构复测结果");
            var archived=new NoteFile(0,"旧记录.txt",System.IO.File.ReadAllBytes(text).Length,null,System.IO.File.ReadAllBytes(text));
            void Add(bool cancel){
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                    var modal=detail.OwnedWindows.OfType<ProgressNote>().Single();
                    if(cancel)CaptureDateUI((FrameworkElement)modal.Content,"NewProgress.png");
                    modal.SmokeImage=image;
                    modal.SmokePicker=pictures=>[pictures?png:text];
                    foreach(var button in new[]{modal.PasteButton,modal.PictureButton,modal.FileButton})
                        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    modal.AddFiles([archived]);
                    if(cancel){
                        modal.Width=modal.MinWidth;modal.Height=modal.MinHeight;
                        modal.UpdateLayout();
                        if(modal.Note.ActualHeight<32 || !modal.SaveButton.IsVisible)throw new Exception("小窗口进展布局");
                    }
                    if(!cancel)modal.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if(modal.IsVisible)modal.Close();
                }));
                detail.AddNote.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            Add(true);
            if(store.TaskEntries(task).Count!=0)throw new Exception("附件取消");
            Add(false);
            var entry=store.TaskEntries(task).Single();
            if(entry.Note!="" || store.FilesFor(entry.Id).Count!=4)throw new Exception("仅附件进展");
            detail.Close();
            var fileIds=store.FilesFor(entry.Id).Select(f=>f.Id).ToArray();
            store.Reopen(task);
            store.CompleteAt(task,DateTime.Today.AddDays(-1),new TimeOnly(12,30));
            store.ReviseCompletion(task,DateTime.Today.AddDays(-3));
            if(store.TaskEntries(task).Single()!=entry || !store.FilesFor(entry.Id).Select(f=>f.Id).SequenceEqual(fileIds) ||
                !store.FileContent(fileIds[0]).SequenceEqual(snap.Content!) || store.All().Single().Id!=task)
                throw new Exception("指定完成应保留截图、原路径及旧附件");
            store.Backup();
            using(var backup=new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={store.Backups().First()};Mode=ReadOnly;Pooling=False")){
                backup.Open();
                using var sql=backup.CreateCommand();
                sql.CommandText="SELECT count(*) FROM note_file WHERE original_path IS NOT NULL AND content=X'00' AND thumb IS NULL";
                if((long)sql.ExecuteScalar()! !=2)throw new Exception("备份应仅保存链接元数据");
            }
            store.SaveProgress(task,entry.Id,"临时修改",[]);
            store.Restore(store.Backups().First());
            store=new ReminderStore(path);
            var reopened=new Planner(store,store.All().Single()){Opacity=0,ShowActivated=false,ShowInTaskbar=false};
            reopened.Show();reopened.UpdateLayout();
            var tiles=reopened.NoteRows.Children.OfType<WrapPanel>().Single();
            if(tiles.Children.Count!=4)throw new Exception("重启后附件");
            CaptureDateUI((FrameworkElement)reopened.Content,"ProgressFiles.png");
            var files=store.FilesFor(entry.Id);
            if(files[0].Thumbnail==null || files[1].OriginalPath!=png || files[2].OriginalPath!=text || files[1].Thumbnail!=null)
                throw new Exception("备份恢复路径与缩略图");
            string? launched=null,error=null;
            ProgressMedia.SmokeLaunch=info=>{
                if(!info.UseShellExecute || info.Verb!="open" || info.Arguments!="")throw new Exception("打开方式");
                launched=info.FileName;
            };
            ProgressMedia.SmokeError=message=>error=message;
            void ClickLink(int index,string? expected,string? failure=null){
                launched=error=null;
                ((Button)tiles.Children[index]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(launched!=expected || (failure==null?error!=null:error?.Contains(failure)!=true))
                    throw new Exception($"原件检查 {index} {launched} {error}");
            }
            try{
                ClickLink(1,png);ClickLink(2,text);
                foreach(var invalid in new[]{@"\\invalid\share\file.txt",text+":stream.txt",text+".lnk",text+".cmd",text+".exe"}){
                    try{ProgressMedia.Import(invalid);throw new Exception("应拒绝非法路径");}
                    catch(Exception ex) when(ex is ArgumentException or System.IO.IOException){}
                }
                if(!CreateHardLink(text+".alias.txt",text,IntPtr.Zero))throw new Exception("硬链接测试准备失败");
                ClickLink(2,null,"硬链接");
                System.IO.File.Delete(text+".alias.txt");
                System.IO.File.Move(text,text+".moved");
                ClickLink(2,null,"路径不存在");
                System.IO.File.WriteAllText(text,"MZ fake");
                ClickLink(2,null,"不支持");
                System.IO.File.Delete(png);
                ClickLink(1,null,"路径不存在");
            }finally{ProgressMedia.SmokeLaunch=null;ProgressMedia.SmokeError=null;}
            foreach(var index in new[]{0,3}){
                bool seen=false;
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                    var view=reopened.OwnedWindows.OfType<Window>().Single();
                    var panel=(DockPanel)view.Content;
                    seen=index==3?panel.Children.OfType<TextBox>().Single().Text=="虚构复测结果":
                        panel.Children.OfType<ScrollViewer>().Single().Content is Image {Source:not null};
                    view.Close();
                }));
                ((Button)tiles.Children[index]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(!seen)throw new Exception("脱离原路径预览");
            }
            void RemoveFile(bool cancel){
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                    var modal=reopened.OwnedWindows.OfType<ProgressNote>().Single();
                    CaptureDateUI((FrameworkElement)modal.Content,"EditProgress.png");
                    var row=(StackPanel)modal.Tiles.Children[2];
                    ((Button)row.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    modal.Note.Text="归档完成";
                    if(!cancel)modal.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if(modal.IsVisible)modal.Close();
                }));
                ((DockPanel)reopened.NoteRows.Children[1]).Children.OfType<Button>().Single(b=>Equals(b.Content,"编辑")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            RemoveFile(true);
            if(store.FilesFor(entry.Id).Count!=4 || store.TaskEntries(task).Single()!=entry)throw new Exception("取消移除");
            RemoveFile(false);
            if(store.FilesFor(entry.Id).Count!=3 || store.TaskEntries(task).Single()!=(entry with{Note="归档完成"}))throw new Exception("移除单个附件");
            System.IO.File.WriteAllBytes(png,snap.Content!);
            EditFromDetail(reopened,0,"");
            if(store.TaskEntries(task).Single().Note!="" || store.FilesFor(entry.Id).Count!=3)throw new Exception("清空文字保留附件");
            EditFromDetail(reopened,0,"归档完成");
            WriteFromDetail(reopened,"同一任务保留这条");
            string SummaryText(){
                var summary=new JournalWindow(store){ShowActivated=false,ShowInTaskbar=false,Opacity=0};
                summary.Show();
                var value=summary.Weekly.Text;
                summary.Close();
                return value;
            }
            void DeleteRow(bool confirm){
                var row=reopened.NoteRows.Children.OfType<DockPanel>().First();
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                    var dialog=reopened.OwnedWindows.OfType<Window>().Single();
                    var buttons=((StackPanel)dialog.Content).Children.OfType<StackPanel>().Single();
                    buttons.Children.OfType<Button>().Single(b=>Equals(b.Content,confirm?"确认删除":"取消"))
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }));
                row.Children.OfType<Button>().Single(b=>Equals(b.Content,"删除")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            var before=SummaryText();
            DeleteRow(false);
            if(!before.Contains("归档完成") || SummaryText()!=before || store.FilesFor(entry.Id).Count!=3 ||
                !NotesText(reopened).Contains("归档完成"))throw new Exception("取消删除进展");
            DeleteRow(true);
            var after=SummaryText();
            if(after.Contains("归档完成") || !after.Contains("同一任务保留这条") || NotesText(reopened)!="同一任务保留这条" ||
                store.FilesFor(entry.Id).Count!=0 || !store.All().Single().Done ||
                !System.IO.File.ReadAllBytes(png).SequenceEqual(snap.Content!))throw new Exception("删除进展及关联附件");
            EditFromDetail(reopened,0,"  ");
            if(NotesText(reopened)!="同一任务保留这条")throw new Exception("空白编辑不应删除");
            DeleteRow(true);
            if(reopened.NotesHistory.Visibility!=Visibility.Collapsed || store.TaskEntries(task).Count!=0)throw new Exception("删除最后一条");
            reopened.Close();
        }
        CheckFiles();
        var staged=_store.Add("自测未来计划",DateTimeOffset.Now.AddDays(16),"",DateTime.Today.AddDays(14));
        var plainPending=_store.Add("自测未排期",null);
        var weekly=_store.Report(DateTime.Today);
        foreach(var note in new[]{"完成首轮测量，等待复核。","归档记录已核验。","独立历史示例"})
            if(weekly.Split(note).Length!=2)throw new Exception("周报记录缺失或重复");
        TestRoute(Report,w=>{
            if(w is not JournalWindow j || j.Weekly.Text!=weekly)return false;
            string? copy=null;
            j.WriteClipboard=value=>copy=value;
            bool MatchesPreview(){
                copy=null;
                j.CopySummary.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(copy!=j.Weekly.Text || copy==null || copy.Contains('•'))return false;
                var sections=copy.Split("当前待办（未完成）");
                return sections.Length==2 && sections[0].Contains(Environment.NewLine+"    1. ") &&
                    sections[0].Contains(Environment.NewLine+"        -   完成首轮测量，等待复核。"+Environment.NewLine+"              已整理结果") &&
                    sections[1].StartsWith(Environment.NewLine+"    1. [项目甲] 虚构任务  ·  进行中") &&
                    sections[1].Contains("2. 自测未来计划  ·  待开始 · 计划开始") &&
                    sections[1].Contains("3. 自测未排期  ·  待开始") &&
                    sections[1].Contains(" · 截止 ") && sections[1].Split("自测未来计划").Length==2 &&
                    !sections[1].Contains("完成首轮测量");
            }
            if(!MatchesPreview())return false;
            j.Month.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(!MatchesPreview())return false;
            j.Custom.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            j.FromDay.SelectedDate=DateTime.Today.AddDays(-1);
            j.ToDay.SelectedDate=DateTime.Today;
            if(!MatchesPreview())return false;
            j.UpdateLayout();CaptureDateUI((FrameworkElement)j.Content,"Summary.png");
            j.Weekly.ScrollToEnd();j.UpdateLayout();
            CaptureDateUI((FrameworkElement)j.Content,"SummaryPending.png");
            return j.RangeFields.IsVisible && copy==j.Weekly.Text && !copy.Contains("未分项目") && copy.Contains("[项目甲]") && copy.Contains("独立历史示例") &&
                copy.Split(DateTime.Today.ToString("yyyy年M月d日")).Length==2;
        });
        _store.Delete(staged);_store.Delete(plainPending);
        var friday=new DateTime(2026,5,8,14,0,0);
        var received=new DateTimeOffset(friday);
        var end=WorkItem.CountWeekdays(received,48);
        if(end.LocalDateTime!=friday.AddDays(4) ||
           WorkItem.CountWeekdays(received.AddDays(1),48).LocalDateTime!=new DateTime(2026,5,13) ||
           WorkItem.CountWeekdays(received.AddDays(-2),48)!=received)throw new Exception("周末计算");
        var urgent=first with{Due=end,Received=received};
        var manual=urgent with{Received=null};
        if(manual.DeadlineText(end)!="已到截止时间" || manual.DeadlineText(end.AddMinutes(35))!="已超期 · 超了 35 分钟" ||
            manual.DeadlineText(end.AddHours(-25))!="还剩 25 小时" || manual.DeadlineText(end.AddSeconds(-1))!="快超期 · 还剩不足 1 分钟" ||
            (manual with{Done=true}).DeadlineText(end)!="" || (manual with{Due=null}).DeadlineText(end)!="")
            throw new Exception("倒计时边界");
        if(urgent.Priority(end)!=-2 || urgent.Priority(end.AddDays(-1))!=-1 ||
           urgent.Priority(end.AddDays(-1).AddSeconds(-1))<0 || (urgent with{Done=true}).Priority(end)<0)
            throw new Exception("风险分组");
        PickDate(planner.Deadline,DateTime.Today.AddDays(3));
        if(!planner.Alerts.IsVisible)throw new Exception("选择截止日期");
        planner.Subject.Text="核对控制器测点记录";
        CaptureDateUI((FrameworkElement)planner.Content,"DetailDate.png");
        planner.Height=755;planner.UpdateLayout();
        CaptureDateUI((FrameworkElement)planner.Content,"TaskNotes.png");
        TypeDate(planner.Deadline,"");
        if(planner.Deadline.SelectedDate!=null || planner.Alerts.IsVisible)throw new Exception("清空截止日期");
        planner.Mode.SelectedIndex=1;planner.UpdateLayout();
        TypeDate(planner.Arrived,DateTime.Today.AddDays(-1).ToString("d",planner.Arrived.Language.GetSpecificCulture()));
        if(planner.Arrived.SelectedDate!=DateTime.Today.AddDays(-1))throw new Exception("收到日期输入");
        planner.Subject.Text="变更后";
        planner.Mode.SelectedIndex=1;planner.Arrived.SelectedDate=friday.Date;planner.ArrivalTime.Text="14:00";
        planner.Calculate(planner,new RoutedEventArgs());
        if(planner.Deadline.SelectedDate!=end.LocalDateTime.Date || planner.Clock.Text!="14:00")throw new Exception("截止预览");
        foreach(var pair in new[]{("24",3),("72",5),("24.5",3)}){
            planner.Hours.Text=pair.Item1;planner.Calculate(planner,new RoutedEventArgs());
            if(planner.Deadline.SelectedDate!=friday.Date.AddDays(pair.Item2) || planner.Clock.Text!=(pair.Item1=="24.5"?"14:30":"14:00"))throw new Exception("自定义周末截止");
        }
        planner.Hours.Text="0";planner.Calculate(planner,new RoutedEventArgs());
        if(!planner.Message.Text.Contains("大于"))throw new Exception("非正时长");
        planner.Hours.Text="72";planner.Calculate(planner,new RoutedEventArgs());
        if(planner.Alerts.Visibility!=Visibility.Visible || planner.Retry.SelectedIndex!=0)throw new Exception("默认提醒配置");
        planner.Retry.SelectedIndex=5;
        if(!planner.ReminderHint.Text.Contains("下次等 10 分钟"))throw new Exception("持续提醒说明");
        planner.Retry.SelectedIndex=1;
        planner.Repeat.SelectedIndex=1;
        planner.Save(planner,new RoutedEventArgs());
        if(_store.All().Single(i=>i.Id==item.Id).RetryMinutes!=10)throw new Exception("详情保存延时");
        var looping=new Planner(_store,_store.All().Single(i=>i.Id==item.Id));
        if(looping.Hours.Text!="72" || looping.Deadline.SelectedDate!=friday.Date.AddDays(5))throw new Exception("自定义时长重开");
        looping.Hours.Clear();looping.Calculate(looping,new RoutedEventArgs());
        looping.Retry.SelectedIndex=6;looping.Save(looping,new RoutedEventArgs());
        var reopened=new Planner(_store,_store.All().Single(i=>i.Id==item.Id));
        if(reopened.Retry.SelectedIndex!=6 || !reopened.ReminderHint.Text.Contains("下次等 20 分钟"))throw new Exception("持续提醒重开设置");
        reopened.Retry.SelectedIndex=1;reopened.Save(reopened,new RoutedEventArgs());
        if(_store.All().Single(i=>i.Id==item.Id).Cycle!=1)throw new Exception("编辑重复周期");
        ShowTasks(false);HasDue.IsChecked=true;
        if(Tasks.Items.Count!=1 || _store.All().Single(i=>i.Id==item.Id).Received!=received)throw new Exception("到期跟踪");
        popup.Close();
        foreach(var sample in _store.All())_store.Delete(sample.Id);
        _store.Add("补齐风机缺相保护复测记录",DateTimeOffset.Now.AddHours(-2),"风机测试");
        var near=_store.Add("提交风机纹波测试报告",DateTimeOffset.Now.AddHours(6),"风机测试");
        _store.SetStage(near,1);
        _store.SetStage(_store.Add("跟进项目组的软件整改反馈",null,"软件整改",DateTime.Today),1);
        _store.Add("核对控制器 3.3 V 测点",null,"控制器",DateTime.Today);
        _store.Add("验证 LCR 仪器读取",null,"仪器验证",DateTime.Today.AddDays(-1));
        _store.Add("整理示波器截图",null,"",null,true);
        _store.Add("核对原理图版本",null,"",null,true);
        _store.Add("安排下周的仪器校准",DateTimeOffset.Now.AddDays(5));
        ShowTasks(false);Width=1080;Height=810;UpdateRows();UpdateLayout();
        VerifyCount(6);
        Working.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));VerifyCount(2);
        Scope.SelectedValue=-4;VerifyCount(1);
        if(!Tasks.Items.OfType<TaskRow>().Any(r=>r.Id==near && r.Risk.Contains("快超期") && r.Detail.Contains("进行中")))throw new Exception("进度与风险并列");
        Scope.SelectedIndex=0;
        Tasks.SelectedItem=Tasks.Items.OfType<TaskRow>().Single(r=>r.Id==near);
        UpdateLayout();
        if(Stage.Items.Count!=2 || Stage.SelectedValue is not 1 || !Stage.Focusable || !Stage.IsTabStop)throw new Exception("默认进度与焦点");
        var inputSource=PresentationSource.FromVisual(Scope)!;
        void Arrow(Key key){
            var args=new KeyEventArgs(Keyboard.PrimaryDevice,inputSource,Environment.TickCount,key){RoutedEvent=Keyboard.KeyDownEvent};
            Scope.RaiseEvent(args);
        }
        Arrow(Key.Down);
        if(Scope.SelectedValue is not -4)throw new Exception("向下选择快超期");
        Arrow(Key.Up);
        if(Scope.SelectedValue is not -1)throw new Exception("向上返回全部未完成");
        Tasks.SelectedItem=Tasks.Items.OfType<TaskRow>().Single(r=>r.Id==near);UpdateLayout();
        var visible=Tasks.Items.OfType<TaskRow>().ToArray();
        UpdateRows(true);
        if(Tasks.SelectedItem!=visible.Single(t=>t.Id==near))throw new Exception("刷新保留选中");
        if(Tasks.Items.Groups!=null || !visible.Select(t=>t.Item.Priority(DateTimeOffset.Now)).SequenceEqual(new[]{-2,-1,0,0,1,3}) ||
            !visible[0].Risk.StartsWith("已超期 · 超了") || !visible[1].Risk.StartsWith("快超期 · 还剩") || visible[2].Item.Due!=null ||
            visible[5].Item.Due==null)throw new Exception("清单顺序");
        HasDue.IsChecked=true;VerifyCount(3);
        HasDue.IsChecked=false;VerifyCount(6);
        ShowTasks(true);VerifyCount(2);
        ShowTasks(false);VerifyCount(6);Tasks.SelectedItem=Tasks.Items.OfType<TaskRow>().Single(r=>r.Id==near);UpdateLayout();
        var root=(FrameworkElement)Content;
        var image=new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth*2,(int)root.ActualHeight*2,192,192,System.Windows.Media.PixelFormats.Pbgra32);
        image.Render(root);
        var png=new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
        using var file=System.IO.File.Create(System.IO.Path.Combine(AppContext.BaseDirectory,"WorkMemo-Preview.png"));
        png.Save(file);
        _store.NameState(null,"等待复核");
        var custom=_store.States().Single(s=>s.Name=="等待复核").Id;
        _store.SetStage(near,custom);_store.EnableState(custom,false);LoadStates();Scope.SelectedValue=custom;VerifyCount(1);
        Tasks.SelectedIndex=0;
        if(Stage.SelectedValue is not int code || code!=custom || !((ProgressState)Stage.SelectedItem).ToString().Contains("停用"))throw new Exception("旧进度显示");
        _store.EnableState(custom,true);LoadStates();UpdateRows();
        var manager=new StateManager(_store){Opacity=0,ShowActivated=false,ShowInTaskbar=false};
        manager.Show();manager.UpdateLayout();
        if(manager.Rows.Items.Count!=4 || manager.Input.Text!="进行中")throw new Exception("进度设置");
        var panel=(FrameworkElement)manager.Content;
        var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap((int)panel.ActualWidth*2,(int)panel.ActualHeight*2,192,192,System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(panel);
        var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using(var dest=System.IO.File.Create(System.IO.Path.Combine(AppContext.BaseDirectory,"Progress.png")))encoder.Save(dest);
        manager.Close();
        _store.Delete(visible[0].Id);UpdateRows();VerifyCount(5);
        _store.Add("补齐风机缺相保护复测记录",visible[0].Item.Due,"风机测试");
        CheckCompletionRanges(samplePath);
    }
    private void CheckCompletionRanges(string samplePath){
        var monday=new DateTime(2024,12,30);
        var sunday=new DateTime(2025,1,5);
        if(Bounds(CompletionRange.Week,monday)!=(monday,sunday) ||
           Bounds(CompletionRange.Week,sunday)!=(monday,sunday) ||
           Bounds(CompletionRange.Month,new DateTime(2024,3,31)).Start!=new DateTime(2024,2,29) ||
           Bounds(CompletionRange.Month,new DateTime(2023,3,31)).Start!=new DateTime(2023,2,28) ||
           Bounds(CompletionRange.Month,new DateTime(2024,2,29)).Start!=new DateTime(2024,1,29))
            throw new Exception("跨年周或滚动月边界");
        var today=DateTime.Today;
        var (start,end)=ReminderStore.Period(today);
        using(var db=new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={samplePath};Pooling=False")){
            db.Open();
            using var sql=db.CreateCommand();
            sql.CommandText="""
                WITH RECURSIVE n(i) AS (SELECT 0 UNION ALL SELECT i+1 FROM n WHERE i<2999)
                INSERT INTO work_item(title,project,done,stage,completed_day)
                SELECT '滚动验证'||i,'',1,3,date($today,'-'||(i/3)||' days') FROM n;
                INSERT INTO work_item(title,project,done,stage,completed_day) VALUES
                  ('周边界前','',1,3,date($start,'-1 day')),('周边界一','',1,3,$start),
                  ('周边界日','',1,3,$end),('周边界后','',1,3,date($end,'+1 day'));
                """;
            sql.Parameters.AddWithValue("$today",today.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture));
            sql.Parameters.AddWithValue("$start",start.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture));
            sql.Parameters.AddWithValue("$end",end.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture));
            sql.ExecuteNonQuery();
        }
        void Click(Button button){
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UpdateLayout();
            Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(UpdateLayout));
        }
        TaskRow[] Rows()=>Tasks.Items.OfType<TaskRow>().ToArray();
        DoneMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Query.Text="周边界";UpdateLayout();
        if(DateFields.IsVisible || !Rows().Select(r=>r.Item.CompletionDate).SequenceEqual(new DateTime?[]{end,start}) ||
            Rows().Any(r=>r.WeekHeading!=null || r.DayHeading==null))throw new Exception("默认本周与名称过滤");
        Query.Text="滚动验证";Click(RecentMonth);
        var days=(today-today.AddMonths(-1)).Days+1;
        var monthRows=Rows();
        if(monthRows.Length!=days*3 || monthRows.Last().Item.CompletionDate!=today.AddMonths(-1) ||
            monthRows.Count(r=>r.DayHeading?.Contains("3 项")==true)!=days ||
            monthRows.Count(r=>r.WeekHeading!=null)!=monthRows.Select(r=>ReminderStore.Period(r.Item.CompletionDate!.Value).Start).Distinct().Count())
            throw new Exception("近一个月分组或范围");
        Click(CustomDays);
        if(!DateFields.IsVisible || Rows().Length!=3)throw new Exception("自定义同日");
        Through.SelectedDate=today.AddDays(-1);
        if(Rows().Length!=0 || !Empty.Text.Contains("不能晚于"))throw new Exception("逆序日期");
        Click(AnyDay);
        if(DateFields.IsVisible || Rows().Length!=3000 || Query.Text!="滚动验证")throw new Exception("全部与搜索");
        var scroll=FindScroller(Tasks)??throw new Exception("没有滚动控件");
        scroll.ScrollToBottom();UpdateLayout();Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(UpdateLayout));
        if(scroll.VerticalOffset<=0 || Tasks.ItemContainerGenerator.ContainerFromIndex(2999)==null ||
           Tasks.ItemContainerGenerator.ContainerFromIndex(1500)!=null)throw new Exception("滚动到底或行虚拟化失败");
        Click(ThisWeek);
        if(scroll.VerticalOffset!=0 || Rows().Length!=3*((today-start).Days+1))throw new Exception($"切换本周 offset={scroll.VerticalOffset}, rows={Rows().Length}, expected={3*((today-start).Days+1)}");
        Query.Clear();Click(RecentMonth);
        var pane=(FrameworkElement)Content;
        var capture=new System.Windows.Media.Imaging.RenderTargetBitmap((int)pane.ActualWidth,(int)pane.ActualHeight,96,96,System.Windows.Media.PixelFormats.Pbgra32);
        capture.Render(pane);
        var capturePng=new System.Windows.Media.Imaging.PngBitmapEncoder();
        capturePng.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(capture));
        using var output=System.IO.File.Create(System.IO.Path.Combine(AppContext.BaseDirectory,"CompletedMonth.png"));
        capturePng.Save(output);
    }
}
