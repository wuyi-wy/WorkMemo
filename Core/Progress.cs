namespace WorkMemo.Core;

public sealed record ProgressState(int Id,string Name,bool Active=true){
    // 这两个 ID 也参与任务完成与恢复，不能靠改名或停用改变其含义。
    public bool Fixed=>Id is 0 or 3;
    public override string ToString()=>Active?Name:Name+"（已停用）";
}

public sealed partial class ReminderStore
{
    public List<ProgressState> States(){
        using var db=Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT id,name,active FROM progress ORDER BY position,id";
        using var rows=cmd.ExecuteReader();
        List<ProgressState> result=[];
        while(rows.Read())result.Add(new(rows.GetInt32(0),rows.GetString(1),rows.GetBoolean(2)));
        return result;
    }

    public void NameState(int? id,string name){
        name=name.Trim();
        if(name.Length is 0 or >16 || name.Any(char.IsControl))
            throw new ArgumentException("名称需为 1 至 16 个字符。");
        if(id is 0 or 3 || new[]{"逾期","超期","临期","到期","超时","截止","收集箱","全部未完成","未开始","未完成","已完成"}.Any(name.Contains))
            throw new ArgumentException("请填写工作进度，期限风险由系统计算，起始和完成状态固定。");
        if(States().Any(s=>s.Id!=id && string.Equals(s.Name,name,StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("已有同名进度，请换个名称。");
        if(id==null)Run("INSERT INTO progress(name,position) SELECT $p0,max(position)+1 FROM progress",name);
        else Run("UPDATE progress SET name=$p0 WHERE id=$p1",name,id);
    }
    public void EnableState(int id,bool enabled){
        if(id is 0 or 3)throw new ArgumentException("起始和完成状态不能停用。");
        Run("UPDATE progress SET active=$p1 WHERE id=$p0",id,enabled);
    }
    public void MoveState(int id,int step){
        var list=States();
        var index=list.FindIndex(s=>s.Id==id);
        var next=index+step;
        if(index<0 || next<0 || next>=list.Count)return;
        (list[index],list[next])=(list[next],list[index]);
        using var db=Open();
        using var tx=db.BeginTransaction();
        using var cmd=db.CreateCommand();
        cmd.Transaction=tx;
        cmd.CommandText="UPDATE progress SET position=$pos WHERE id=$id";
        for(int i=0;i<list.Count;i++){
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$pos",i);
            cmd.Parameters.AddWithValue("$id",list[i].Id);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }
}

