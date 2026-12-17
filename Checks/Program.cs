using Microsoft.Data.Sqlite;
using WorkMemo.Core;

var root = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,Guid.NewGuid().ToString()));
try
{
    var path = Path.Combine(root.FullName, "workmemo.db");
    // A v0.1 database with an already shown reminder must retain both the task and its status.
    using (var db = new SqliteConnection($"Data Source={path};Pooling=False"))
    {
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE work_item (id INTEGER PRIMARY KEY AUTOINCREMENT, title TEXT NOT NULL,
                due_ms INTEGER, done INTEGER NOT NULL DEFAULT 0, presented INTEGER NOT NULL DEFAULT 0);
            INSERT INTO work_item(title, due_ms, presented) VALUES ('旧版已提醒', 1, 1);
            """;
        cmd.ExecuteNonQuery();
    }
    var previous=Path.Combine(root.FullName,"previous.db");
    using(var old=new SqliteConnection($"Data Source={previous};Pooling=False")){
        old.Open();
        using var setup=old.CreateCommand();
        setup.CommandText="""
            CREATE TABLE work_item(id INTEGER PRIMARY KEY AUTOINCREMENT,title TEXT NOT NULL,due_ms INTEGER,done INTEGER NOT NULL DEFAULT 0,presented INTEGER NOT NULL DEFAULT 0,alert INTEGER NOT NULL DEFAULT 0,next_ms INTEGER);
            INSERT INTO work_item(title,done,alert,next_ms) VALUES('完成旧项',1,5,NULL),('稍后处理',0,6,1234);
            """;
        setup.ExecuteNonQuery();
    }
    var migrated=new ReminderStore(previous);
    Need(migrated.All().All(i=>i.CreatedDay==null),"迁移不虚构创建日");
    migrated.Advance(DateTimeOffset.FromUnixTimeMilliseconds(1233));
    Need(migrated.All().Single(i=>i.Done).Stage==3 && migrated.All().Single(i=>!i.Done).Alert==AlertState.Snoozed,"0.2 迁移保留完成和延后状态");
    migrated.Advance(DateTimeOffset.FromUnixTimeMilliseconds(1234));
    Need(migrated.All().Single(i=>!i.Done).IsPopup,"保留旧版延后时间");
    var store = new ReminderStore(path);
    Need(store.All().Single().Alert == AlertState.Acknowledged, "旧版数据库迁移保留任务和已提醒状态");
    var due = new DateTimeOffset(2026, 12, 16, 16, 0, 0, TimeSpan.FromHours(8));
    var target = store.Add("  复测跟进 'A'  ", due);
    var noDeadline = store.Add("只做工作记录", null);
    var alreadyDone = store.Add("截止前已完成", due.AddMinutes(-2));
    store.Complete(alreadyDone);
    WorkItem Item(long id) => store.All().Single(x => x.Id == id);

    Need(Item(target).Title == "复测跟进 'A'", "保留中文和引号");
    store.Advance(due.AddMilliseconds(-1));
    Need(Item(target).Alert == AlertState.Pending && !Item(alreadyDone).IsPopup, "不提前提醒；完成的任务不弹");
    store = new ReminderStore(path);
    store.Advance(due.AddSeconds(1));
    var firstShown = due.AddSeconds(1);
    Need(Item(target).Alert == AlertState.FirstPopup, "重开应用后补发错过的初次提醒");
    store.Advance(firstShown.AddSeconds(29));
    Need(Item(target).IsPopup, "不到 30 秒不收起");
    var folded = firstShown.AddSeconds(30);
    store.Advance(folded);
    Need(Item(target).IsUnread && !Item(target).IsPopup, "30 秒到期缩成未读");
    store = new ReminderStore(path);
    store.Advance(folded.AddMinutes(5).AddMilliseconds(-1));
    Need(Item(target).Alert == AlertState.RetryPending, "未满 5 分钟不补弹");
    var retry = folded.AddMinutes(5);
    store.Advance(retry);
    Need(Item(target).Alert == AlertState.RetryPopup, "5 分钟后补弹");
    store.Advance(retry.AddSeconds(30));
    store.Advance(retry.AddMinutes(30));
    Need(Item(target).Alert == AlertState.Unread, "第二次无人确认只保留角标，不再自动补弹");
    store.OpenUnread(retry.AddMinutes(31));
    Need(Item(target).IsPopup, "点击角标可打开未读提醒");
    var snooze = retry.AddMinutes(41);
    store.Resolve([target], snooze);
    store = new ReminderStore(path);
    store.Advance(snooze.AddMilliseconds(-1));
    Need(Item(target).Alert == AlertState.Snoozed, "稍后提醒持久化，不提前触发");
    store.Advance(snooze);
    Need(Item(target).Alert == AlertState.FirstPopup, "十分钟后再次弹出");
    store.Resolve([target]);
    store.Advance(snooze.AddHours(1));
    Need(Item(target).Alert == AlertState.Acknowledged && !Item(target).Done, "确认提醒不会完成任务，也不再补弹");
    Need(Item(noDeadline).Alert == AlertState.Pending && !Item(noDeadline).IsPopup, "无截止时间不提醒");
    store.Assign(target,"项目甲");
    store.SetStage(target,1);
    Need(Item(target).Matches(4,due) && Item(target).Matches(1,due),"进行中与今日");
    using(var legacy=new SqliteConnection($"Data Source={path};Pooling=False")){
        legacy.Open();
        using var sql=legacy.CreateCommand();
        sql.CommandText="DROP TABLE progress;UPDATE work_item SET stage=2 WHERE id=$id";
        sql.Parameters.AddWithValue("$id",target);sql.ExecuteNonQuery();
    }
    store=new ReminderStore(path);
    Need(store.States().Single(s=>s.Id==2).Name=="等待反馈" && !store.States().Single(s=>s.Id==2).Active && store.States().Count==4,"旧反馈独立迁移");
    Need(Item(target).Project=="项目甲" && Item(target).Matches(2,snooze) && Item(target).Matches(3,due),"项目与逾期、等待反馈");
    store.Complete(target);
    Need(Item(target).Matches(5,due) && !Item(target).Matches(2,snooze),"完成后退出逾期");
    store.Write(DateTime.Today,"",target,"虚构进度");
    store.Write(DateTime.Today.AddDays(-7),"项目乙",null,"上周内容");
    var report=store.Report(DateTime.Today);
    Need(store.Read(DateTime.Today).Single().TaskId==target && report.Contains("虚构进度") && report.Contains("项目甲") && !report.Contains("上周内容"),"日志关联与跨周隔离");
    var main=store.Add("例会",due);
    store.SaveTask(null,"准备","甲",due,main,2);
    var child=store.All().Single(i=>i.Parent==main);
    store.Complete(child.Id);store.SetStage(child.Id,0);store.Complete(child.Id);
    Need(store.All().Single(i=>i.Parent==main&&!i.Done).Due==due.AddDays(7),"子任务每周只生成一次");
    store.Template("例会","甲",2);
    Need(store.Templates().Single().Cycle==2 && child.Matches(6,due)==false && Item(noDeadline).Matches(6,due),"模板与收集箱");
    store.Backup(true);store.Backup(true);
    var saved=store.Backups().Single();
    store.Add("还原后消失",null);
    store.Restore(saved);
    Need(store.Backups().Length==2 && !store.All().Any(i=>i.Title=="还原后消失") && store.Read(DateTime.Today).Count==1,"每日备份、恢复和恢复前快照");
    store.NameState(null,"复核中");
    int code=store.States().Single(s=>s.Name=="复核中").Id;
    store.SetStage(noDeadline,code);
    store.NameState(code,"待复核");store.MoveState(code,-1);store.EnableState(code,false);
    store=new ReminderStore(path);
    Need(store.States()[^2].Id==code && !store.States()[^2].Active && Item(noDeadline).Stage==code && store.Report(DateTime.Today).Contains("待复核"),"改名排序停用不丢引用及周报");
    try{store.SetStage(main,code);throw new Exception("停用后仍可选择");}catch(ArgumentException){}
    try{store.NameState(null,"快超期");throw new Exception("不允许手填风险");}catch(ArgumentException){}
    store.EnableState(code,true);store.Complete(noDeadline);
    Need(Item(noDeadline).Finished!=null && Item(noDeadline).Done,"自定义进度转完成");
    var intervals=new ReminderStore(Path.Combine(root.FullName,"intervals.db"));
    foreach(int minutes in new[]{-1,0,5,10,30})
        intervals.SaveTask(null,"间隔"+minutes,"",due,null,0,retryMinutes:minutes);
    var finishedId=intervals.Add("提前完成",due);
    intervals.Complete(finishedId);
    var plain=intervals.Add("不设截止",null);
    intervals.Advance(due);
    WorkItem ByDelay(int m)=>intervals.All().Single(i=>i.Title=="间隔"+m);
    Need(!ByDelay(-1).IsPopup && ByDelay(0).IsPopup && ByDelay(30).IsPopup,"关闭提醒和仅到期提醒互不影响");
    var fold=due.AddSeconds(30);
    intervals.Advance(fold);
    intervals=new ReminderStore(Path.Combine(root.FullName,"intervals.db"));
    Need(ByDelay(0).Alert==AlertState.Unread && ByDelay(10).RetryMinutes==10 && ByDelay(30).RetryMinutes==30,"重启保留任务级补提醒间隔");
    foreach(int delay in new[]{5,10,30}){
        intervals.Advance(fold.AddMinutes(delay).AddMilliseconds(-1));
        Need(!ByDelay(delay).IsPopup,"补提醒不提前 "+delay);
        intervals.Advance(fold.AddMinutes(delay));
        Need(ByDelay(delay).Alert==AlertState.RetryPopup && intervals.All().Count(i=>i.IsPopup)==1,"仅指定任务补弹 "+delay);
        intervals.Advance(fold.AddMinutes(delay).AddSeconds(30));
    }
    intervals.Advance(fold.AddDays(1));
    Need(!intervals.All().Any(i=>i.IsPopup) && intervals.All().Where(i=>i.Id==plain||i.Id==finishedId).All(i=>i.Alert==AlertState.Pending),"没有反复补弹、完成或无期限不提醒");
    var loopPath=Path.Combine(root.FullName,"continuous.db");
    var loops=new ReminderStore(loopPath);
    foreach(int interval in new[]{5,10,30})loops.SaveTask(null,"循环"+interval,"",due,null,0,retryMinutes:interval,continuous:true);
    WorkItem Loop(int m)=>loops.All().Single(t=>t.Title=="循环"+m);
    loops.Advance(due.AddMilliseconds(-1));
    Need(!loops.All().Any(t=>t.IsPopup) && migrated.All().All(t=>!t.Continuous),"持续提醒不提前，旧任务保持限次");
    loops.Advance(due);
    Need(loops.All().Count(t=>t.IsPopup)==3,"持续提醒多任务同时到期");
    loops.Advance(due.AddSeconds(30));
    Need(loops.All().All(t=>t.IsUnread && t.Next==due.AddMinutes(t.RetryMinutes)),"持续提醒收起后保留未读，间隔从弹出算");
    for(int minute=5;minute<=20;minute+=5){
        var tick=due.AddMinutes(minute);
        loops.Advance(tick.AddMilliseconds(-1));
        Need(!loops.All().Any(t=>t.IsPopup),"持续提醒不提前 "+minute);
        loops.Advance(tick);
        Need(Loop(5).IsPopup && Loop(10).IsPopup==(minute%10==0) && !Loop(30).IsPopup,"持续提醒各自按时 "+minute);
        if(minute<20)loops.Advance(tick.AddSeconds(30));
    }
    var ack=due.AddMinutes(20).AddSeconds(8);
    loops.Resolve([Loop(5).Id],acknowledgedAt:ack);
    loops.Resolve([Loop(10).Id],ack.AddMinutes(10));
    Need(!Loop(5).Done && Loop(5).Next==ack.AddMinutes(10) && Loop(10).Next==ack.AddMinutes(10),"持续提醒确认延长与手动稍后");
    loops.Advance(ack.AddMinutes(10));
    Need(loops.All().All(t=>t.IsPopup),"持续提醒确认后恢复");
    loops.Advance(ack.AddMinutes(11));
    Need(Loop(5).Next==ack.AddMinutes(15) && Loop(10).Next==ack.AddMinutes(20),"持续提醒延长仅一次");
    loops=new ReminderStore(loopPath);
    var restart=due.AddDays(1);
    loops.Advance(restart);
    Need(loops.All().All(t=>t.IsPopup) && !loops.Advance(restart.AddSeconds(1)),"持续提醒重启只补一轮");
    loops.Advance(restart.AddSeconds(30));
    Need(loops.All().All(t=>t.IsUnread && t.Next==restart.AddMinutes(t.RetryMinutes)),"持续提醒重启重新排期");
    loops.Complete(Loop(5).Id);
    loops.SaveTask(Loop(10).Id,"循环10","",null,null,0);
    loops.SaveTask(Loop(30).Id,"循环30","",due,null,0,retryMinutes:-1);
    loops.Advance(restart.AddDays(1));
    Need(loops.All().All(t=>!t.IsPopup && t.Next==null),"持续提醒完成清除关闭均停止");
    var future=restart.AddDays(2);
    loops.SaveTask(Loop(10).Id,"循环10","",future,null,0);
    loops.Advance(future.AddSeconds(-1));
    Need(!Loop(10).IsPopup,"持续提醒新截止不提前");
    loops.Advance(future);
    Need(Loop(10).IsPopup,"持续提醒新截止重排");
    loops.Delete(Loop(10).Id);
    loops.Advance(future.AddDays(1));
    Need(!loops.All().Any(t=>t.IsPopup),"持续提醒删除停止");
    var summaries=new ReminderStore(Path.Combine(root.FullName,"summaries.db"));
    var feb=new DateTime(2024,2,29);
    var (firstDay,lastDay)=ReminderStore.Period(feb,true);
    Need(firstDay.Day==1 && lastDay==feb && ReminderStore.Period(feb.AddYears(1),true).End.Day==28 &&
         ReminderStore.Period(feb.AddMonths(2),true).End.Day==30 && ReminderStore.Period(feb.AddMonths(1),true).End.Day==31,"工作总结月长和闰年");
    var weekRange=ReminderStore.Period(feb);
    Need(weekRange.Start==new DateTime(2024,2,26) && weekRange.End==new DateTime(2024,3,3),"工作总结跨月周");
    summaries.RecordCompleted("月初完成",firstDay);
    var boundary=summaries.RecordCompleted("月末完成",lastDay,new TimeOnly(23,59));
    summaries.RecordCompleted("周日完成",weekRange.End);
    summaries.Write(firstDay.AddDays(-1),"",null,"上月进展");
    summaries.Write(firstDay,"",null,"独立进展");
    summaries.Write(lastDay,"",boundary,"修改前");
    summaries.EditProgress(boundary,summaries.TaskEntries(boundary).Single().Id,"新正文[]");
    var monthText=summaries.Summary(firstDay,lastDay,SummaryPeriod.Month);
    Need(monthText.Contains("月初完成") && monthText.Contains("月末完成") && !monthText.Contains("周日完成") &&
        !monthText.Contains("上月进展") && monthText.Contains("独立进展") && monthText.Split("新正文[]").Length==2 &&
        !monthText.Contains("修改前") && summaries.Report(feb).Contains("周日完成"),"工作总结首尾含当日且进展编辑不重复");
    summaries.Write(lastDay,"",boundary,"第二条进展\r\n  保持缩进");
    summaries.Write(lastDay,"",null,"当天独立记录");
    summaries.Write(lastDay.AddDays(-1),"",boundary,"昨天的进展");
    var grouped=summaries.Summary(feb.AddDays(-1),feb,SummaryPeriod.Custom);
    var feb28=grouped.IndexOf("2024年2月28日  周三");
    var feb29=grouped.IndexOf("2024年2月29日  周四");
    Need(feb28>=0 && feb29>feb28 && grouped.Split("2024年2月29日").Length==2 &&
        grouped[..feb29].Contains("昨天的进展") && !grouped[..feb29].Contains("✓ 已完成") &&
        grouped[feb29..].Split("月末完成").Length==2 && grouped[feb29..].Contains("✓ 已完成") &&
        new[]{"新正文[]","第二条进展","当天独立记录","昨天的进展"}.All(s=>grouped.Split(s).Length==2) &&
        grouped.Contains("第二条进展"+Environment.NewLine+"            保持缩进") &&
        !grouped.Contains("周日完成") && !grouped.Contains("独立进展"),"工作总结单日单标题，完成进展合并，跨日、独立记录与换行");
    summaries.Write(feb,"项目甲",null,"有项目记录");
    summaries.Write(feb,"   ",null,"无项目记录");
    var projectText=summaries.Summary(feb,feb,SummaryPeriod.Custom);
    Need(projectText.Contains("1. 月末完成  ✓ 已完成") && projectText.Contains("3. [项目甲] 有项目记录") &&
        projectText.Contains("4. 无项目记录") && !projectText.Contains("未分项目") && projectText.Contains("新正文[]"),
        "工作总结空项目无占位，有名项目正常，正文括号保留");
    const string pendingHeading="当前待办（未完成）";
    Need(!grouped.Contains('•') && grouped[..feb29].Contains("1. 月末完成") &&
        grouped[feb29..].Contains(Environment.NewLine+"    1. 月末完成  ✓ 已完成"+Environment.NewLine+"        - 新正文[]") &&
        grouped.Contains(Environment.NewLine+"    2. 当天独立记录") &&
        grouped.Contains(pendingHeading+Environment.NewLine+"暂无待办。"),"每日独立编号，同日进展不占新号，空待办不编号");
    var openNoDate=summaries.Add("无日期事项",null);
    var activeId=summaries.Add("待跟踪事项",DateTimeOffset.Now.AddHours(-1),"甲");
    summaries.SetStage(activeId,1);
    summaries.Write(feb,"",activeId,"历史进展正文");
    summaries.NameState(null,"待审核");
    var reviewState=summaries.States().Single(s=>s.Name=="待审核").Id;
    var futurePlan=DateTime.Today.AddDays(10);
    var reviewId=summaries.Add("未来审核事项",null,"乙",futurePlan);
    summaries.SetStage(reviewId,reviewState);
    summaries.Add("今天默认计划",null,"",DateTime.Today);
    var nextDue=new DateTimeOffset(ReminderStore.Period(DateTime.Today).End.AddDays(2).AddHours(14));
    var upcoming=summaries.Add("下周截止事项",nextDue);
    summaries.SetStage(upcoming,1);
    var history=summaries.Summary(feb,feb,SummaryPeriod.Custom).Split(pendingHeading);
    var live=history[1];
    Need(history.Length==2 && history[0].Contains("历史进展正文") && !live.Contains("历史进展正文") &&
        live.StartsWith(Environment.NewLine+"    1. [甲] 待跟踪事项  ·  进行中 · 截止") &&
        live.Contains("2. 无日期事项  ·  待开始"+Environment.NewLine) &&
        live.Contains($"3. [乙] 未来审核事项  ·  待审核 · 计划开始 {futurePlan:yyyy-MM-dd}") &&
        live.Contains("4. 今天默认计划  ·  待开始"+Environment.NewLine) &&
        live.Contains($"5. 下周截止事项  ·  进行中 · 截止 {nextDue:yyyy-MM-dd HH:mm}") &&
        !live.Contains("月末完成") && summaries.Report(DateTime.Today).Split("下周截止事项").Length==2,
        "历史范围仍显示当前全部待办，状态和截止只列一次，项目、日期及排序正确");
    summaries.Complete(openNoDate);
    Need(!summaries.Summary(feb,feb,SummaryPeriod.Custom).Split(pendingHeading)[1].Contains("无日期事项"),"历史期间不变，当前待办随完成刷新");
    var monday=DateTime.Today.AddDays(-7-(((int)DateTime.Today.DayOfWeek+6)%7));
    var sunday=monday.AddDays(-1);
    var dayOnly=store.RecordCompleted("上周日补录",sunday);
    var exact=store.RecordCompleted("周一补录",monday,new TimeOnly(14,30));
    store=new ReminderStore(path);
    Need(Item(dayOnly).CreatedDay==DateTime.Today && Item(exact).CreatedDay==DateTime.Today && Item(child.Id).CreatedDay==DateTime.Today && Item(main).CreatedDay==DateTime.Today,"补录、子任务和普通任务按录入日归类");
    Need(Item(dayOnly).CompletionDate==sunday && Item(dayOnly).Finished==null && !Item(dayOnly).CompletionLabel.Contains(':'),"只保存日期，不生成虚构时间");
    Need(Item(exact).CompletedAt==monday.AddHours(14).AddMinutes(30) && Item(exact).Due==null && Item(exact).Cycle==0,"指定时分持久化、无期限及周期");
    Need(store.Report(sunday).Contains("上周日补录") && !store.Report(monday).Contains("上周日补录") && store.Report(monday).Contains("周一补录"),"跨周完成归属");
    try{store.RecordCompleted("未来记录",DateTime.Today.AddDays(1));throw new Exception("接受未来日期");}catch(ArgumentException){}
    store.Reopen(dayOnly);
    Need(Item(dayOnly).Stage==0 && Item(dayOnly).CompletionDate==null && !store.Report(sunday).Contains("上周日补录  ✓ 已完成") && store.Report(sunday).Split(pendingHeading)[1].Contains("上周日补录"),"无旧进度回到待开始并清除完成日");
    store.Complete(dayOnly);
    Need(Item(dayOnly).CompletedDay==null && Item(dayOnly).Finished!=null,"重开后打勾使用当前时刻");
    var undoDb=Path.Combine(root.CreateSubdirectory("undo").FullName,"undo.db");
    var undoStore=new ReminderStore(undoDb);
    undoStore.NameState(null,"待签字");
    int priorStage=undoStore.States().Single(s=>s.Name=="待签字").Id;
    var clockNow=DateTimeOffset.Now;
    var parentId=undoStore.Add("无期限",null);
    undoStore.SaveTask(null,"周期测试","甲",clockNow.AddMinutes(-1),parentId,1,clockNow.AddDays(-2),priorStage,10,true);
    var repeatId=undoStore.All().Single(i=>i.Parent==parentId).Id;
    undoStore.Plan(repeatId,DateTime.Today.AddDays(1));
    var originalTask=undoStore.All().Single(i=>i.Id==repeatId);
    var progressId=undoStore.SaveProgress(repeatId,null,"已核对原件",[new NoteFile(0,"原件.txt",3,null,OriginalPath:Path.Combine(root.FullName,"原件.txt")),new NoteFile(0,"旧附件.txt",2,null,[1,2])]);
    var attachments=undoStore.FilesFor(progressId);
    try{undoStore.CompleteAt(repeatId,DateTime.Today.AddDays(1));throw new Exception("接受未来完成日期");}catch(ArgumentException){}
    if(DateTime.Now.TimeOfDay<new TimeSpan(23,59,0)){
        try{undoStore.CompleteAt(repeatId,DateTime.Today,new TimeOnly(23,59));throw new Exception("接受未来完成时刻");}catch(ArgumentException){}
    }
    Need(undoStore.All().Single(i=>i.Id==repeatId)==originalTask,"未来日期或时间拒绝后任务不变");
    undoStore.CompleteAt(repeatId,sunday,new TimeOnly(14,30));
    var backdated=undoStore.All().Single(i=>i.Id==repeatId);
    Need(backdated.CompletedAt==sunday.AddHours(14).AddMinutes(30) && backdated.Done && backdated.Planned==originalTask.Planned &&
        backdated.Due==originalTask.Due && backdated.Continuous && backdated.RetryMinutes==10 &&
        undoStore.Report(sunday).Contains("周期测试  ✓ 已完成") && undoStore.Report(DateTime.Today).Contains("已核对原件"),
        "按本地指定时分完成，进展保留原日期");
    undoStore.Advance(clockNow);
    Need(!undoStore.All().Single(i=>i.Id==repeatId).IsPopup,"指定完成后停止提醒");
    var followingTask=undoStore.All().Single(i=>i.Parent==parentId && !i.Done);
    var priorProgress=undoStore.TaskEntries(repeatId).Single();
    try{undoStore.ReviseCompletion(parentId,sunday);throw new Exception("未完成任务不应允许修改完成时间");}
    catch(InvalidOperationException){}
    try{undoStore.ReviseCompletion(repeatId,DateTime.Today.AddDays(1));throw new Exception("未来完成日不应允许保存");}
    catch(ArgumentException){}
    Need(undoStore.All().Single(i=>i.Id==repeatId)==backdated,"更正完成时间拒绝未来日和未完成任务");
    undoStore.ReviseCompletion(repeatId,monday,new TimeOnly(8,15));
    var expectedFinish=new DateTimeOffset(monday.AddHours(8).AddMinutes(15)).ToUnixTimeMilliseconds();
    Need(undoStore.All().Single(i=>i.Id==repeatId)==(backdated with{Finished=expectedFinish}) &&
        !undoStore.Report(sunday).Contains("周期测试  ✓ 已完成") && undoStore.Report(monday).Contains("周期测试  ✓ 已完成") &&
        undoStore.TaskEntries(repeatId).Single()==priorProgress && undoStore.FilesFor(progressId).SequenceEqual(attachments),
        "更正跨周仅改完成时刻，进展和附件保留");
    undoStore.ReviseCompletion(repeatId,monday);
    undoStore=new ReminderStore(undoDb);
    Need(undoStore.All().Single(i=>i.Id==repeatId)==(backdated with{Finished=null,CompletedDay=monday}) &&
        undoStore.All().Single(i=>i.Parent==parentId && !i.Done)==followingTask && undoStore.All().Count==3,
        "清空时分重启后保留日期，周期下一期和提醒配置不变");
    undoStore.Reopen(repeatId);
    Need(undoStore.All().Single(i=>i.Id==repeatId)==originalTask && undoStore.FilesFor(progressId).SequenceEqual(attachments) &&
        undoStore.FileContent(attachments[1].Id).SequenceEqual(new byte[]{1,2}) &&
        undoStore.Report(DateTime.Today).Contains("已核对原件") && !undoStore.Report(DateTime.Today).Contains("周期测试  ✓ 已完成"),"恢复原进度、提醒配置、关联附件和总结正文");
    undoStore.Complete(parentId);undoStore.Reopen(parentId);
    undoStore.SaveTask(null,"关闭提醒","",clockNow.AddHours(-1),null,0,retryMinutes:-1);
    var mutedId=undoStore.All().Single(i=>i.Title=="关闭提醒").Id;
    undoStore.Complete(mutedId);undoStore.Reopen(mutedId);
    undoStore.Advance(clockNow);
    Need(undoStore.All().Single(i=>i.IsPopup).Id==repeatId,"恢复后持续提醒生效，无截止及关闭提醒不弹窗");
    undoStore.Complete(repeatId);
    Need(undoStore.All().Single(i=>i.Parent==parentId && !i.Done)==followingTask,"再次完成不会重复创建或修改下一期");
    undoStore.EnableState(priorStage,false);undoStore.Reopen(repeatId);
    Need(undoStore.All().Single(i=>i.Id==repeatId).Stage==0,"原进度停用时恢复为待开始");
    var newDay=new DateTime(2026,12,31,23,59,0);
    Need(ReminderStore.NewTaskStart(null,newDay)==newDay.Date &&
        ReminderStore.NewTaskStart(null,newDay.AddMinutes(1))==new DateTime(2027,1,1) &&
        ReminderStore.NewTaskStart(newDay,newDay.AddDays(2))==newDay.Date,"新待办按保存当天取默认值，显式日期不随跨年变化");
    foreach(var extension in NoteFile.AttachmentExtensions)NoteFile.ValidateName("check"+extension.ToUpperInvariant());
    Need(NoteFile.PictureExtensions.All(x=>NoteFile.AttachmentExtensions.Contains(x)) &&
        !NoteFile.AttachmentExtensions.Intersect(new[]{".exe",".bat",".lnk",".ps1",".url"},StringComparer.OrdinalIgnoreCase).Any(),
        "选图与选文件的扩展名共用校验，排除程序、脚本和快捷方式");
    var fileDb=Path.Combine(root.CreateSubdirectory("attachments").FullName,"files.db");
    var fs=new ReminderStore(fileDb);
    var owner=fs.Add("附件验证",null);
    fs.Write(DateTime.Today.AddDays(-2),"",owner,"旧进展");
    var original=fs.TaskEntries(owner).Single();
    using(var legacyDb=new SqliteConnection($"Data Source={fileDb};Pooling=False")){
        legacyDb.Open();
        using var sql=legacyDb.CreateCommand();
        sql.CommandText="ALTER TABLE note_file DROP COLUMN original_path; ALTER TABLE note_file DROP COLUMN original_size; INSERT INTO note_file(entry,name,content) VALUES("+original.Id+",'legacy.txt',X'4142')";sql.ExecuteNonQuery();
        fs.Backup();
        var legacyBackup=fs.Backups().Single();
        fs=new ReminderStore(fileDb);
        Need(fs.FileContent(fs.FilesFor(original.Id).Single().Id).SequenceEqual(new byte[]{65,66}),"旧附件迁移");
        fs.Restore(legacyBackup);
        Need(fs.FileContent(fs.FilesFor(original.Id).Single().Id).SequenceEqual(new byte[]{65,66}),"旧附件备份恢复");
        sql.CommandText="DROP TABLE note_file";sql.ExecuteNonQuery();
    }
    fs.Backup();
    var oldBackup=fs.Backups().First();
    fs=new ReminderStore(fileDb);
    Need(fs.TaskEntries(owner).Single()==original && fs.FilesFor(original.Id).Count==0,"附件迁移保留旧进展");
    var doc=new NoteFile(0,"重复.txt",3,null,new byte[]{1,2,3});
    var entryId=fs.SaveProgress(owner,null,"",[doc,doc]);
    var firstFiles=fs.FilesFor(entryId);
    fs.SaveProgress(owner,original.Id,"旧进展",[doc]);
    fs.Backup();
    var mediaBackup=fs.Backups().First();
    fs.SaveProgress(owner,entryId,"更正",[firstFiles[1]]);
    Need(fs.FilesFor(entryId).Single().Id==firstFiles[1].Id && fs.FilesFor(original.Id).Count==1,"重复文件名及移除互不影响");
    try{fs.SaveProgress(owner,entryId,"错误关联",fs.FilesFor(original.Id));throw new Exception("关联应被拒绝");}catch(InvalidOperationException){}
    Need(fs.TaskEntries(owner).First().Note=="更正","附件事务回滚");
    foreach(var bad in new[]{doc with{Name="a.exe"},doc with{Size=NoteFile.MaxBytes+1},doc with{Name="../a.txt"}}){
        try{fs.SaveProgress(owner,null,"",[bad]);throw new Exception("应拒绝无效附件");}catch(ArgumentException){}
    }
    try{fs.SaveProgress(owner,null,"",Enumerable.Repeat(doc,11).ToList());throw new Exception("应限制附件数量");}catch(ArgumentException){}
    Need(fs.TaskEntries(owner).Count==2,"拒绝脚本程序、超限文件及非法路径");
    fs.Restore(oldBackup);
    Need(fs.TaskEntries(owner).Single()==original && fs.FilesFor(original.Id).Count==0,"恢复无附件旧备份");
    fs.Restore(mediaBackup);
    Need(fs.FilesFor(entryId).Count==2 && fs.FileContent(firstFiles[0].Id).SequenceEqual(doc.Content!) &&
        !fs.Summary(DateTime.Today,DateTime.Today,SummaryPeriod.Custom).Split(pendingHeading)[0].Contains("附件验证") && !fs.Report(DateTime.Today).Contains("重复.txt"),"附件备份恢复，纯附件不进入总结");
    try{fs.DeleteProgress(owner+1,entryId);throw new Exception("不能跨任务删除");}catch(InvalidOperationException){}
    try{fs.SaveProgress(owner,null,"  ",[]);throw new Exception("不能新增空进展");}catch(ArgumentException){}
    try{fs.SaveProgress(owner,entryId,"  ",[]);throw new Exception("不能清空进展");}catch(ArgumentException ex) when(ex.Message.Contains("删除")){}
    Need(fs.FilesFor(entryId).Count==2 && fs.TaskEntries(owner).Count==2,"空白保存与跨任务删除不影响原记录");
    fs.SaveProgress(owner,entryId,"只保留正文",fs.FilesFor(entryId));
    Need(fs.Report(DateTime.Today).Contains("只保留正文") && !fs.Report(DateTime.Today).Contains("重复.txt"),"混合进展总结仅含正文");
    store.Delete(target);
    Need(!store.Read(DateTime.Today).Any(e=>e.TaskId==target),"删除任务清除关联进展");
    fs.Write(DateTime.Today,"",null,"独立日志");
    fs.SaveTask(null,"保留子任务","",null,owner,0);
    var childId=fs.All().Single(t=>t.Parent==owner).Id;
    var childEntry=fs.SaveProgress(childId,null,"子任务进展",[doc]);
    using(var probe=new SqliteConnection($"Data Source={fileDb};Pooling=False")){
        probe.Open();
        using var sql=probe.CreateCommand();
        sql.CommandText="""
            INSERT INTO journal(day,project,task,title,note) VALUES(date('now','localtime'),'',998877,'','旧孤立进展');
            CREATE TRIGGER fail_delete BEFORE DELETE ON work_item BEGIN SELECT RAISE(ABORT,'rollback'); END;
            """;
        sql.ExecuteNonQuery();
        try{fs.Delete(owner);throw new Exception("应回滚");}catch(SqliteException ex) when(ex.SqliteErrorCode==19){}
        Need(fs.FilesFor(entryId).Count==2 && fs.TaskEntries(owner).Count==2 && fs.All().Single(t=>t.Id==childId).Parent==owner,"删除失败回滚进展、附件及子任务关联");
        sql.CommandText="DROP TRIGGER fail_delete";sql.ExecuteNonQuery();
    }
    fs.Delete(owner);fs.Delete(998877);
    Need(fs.TaskEntries(owner).Count==0 && fs.FilesFor(entryId).Count==0 && fs.FilesFor(original.Id).Count==0 &&
        fs.All().Single().Parent==null && fs.FilesFor(childEntry).Count==1 &&
        fs.TaskEntries(998877).Count==1 && fs.Read(DateTime.Today).Any(e=>e.TaskId==null && e.Note=="独立日志"),
        "仅清除目标任务进展与附件，保留子任务、独立日志和其他孤立进展");
    Need(!store.All().Any(t => t.Id == target), "删除后不再出现");
    try { store.Add(" ", due); throw new InvalidOperationException("应拒绝空标题"); }
    catch (ArgumentException) { Console.WriteLine("通过：拒绝空标题"); }
}
finally { root.Delete(recursive: true); }

static void Need(bool pass, string what)
{
    if (!pass) throw new Exception("失败：" + what);
    Console.WriteLine("通过：" + what);
}


















