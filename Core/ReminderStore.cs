using Microsoft.Data.Sqlite;

namespace WorkMemo.Core;

public enum AlertState { Pending, FirstPopup, RetryPending, RetryPopup, Unread, Acknowledged, Snoozed }
public sealed record WorkItem(long Id, string Title, DateTimeOffset? Due, bool Done, AlertState Alert, string Project, int Stage, long? Finished, long? Parent, int Cycle, DateTime? Planned, DateTimeOffset? Received, DateTimeOffset? Next=null, DateTime? CompletedDay=null,int RetryMinutes=5,DateTime? CreatedDay=null,bool Continuous=false,double DurationHours=48)
{
    public DateTime? CompletedAt => Finished is long ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime : null;
    public DateTime? CompletionDate => CompletedDay ?? CompletedAt?.Date;
    public string CompletionLabel => CompletedAt?.ToString("yyyy-MM-dd HH:mm") ?? CompletedDay?.ToString("yyyy-MM-dd") ?? "时间未记录";
    // 以本地午夜分段，只扣除工作日内的分钟。计划日不参与这项计算。
    public static DateTimeOffset CountWeekdays(DateTimeOffset start,double hours)
    {
        if(!double.IsFinite(hours) || hours<=0 || hours>(DateTime.MaxValue-start.LocalDateTime).TotalHours)
            throw new ArgumentException("请输入有效的正小时数。");
        var left=TimeSpan.FromMinutes(Math.Ceiling(hours*60));
        var cursor=start;
        while(left>TimeSpan.Zero){
            var local=cursor.LocalDateTime;
            var midnight=new DateTimeOffset(local.Date.AddDays(1));
            if(local.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)){
                if(midnight-cursor>=left)return cursor.Add(left).ToLocalTime();
                left-=midnight-cursor;
            }
            cursor=midnight;
        }
        return cursor;
    }
    public string DeadlineText(DateTimeOffset now)
    {
        return Done?"":FormatDeadline(Due,Received,now);
    }
    public static string FormatDeadline(DateTimeOffset? deadline,DateTimeOffset? received,DateTimeOffset now)
    {
        if(deadline is not DateTimeOffset due)return "";
        var delta=due-now;
        if(delta==TimeSpan.Zero)return "已到截止时间";
        var span=delta.Duration();
        if(span.TotalMinutes<1)return delta<TimeSpan.Zero?"已超期 · 超出不足 1 分钟":"快超期 · 还剩不足 1 分钟";
        var duration=
            span.TotalHours<1?$"{span.Minutes} 分钟":
            $"{(int)span.TotalHours} 小时"+(span.Minutes>0?$" {span.Minutes} 分":"");
        if(delta<TimeSpan.Zero)return "已超期 · 超了 "+duration;
        return (IsNear(due,received,now)?"快超期 · ":"")+"还剩 "+duration;
    }
    private static bool IsNear(DateTimeOffset deadline,DateTimeOffset? received,DateTimeOffset now)
        =>deadline<=(received==null?now.AddHours(24):CountWeekdays(now,24));
    public int Priority(DateTimeOffset now)
    {
        if(!Done && Due is DateTimeOffset deadline){
            if(deadline<=now)return -2;
            if(IsNear(deadline,Received,now))return -1;
        }
        return TodayGroup(now.LocalDateTime.Date);
    }
    // 清单和总结都把逾期、临期任务置前，其余按录入顺序，不因计划日变化而重排。
    public (int Rank,DateTimeOffset? Deadline,long Id) PendingOrder(DateTimeOffset now){
        var rank=Math.Min(0,Priority(now));
        return (rank,rank<0?Due:null,Id);
    }
    public int TodayGroup(DateTime day)
    {
        if(Done) return CompletionDate==day.Date?2:3;
        if(Planned==day.Date || Due?.LocalDateTime.Date==day.Date) return 0;
        return Planned<day.Date || Due?.LocalDateTime.Date<day.Date?1:3;
    }
    public bool Matches(int view, DateTimeOffset now) => view switch {
        1 => !Done && Due?.LocalDateTime.Date == now.LocalDateTime.Date,
        2 => !Done && Due < now,
        3 => Stage == 2, 4 => Stage == 1, 5 => Done, 6 => !Done && Project == "",
        _ => true
    };
    public bool IsPopup => Alert is AlertState.FirstPopup or AlertState.RetryPopup;
    public bool IsUnread => Alert is AlertState.RetryPending or AlertState.Unread;
}

