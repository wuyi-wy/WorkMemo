using System.Text;
namespace WorkMemo.Core;

public enum SummaryPeriod { Week, Month, Custom }
public sealed record Entry(long Id, DateTime Day, string Project, long? TaskId,string Title,string Note)
{
    public override string ToString() => $"{Day:MM-dd}  [{Project}] {Title}  {Note}";
}

public sealed partial class ReminderStore
{
    private static string Key(DateTime day)=>day.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
    public void Write(DateTime day,string project,long? task,string note)
    {
        if(string.IsNullOrWhiteSpace(note)) throw new ArgumentException("请输入日志内容。");
        var item=task==null?null:All().Single(i=>i.Id==task);
        Run("INSERT INTO journal(day,project,task,title,note) VALUES($p0,$p1,$p2,$p3,$p4)",
            Key(day),item?.Project??project.Trim(),task,item?.Title??"",note);
    }
    public void EditProgress(long taskId,long entryId,string note)
    {
        if(string.IsNullOrWhiteSpace(note))throw new ArgumentException("请输入进展内容。");
        using var db=Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="UPDATE journal SET note=$note WHERE id=$id AND task=$task";
        cmd.Parameters.AddWithValue("$id",entryId);
        cmd.Parameters.AddWithValue("$task",taskId);
        cmd.Parameters.AddWithValue("$note",note);
        if(cmd.ExecuteNonQuery()!=1)throw new InvalidOperationException("进展不存在或已不属于当前任务。");
    }
    public List<Entry> Read(DateTime day,int days=1)
    {
        using var db=Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT id,day,project,task,title,note FROM journal WHERE day >= $from AND day <= $to ORDER BY day,id";
        cmd.Parameters.AddWithValue("$from",Key(day));
        cmd.Parameters.AddWithValue("$to",Key(day.AddDays(days-1)));
        return Entries(cmd);
    }
    public List<Entry> TaskEntries(long id)
    {
        using var db=Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT id,day,project,task,title,note FROM journal WHERE task=$id ORDER BY day DESC,id DESC";
        cmd.Parameters.AddWithValue("$id",id);
        return Entries(cmd);
    }
    private static List<Entry> Entries(Microsoft.Data.Sqlite.SqliteCommand cmd)
    {
        using var r=cmd.ExecuteReader();
        List<Entry> entries=[];
        while(r.Read()) entries.Add(new(r.GetInt64(0),DateTime.ParseExact(r.GetString(1),"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture),
            r.GetString(2),r.IsDBNull(3)?null:r.GetInt64(3),r.GetString(4),r.GetString(5)));
        return entries;
    }
    public static (DateTime Start,DateTime End) Period(DateTime day,bool month=false)
    {
        var start=month?new DateTime(day.Year,day.Month,1):day.Date.AddDays(-(((int)day.DayOfWeek+6)%7));
        int days=month?DateTime.DaysInMonth(day.Year,day.Month):7;
        return (start,start.AddDays(Math.Min(days-1,(DateTime.MaxValue.Date-start).Days)));
    }
    public string Report(DateTime day)
    {
        var range=Period(day);
        return Summary(range.Start,range.End,SummaryPeriod.Week);
    }
    public string Summary(DateTime start,DateTime end,SummaryPeriod period)
    {
        start=start.Date;end=end.Date;
        if(start>end)throw new ArgumentException("开始日期不能晚于结束日期。");
        string scope=period switch{SummaryPeriod.Week=>"本周",SummaryPeriod.Month=>"本月",_=>"自定义"};
        var b=new StringBuilder($"{scope}总结  {start:yyyy-MM-dd} 至 {end:yyyy-MM-dd}\n");
        var items=All();
        // 用实际空格缩进，保证粘贴到纯文本后仍能看出日期、任务和进展的层次。
        const string indentUnit="    ";
        const string progressIndent=indentUnit+indentUnit;
        void Numbered(int number,string text){
            var prefix=$"{indentUnit}{number}. ";
            Body(text,prefix,new string(' ',prefix.Length));
        }
        static string ProjectPrefix(string project)=>string.IsNullOrWhiteSpace(project)?"":$"[{project.Trim()}] ";
        string Label(WorkItem i)=>ProjectPrefix(i.Project)+i.Title;
        var completed=items.Where(i=>i.Done && i.CompletionDate>=start && i.CompletionDate<=end)
            .OrderBy(i=>i.CompletedAt).ThenBy(i=>i.Id).ToLookup(i=>i.CompletionDate!.Value);
        // 完成按实际完成日，进展按原记录日。仅附件进展不生成空的总结条目。
        var entries=Read(start,(end-start).Days+1).Where(e=>!string.IsNullOrWhiteSpace(e.Note)).ToLookup(e=>e.Day);
        var days=completed.Select(g=>g.Key).Union(entries.Select(g=>g.Key)).Order().ToArray();
        if(days.Length==0)b.AppendLine().AppendLine("期间暂无完成事项或工作记录。");
        void Body(string note,string prefix,string indent){
            b.Append(prefix).AppendLine(note.ReplaceLineEndings(Environment.NewLine+indent));
        }
        foreach(var day in days){
            b.AppendLine().AppendLine($"{day:yyyy年M月d日}  周{"日一二三四五六"[(int)day.DayOfWeek]}");
            int number=0;
            var byTask=entries[day].ToLookup(e=>e.TaskId);
            var shown=new HashSet<long>();
            void TaskLine(long id,string title,bool done){
                shown.Add(id);
                Numbered(++number,title+(done?"  ✓ 已完成":""));
                foreach(var e in byTask[id])Body(e.Note,progressIndent+"- ",progressIndent+"  ");
            }
            foreach(var task in completed[day])TaskLine(task.Id,Label(task),true);
            foreach(var e in entries[day]){
                var project=ProjectPrefix(e.Project);
                if(e.TaskId is long id){
                    if(!shown.Contains(id))TaskLine(id,project+e.Title,false);
                }else{
                    Numbered(++number,project+(e.Title==""?"":e.Title+"  ")+e.Note);
                }
            }
        }
        // 日期范围只约束上面的历史。这里列生成时仍未完成的任务，每项只写一行，不重复进展正文。
        b.AppendLine().AppendLine("当前待办（未完成）");
        var now=DateTimeOffset.Now;
        var states=States().ToDictionary(s=>s.Id,s=>s.ToString());
        int pendingCount=0;
        foreach(var item in items.Where(i=>!i.Done).OrderBy(i=>i.PendingOrder(now))){
            var state=states.GetValueOrDefault(item.Stage,"未完成");
            // 默认计划日与录入日相同，不能据此推断用户指定了日期。
            var plan=item.Planned is DateTime startDay && startDay!=item.CreatedDay
                ?$" · 计划开始 {startDay:yyyy-MM-dd}":"";
            var due=item.Due is DateTimeOffset deadline?$" · 截止 {deadline.LocalDateTime:yyyy-MM-dd HH:mm}":"";
            Numbered(++pendingCount,$"{Label(item)}  ·  {state}{plan}{due}");
        }
        if(pendingCount==0)b.AppendLine("暂无待办。");
        return b.ToString();
    }
}










