using Microsoft.Data.Sqlite;
namespace WorkMemo.Core;
public sealed partial class ReminderStore
{
    private string Folder=>Path.Combine(Path.GetDirectoryName(Path.GetFullPath(new SqliteConnectionStringBuilder(_connectionString).DataSource))!,"Backups");
    public string[] Backups()=>Directory.Exists(Folder)?Directory.GetFiles(Folder,"WorkMemo-*.db").OrderDescending().ToArray():[];
    // 在线复制先写临时文件，完整写入版本标识后再改名，恢复列表不会看到半成品。
    public void Backup(bool daily=false){
        Directory.CreateDirectory(Folder);
        var prefix="WorkMemo-"+DateTime.Now.ToString("yyyyMMdd");
        if(daily && Backups().Any(p=>Path.GetFileName(p).StartsWith(prefix)))return;
        var path=Path.Combine(Folder,prefix+DateTime.Now.ToString("-HHmmss-fffffff")+".db");
        using(var db=Open())
        using(var copy=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path+".partial",Pooling=false}.ToString())){
            copy.Open();
            db.BackupDatabase(copy);
            using var cmd=copy.CreateCommand();
            cmd.CommandText="PRAGMA application_id=123450987;PRAGMA user_version=3;";
            cmd.ExecuteNonQuery();
        }
        File.Move(path+".partial",path);
    }
    // 先核验选中备份并保存当前库快照。覆盖后复用启动迁移，兼容旧表结构。
    public void Restore(string path){
        if(!Backups().Contains(path))throw new InvalidDataException("请选择现有备份");
        using var copy=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false,Mode=SqliteOpenMode.ReadOnly}.ToString());
        copy.Open();
        using var cmd=copy.CreateCommand();
        cmd.CommandText="PRAGMA application_id";
        if(Convert.ToInt64(cmd.ExecuteScalar())!=123450987)throw new InvalidDataException("备份标识错误");
        cmd.CommandText="PRAGMA user_version";
        if(Convert.ToInt64(cmd.ExecuteScalar())!=3)throw new InvalidDataException("备份版本不兼容");
        cmd.CommandText="PRAGMA integrity_check";
        if((string?)cmd.ExecuteScalar()!="ok")throw new InvalidDataException("备份损坏");
        cmd.CommandText="SELECT stage,cycle,successor,finished,alert,parent FROM work_item LIMIT 0;SELECT note FROM journal LIMIT 0;SELECT cycle FROM blueprint LIMIT 0";
        cmd.ExecuteNonQuery();
        Backup();
        using var db=Open();
        copy.BackupDatabase(db);
        _=new ReminderStore(new SqliteConnectionStringBuilder(_connectionString).DataSource);
    }
}