public sealed partial class ReminderStore
{
    private readonly string _connectionString;

    public ReminderStore(string path)
    {
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false,
            DefaultTimeout = 1
        }.ToString();
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS work_item (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              title TEXT NOT NULL CHECK(length(title) BETWEEN 1 AND 120),
              due_ms INTEGER,
              done INTEGER NOT NULL DEFAULT 0,
              presented INTEGER NOT NULL DEFAULT 0
            );
            CREATE INDEX IF NOT EXISTS ix_due ON work_item(due_ms)
              WHERE done=0 AND presented=0 AND due_ms IS NOT NULL;
            """;
        cmd.ExecuteNonQuery();
        using var migration = db.BeginTransaction();
        cmd.Transaction = migration;
        cmd.CommandText = "SELECT count(*) FROM pragma_table_info('work_item') WHERE name='alert';";
        if ((long)cmd.ExecuteScalar()! == 0)
        {
            cmd.CommandText = """
                ALTER TABLE work_item ADD COLUMN alert INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE work_item ADD COLUMN next_ms INTEGER;
                UPDATE work_item SET alert=5 WHERE presented=1;
                """;
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText = "SELECT count(*) FROM pragma_table_info('work_item') WHERE name='stage'";
        if ((long)cmd.ExecuteScalar()! == 0)
        {
            cmd.CommandText = """
                ALTER TABLE work_item ADD COLUMN project TEXT NOT NULL DEFAULT '';
                ALTER TABLE work_item ADD COLUMN stage INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE work_item ADD COLUMN finished INTEGER;
                UPDATE work_item SET stage=3 WHERE done=1;
                """;
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText="""
            CREATE TABLE IF NOT EXISTS journal(id INTEGER PRIMARY KEY, day TEXT NOT NULL, project TEXT NOT NULL, task INTEGER, title TEXT NOT NULL, note TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS journal_day ON journal(day);
            """;
        cmd.ExecuteNonQuery();
        cmd.CommandText="SELECT count(*) FROM pragma_table_info('work_item') WHERE name='cycle'";
        if((long)cmd.ExecuteScalar()! == 0){
            cmd.CommandText="""
                ALTER TABLE work_item ADD COLUMN parent INTEGER;
                ALTER TABLE work_item ADD COLUMN cycle INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE work_item ADD COLUMN successor INTEGER;
                CREATE TABLE blueprint(title TEXT NOT NULL,project TEXT NOT NULL,cycle INTEGER NOT NULL,PRIMARY KEY(title,project));
                """;
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText="SELECT count(*) FROM pragma_table_info('work_item') WHERE name='planned'";
        if((long)cmd.ExecuteScalar()! == 0){
            cmd.CommandText="ALTER TABLE work_item ADD COLUMN planned TEXT";
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText="SELECT count(*) FROM pragma_table_info('work_item') WHERE name='received_ms'";
        if((long)cmd.ExecuteScalar()! == 0){
            cmd.CommandText="ALTER TABLE work_item ADD COLUMN received_ms INTEGER";
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText="""
            CREATE TABLE IF NOT EXISTS progress(id INTEGER PRIMARY KEY AUTOINCREMENT,name TEXT NOT NULL UNIQUE COLLATE NOCASE,position INTEGER NOT NULL,active INTEGER NOT NULL DEFAULT 1);
            UPDATE progress SET name='待开始' WHERE id=0 AND name='未开始' AND NOT EXISTS(SELECT 1 FROM progress WHERE name='待开始');
            INSERT OR IGNORE INTO progress(id,name,position) VALUES(0,'待开始',0),(1,'进行中',1),(3,'已完成',4);
            INSERT OR IGNORE INTO progress(id,name,position,active) SELECT 2,'等待反馈',2,0 WHERE EXISTS(SELECT 1 FROM work_item WHERE stage=2);
            """;
        cmd.ExecuteNonQuery();
        cmd.CommandText="SELECT count(*) FROM pragma_table_info('work_item') WHERE name='completed_day'";
        if((long)cmd.ExecuteScalar()! == 0){
            cmd.CommandText="ALTER TABLE work_item ADD COLUMN completed_day TEXT";
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText="SELECT count(*) FROM pragma_table_info('work_item') WHERE name='retry_minutes'";
        if((long)cmd.ExecuteScalar()! == 0){
            cmd.CommandText="ALTER TABLE work_item ADD COLUMN retry_minutes INTEGER NOT NULL DEFAULT 5 CHECK(retry_minutes IN (-1,0,5,10,30))";
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText="SELECT count(*) FROM pragma_table_info('work_item') WHERE name='created_day'";
        if((long)cmd.ExecuteScalar()! == 0){
            // Old tasks lack a trustworthy creation date. Never infer it from a deadline.
            cmd.CommandText="ALTER TABLE work_item ADD COLUMN created_day TEXT";
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText="SELECT count(*) FROM pragma_table_info('work_item') WHERE name='continuous'";
        if((long)cmd.ExecuteScalar()! == 0){
            cmd.CommandText="ALTER TABLE work_item ADD COLUMN continuous INTEGER NOT NULL DEFAULT 0 CHECK(continuous IN (0,1))";
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText="SELECT count(*) FROM pragma_table_info('work_item') WHERE name='duration_hours'";
        if((long)cmd.ExecuteScalar()! == 0){
            cmd.CommandText="ALTER TABLE work_item ADD COLUMN duration_hours REAL NOT NULL DEFAULT 48 CHECK(duration_hours>0)";
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText="""
            CREATE TABLE IF NOT EXISTS note_file(
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              entry INTEGER NOT NULL REFERENCES journal(id) ON DELETE CASCADE,
              name TEXT NOT NULL, content BLOB NOT NULL CHECK(length(content) BETWEEN 1 AND 20971520),
              thumb BLOB CHECK(length(thumb)<=262144));
            CREATE INDEX IF NOT EXISTS ix_note_file_entry ON note_file(entry);
            """;
        cmd.ExecuteNonQuery();
        cmd.CommandText="SELECT count(*) FROM pragma_table_info('note_file') WHERE name='original_path'";
        if((long)cmd.ExecuteScalar()! == 0){
            cmd.CommandText="""
                ALTER TABLE note_file ADD COLUMN original_path TEXT;
                ALTER TABLE note_file ADD COLUMN original_size INTEGER;
                """;
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText="SELECT count(*) FROM pragma_table_info('work_item') WHERE name='previous_stage'";
        if((long)cmd.ExecuteScalar()! == 0){
            cmd.CommandText="ALTER TABLE work_item ADD COLUMN previous_stage INTEGER";
            cmd.ExecuteNonQuery();
        }
        migration.Commit();
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(_connectionString);
        try { db.Open(); return db; }
        catch { db.Dispose(); throw; }
    }

    // 只为新待办补默认日期。已有任务的空计划需保留，补录完成也不走此规则。
    public static DateTime NewTaskStart(DateTime? selected,DateTime localToday)=>(selected??localToday).Date;

    public long Add(string title, DateTimeOffset? due, string project = "", DateTime? planned=null,bool completed=false)
    {
        title = title.Trim();
        if (title.Length is < 1 or > 120)
            throw new ArgumentException("任务标题必须为 1 至 120 个字符。", nameof(title));
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO work_item(title, due_ms, project,planned,stage,done,finished,created_day) VALUES($title, $due, $project,$plan,$stage,$done,$finished,date('now','localtime'));
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$plan",planned is DateTime date?Key(date):DBNull.Value);
        cmd.Parameters.AddWithValue("$stage",completed?3:0);
        cmd.Parameters.AddWithValue("$done",completed?1:0);
        cmd.Parameters.AddWithValue("$finished",completed?DateTimeOffset.Now.ToUnixTimeMilliseconds():DBNull.Value);
        cmd.Parameters.AddWithValue("$project", project.Trim());
        cmd.Parameters.AddWithValue("$title", title);
        cmd.Parameters.AddWithValue("$due", (object?)due?.ToUnixTimeMilliseconds() ?? DBNull.Value);
        return (long)cmd.ExecuteScalar()!;
    }

    public long RecordCompleted(string title,DateTime day,TimeOnly? time=null)
    {
        title=title.Trim();
        if(title.Length is <1 or >120)throw new ArgumentException("请输入 1 至 120 个字符的名称。");
        var completion=CompletionStamp(day,time);
        using var db=Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="""
            INSERT INTO work_item(title,stage,done,finished,completed_day,created_day)
            VALUES($title,3,1,$stamp,$day,date('now','localtime'));
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$title",title);
        cmd.Parameters.AddWithValue("$stamp",(object?)completion.Stamp??DBNull.Value);
        cmd.Parameters.AddWithValue("$day",(object?)completion.Day??DBNull.Value);
        return (long)cmd.ExecuteScalar()!;
    }

    public IReadOnlyList<WorkItem> All()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT id, title, due_ms, done, alert, project, stage, finished, parent, cycle, planned, received_ms, next_ms, completed_day, retry_minutes, created_day, continuous, duration_hours FROM work_item
            ORDER BY done, due_ms IS NULL, due_ms, id DESC;
            """;
        using var rows = cmd.ExecuteReader();
        var result = new List<WorkItem>();
        while (rows.Read())
            result.Add(new WorkItem(rows.GetInt64(0), rows.GetString(1),
                rows.IsDBNull(2) ? null : DateTimeOffset.FromUnixTimeMilliseconds(rows.GetInt64(2)),
                rows.GetBoolean(3), (AlertState)rows.GetInt32(4), rows.GetString(5), rows.GetInt32(6), rows.IsDBNull(7)?null:rows.GetInt64(7),rows.IsDBNull(8)?null:rows.GetInt64(8),rows.GetInt32(9),rows.IsDBNull(10)?null:DateTime.ParseExact(rows.GetString(10),"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture),rows.IsDBNull(11)?null:DateTimeOffset.FromUnixTimeMilliseconds(rows.GetInt64(11)),rows.IsDBNull(12)?null:DateTimeOffset.FromUnixTimeMilliseconds(rows.GetInt64(12)),
                rows.IsDBNull(13)?null:DateTime.ParseExact(rows.GetString(13),"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture),rows.GetInt32(14),
                rows.IsDBNull(15)?null:DateTime.ParseExact(rows.GetString(15),"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture),rows.GetBoolean(16),rows.GetDouble(17)));
        return result;
    }

    // 先收起超过 30 秒的弹窗，再检查到期和重试。持续提醒的间隔从弹出时算起。
    public bool Advance(DateTimeOffset now)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            UPDATE work_item
            SET next_ms=CASE WHEN continuous=1 AND retry_minutes>0 THEN next_ms-30000+retry_minutes*60000
                             WHEN alert=1 AND retry_minutes>0 THEN next_ms+retry_minutes*60000 ELSE NULL END,
                alert=CASE WHEN (alert=1 OR continuous=1) AND retry_minutes>0 THEN 2 ELSE 4 END
            WHERE done=0 AND alert IN (1,3) AND next_ms <= $now;
            UPDATE work_item
            SET next_ms=$until, alert=CASE WHEN alert=2 THEN 3 ELSE 1 END
            WHERE done=0 AND retry_minutes>=0 AND (continuous=0 OR due_ms <= $now)
              AND ((alert=0 AND due_ms <= $now) OR ((alert IN (2,6) OR (continuous=1 AND alert=5)) AND next_ms <= $now));
            """;
        cmd.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());

        cmd.Parameters.AddWithValue("$until", now.AddSeconds(30).ToUnixTimeMilliseconds());
        return cmd.ExecuteNonQuery() != 0;
    }

    public void OpenUnread(DateTimeOffset now)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "UPDATE work_item SET alert=3, next_ms=$until WHERE done=0 AND alert IN (2,4);";
        cmd.Parameters.AddWithValue("$until", now.AddSeconds(30).ToUnixTimeMilliseconds());
        cmd.ExecuteNonQuery();
    }

    public void Resolve(IEnumerable<long> ids, DateTimeOffset? snoozeUntil = null, DateTimeOffset? acknowledgedAt = null)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            UPDATE work_item SET alert=$alert, next_ms=CASE WHEN continuous=1 AND $alert=5 THEN $now+retry_minutes*120000 ELSE $next END, presented=1
            WHERE id=$id AND done=0 AND alert IN (1,3);
            """;
        cmd.Parameters.AddWithValue("$now",(acknowledgedAt??DateTimeOffset.UtcNow).ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$alert", snoozeUntil is null ? 5 : 6);
        cmd.Parameters.AddWithValue("$next", (object?)snoozeUntil?.ToUnixTimeMilliseconds() ?? DBNull.Value);
        var id = cmd.Parameters.Add("$id", SqliteType.Integer);
        foreach (var value in ids)
        {
            id.Value = value;
            cmd.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    public void Complete(long id) => SetStage(id,3);
    public void SetStage(long id,int stage)=>ApplyStage(id,stage);
    public void Reopen(long id)=>ApplyStage(id,null);
    private static (long? Stamp,string? Day) CompletionStamp(DateTime day,TimeOnly? time){
        var local=DateTime.SpecifyKind(day.Date+(time?.ToTimeSpan()??TimeSpan.Zero),DateTimeKind.Unspecified);
        if(local>DateTime.Now)throw new ArgumentException("完成日期和时间不能晚于现在。");
        if(!time.HasValue)return (null,Key(local));
        if(TimeZoneInfo.Local.IsInvalidTime(local)||TimeZoneInfo.Local.IsAmbiguousTime(local))
            throw new ArgumentException("当地时钟正在切换，请重新选择时间或留空。");
        return (new DateTimeOffset(local).ToUnixTimeMilliseconds(),null);
    }
    // 更正日期不经过状态切换，避免重新排提醒或派生下一期。单条 UPDATE 同时替换互斥的两列。
    public void ReviseCompletion(long id,DateTime day,TimeOnly? time=null){
        var completion=CompletionStamp(day,time);
        using var db=Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="UPDATE work_item SET finished=$stamp,completed_day=$day WHERE id=$id AND done=1";
        cmd.Parameters.AddWithValue("$id",id);
        cmd.Parameters.AddWithValue("$stamp",(object?)completion.Stamp??DBNull.Value);
        cmd.Parameters.AddWithValue("$day",(object?)completion.Day??DBNull.Value);
        if(cmd.ExecuteNonQuery()!=1)throw new InvalidOperationException("任务已恢复为未完成或已被删除，请刷新列表。");
    }
    public void CompleteAt(long id,DateTime day,TimeOnly? time=null)=>
        ApplyStage(id,3,CompletionStamp(day,time));

    // 勾选、指定时间完成及恢复共用一个事务。恢复保留 successor，避免再次完成时重复生成下一期。
    private void ApplyStage(long id,int? requested,(long? Stamp,string? Day)? completion=null)
    {
        if(requested.HasValue && !States().Any(s=>s.Id==requested && s.Active))throw new ArgumentException("请选择启用中的进度。");
        using var db=Open();
        using var tx=db.BeginTransaction();
        using var cmd=db.CreateCommand();
        cmd.Transaction=tx;
        cmd.Parameters.AddWithValue("$id",id);
        int stage;
        if(requested.HasValue)stage=requested.Value;
        else{
            cmd.CommandText="""
                SELECT coalesce(p.id,0) FROM work_item w
                LEFT JOIN progress p ON p.id=w.previous_stage AND p.active=1 AND p.id<>3
                WHERE w.id=$id AND w.done=1
                """;
            if(cmd.ExecuteScalar() is not long prior)return;
            stage=checked((int)prior);
        }
        cmd.Parameters.AddWithValue("$stage",stage);
        var finished=completion??(DateTimeOffset.Now.ToUnixTimeMilliseconds(),null);
        cmd.Parameters.AddWithValue("$now",(object?)finished.Stamp??DBNull.Value);
        cmd.Parameters.AddWithValue("$day",(object?)finished.Day??DBNull.Value);
        cmd.CommandText="UPDATE work_item SET previous_stage=CASE WHEN $stage=3 THEN stage END,stage=$stage,done=($stage=3),alert=CASE WHEN continuous=1 AND ($stage=3 OR done=1) THEN 0 ELSE alert END,next_ms=CASE WHEN continuous=1 AND ($stage=3 OR done=1) THEN NULL ELSE next_ms END,completed_day=$day,finished=CASE WHEN $stage=3 THEN $now END WHERE id=$id AND stage<>$stage";
        var changed=cmd.ExecuteNonQuery();
        if(changed==0 && completion.HasValue)throw new InvalidOperationException("任务已完成或已不存在，请重新打开详情。");
        if(changed>0 && stage==3){
            cmd.CommandText="SELECT cycle,due_ms FROM work_item WHERE id=$id AND cycle>0 AND successor IS NULL";
            DateTime? next=null;
            using(var r=cmd.ExecuteReader()){
                if(r.Read()){
                    var d=DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(1)).LocalDateTime;
                    next=r.GetInt32(0) switch{1=>d.AddDays(1),2=>d.AddDays(7),_=>d.AddMonths(1)};
                }
            }
            if(next.HasValue){
                cmd.Parameters.AddWithValue("$next",new DateTimeOffset(next.Value).ToUnixTimeMilliseconds());
                cmd.CommandText="""
                    INSERT INTO work_item(title,project,parent,cycle,due_ms,retry_minutes,created_day,continuous)
                    SELECT title,project,parent,cycle,$next,retry_minutes,date('now','localtime'),continuous FROM work_item WHERE id=$id;
                    UPDATE work_item SET successor=last_insert_rowid() WHERE id=$id;
                    """;
                cmd.ExecuteNonQuery();
            }
        }
        tx.Commit();
    }
    public void Plan(long id,DateTime? day)=>Run("UPDATE work_item SET planned=$p1 WHERE id=$p0 AND done=0",id,day is DateTime d?Key(d):null);
    public void Assign(long id,string project) => Run("UPDATE work_item SET project=$p1 WHERE id=$p0",id,project.Trim());
    private void Run(string sql, params object?[] args)
    {
        using var db=Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText=sql;
        for(int i=0;i<args.Length;i++) cmd.Parameters.AddWithValue("$p"+i,args[i]??DBNull.Value);
        cmd.ExecuteNonQuery();
    }
    // SQLite 外键开关属于当前连接，须在开启删除事务前设置。
    private static void EnableAttachmentCascade(SqliteCommand cmd){
        cmd.CommandText="PRAGMA foreign_keys=ON";
        cmd.ExecuteNonQuery();
    }

    public void Delete(long id){
        using var db=Open();
        using var cmd=db.CreateCommand();
        EnableAttachmentCascade(cmd);
        using var tx=db.BeginTransaction();
        cmd.Transaction=tx;
        cmd.Parameters.AddWithValue("$id",id);
        cmd.CommandText="SELECT 1 FROM work_item WHERE id=$id";
        // 陈旧的任务 ID 不能作为清理历史孤立进展的依据。
        if(cmd.ExecuteScalar()==null)return;
        cmd.CommandText="""
            DELETE FROM note_file WHERE entry IN (SELECT id FROM journal WHERE task=$id);
            DELETE FROM journal WHERE task=$id;
            UPDATE work_item SET parent=NULL WHERE parent=$id;
            DELETE FROM work_item WHERE id=$id;
            """;
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    // updatePlan 区分未编辑计划与主动清空。仅改日期的详情保存直接调用 Plan。
    public void SaveTask(long? id,string title,string project,DateTimeOffset? due,long? parent,int cycle,DateTimeOffset? received=null,int? progress=null,int? retryMinutes=null,bool? continuous=null,double? durationHours=null,DateTime? planned=null,bool updatePlan=false)
    {
        if(durationHours is double h && (!double.IsFinite(h)||h<=0))throw new ArgumentException("小时数应大于 0。");
        if(continuous==true && retryMinutes is not (5 or 10 or 30))throw new ArgumentException("请选择持续提醒间隔。");
        if(retryMinutes is <=0)continuous=false;
        if(retryMinutes is not (null or -1 or 0 or 5 or 10 or 30))throw new ArgumentException("请选择有效的提醒间隔。");
        if(title.Trim().Length is 0 or >120) throw new ArgumentException("请输入 1 至 120 字任务名");
        if(cycle is <0 or >3 || (cycle>0 && due==null)) throw new ArgumentException("重复任务需要截止日期");
        if(parent!=null){
            var items=All();
            if(parent==id || items.Single(i=>i.Id==parent).Parent!=null || (id!=null && items.Any(i=>i.Parent==id)))
                throw new ArgumentException("仅支持一级子任务，请选择其他主任务");
        }
        if(progress is int choice && (choice==3 || !States().Any(s=>s.Id==choice && s.Active)))
            throw new ArgumentException("请从可用进度中选择，完成任务请打勾。");
        Run(id==null?"INSERT INTO work_item(title,project,due_ms,parent,cycle,received_ms,stage,retry_minutes,created_day,continuous,duration_hours,planned) VALUES($p0,$p1,$p2,$p3,$p4,$p6,coalesce($p7,0),coalesce($p8,5),date('now','localtime'),coalesce($p9,0),coalesce($p10,48),$p11)":"""
            UPDATE work_item SET title=$p0,project=$p1,due_ms=$p2,parent=$p3,cycle=$p4,received_ms=$p6,stage=CASE WHEN done=0 THEN coalesce($p7,stage) ELSE stage END,
            planned=CASE WHEN done=0 AND $p12 THEN $p11 ELSE planned END,
            retry_minutes=coalesce($p8,retry_minutes),continuous=coalesce($p9,continuous),duration_hours=coalesce($p10,duration_hours),
            alert=CASE WHEN due_ms IS NOT $p2 OR $p8=-1 OR continuous<>coalesce($p9,continuous) THEN 0
                       WHEN alert=2 AND $p8=0 THEN 4 ELSE alert END,
            presented=CASE WHEN due_ms IS NOT $p2 OR $p8=-1 OR continuous<>coalesce($p9,continuous) THEN 0 ELSE presented END,
            next_ms=CASE WHEN due_ms IS NOT $p2 OR $p8=-1 OR continuous<>coalesce($p9,continuous) OR (alert=2 AND $p8=0) THEN NULL
                         WHEN continuous=1 AND alert=5 AND $p8>0 THEN next_ms+($p8-retry_minutes)*120000
                         WHEN alert=2 AND $p8>0 THEN next_ms+($p8-retry_minutes)*60000
                         ELSE next_ms END WHERE id=$p5
            """,title.Trim(),project.Trim(),due?.ToUnixTimeMilliseconds(),parent,cycle,id,received?.ToUnixTimeMilliseconds(),progress,retryMinutes,continuous,durationHours,
            planned is DateTime start?Key(start):null,updatePlan);
    }
    public void Template(string title,string project,int cycle){
        if(string.IsNullOrWhiteSpace(title))throw new ArgumentException("请填写模板标题");
        Run("INSERT OR REPLACE INTO blueprint VALUES($p0,$p1,$p2)",title.Trim(),project.Trim(),cycle);
    }
    public List<(string Title,string Project,int Cycle)> Templates(){
        using var db=Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT title,project,cycle FROM blueprint ORDER BY title";
        using var r=cmd.ExecuteReader();
        List<(string,string,int)> list=[];
        while(r.Read())list.Add((r.GetString(0),r.GetString(1),r.GetInt32(2)));
        return list;
    }
}












