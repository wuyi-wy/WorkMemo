using Microsoft.Data.Sqlite;
namespace WorkMemo.Core;

public sealed record NoteFile(long Id,string Name,int Size,byte[]? Thumbnail,byte[]? Content=null,string? OriginalPath=null)
{
    public const int MaxBytes=20*1024*1024;
    public static void ValidateName(string name){
        if(string.IsNullOrWhiteSpace(name) || name.Length>220 || Path.GetFileName(name)!=name ||
           name.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || name.Any(c=>char.IsControl(c)||char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format) ||
           !Allowed.Contains(Path.GetExtension(name)))throw new ArgumentException("请选择 PNG、JPG、PDF、常用文档、文本、数据文件或 ZIP。不能添加程序、脚本或快捷方式。");
    }
    // 选择器与保存校验共用扩展名。选图范围也用于判断原件是否需要图像解码。
    public static IReadOnlyList<string> PictureExtensions {get;}=Array.AsReadOnly(new[]{".png",".jpg",".jpeg"});
    public static IReadOnlyList<string> AttachmentExtensions {get;}=Array.AsReadOnly<string>([
        ".pdf",".docx",".xlsx",".pptx",".txt",".csv",".log",..PictureExtensions,
        ".zip",".7z",".dat",".bin",".doc",".xls",".ppt",".md",".json",".xml",".dwg",".dxf",".step",".stp",".vsdx",".odt",".ods"
    ]);
    static readonly HashSet<string> Allowed=new(AttachmentExtensions,StringComparer.OrdinalIgnoreCase);
    public static void Validate(IReadOnlyList<NoteFile> files){
        if(files.Count>10 || files.Sum(f=>(long)f.Size)>50*1024*1024)throw new ArgumentException("每条进展最多 10 个文件，合计不超过 50 MB。");
        foreach(var f in files){
            ValidateName(f.Name);
            if(f.OriginalPath is string path && (!Path.IsPathFullyQualified(path) || Path.GetFileName(path)!=f.Name || f.Content!=null || f.Thumbnail!=null))
                throw new ArgumentException("附件路径或文件名不正确。");
            if(f.Size is <=0 or >MaxBytes || (f.Id==0 && f.OriginalPath==null && f.Content?.Length!=f.Size) || f.Thumbnail?.Length>256*1024)
                throw new ArgumentException("文件不能为空，单个文件最多 20 MB。");
        }
    }
}

public sealed partial class ReminderStore
{
    public List<NoteFile> FilesFor(long entry){
        using var db=Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT id,name,coalesce(original_size,length(content)),thumb,original_path FROM note_file WHERE entry=$id ORDER BY id";
        cmd.Parameters.AddWithValue("$id",entry);
        using var r=cmd.ExecuteReader();
        var files=new List<NoteFile>();
        while(r.Read())files.Add(new(r.GetInt64(0),r.GetString(1),r.GetInt32(2),r.IsDBNull(3)?null:(byte[])r[3],OriginalPath:r.IsDBNull(4)?null:r.GetString(4)));
        return files;
    }
    public byte[] FileContent(long id){
        using var db=Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT content FROM note_file WHERE id=$id AND original_path IS NULL AND length(content) BETWEEN 1 AND 20971520";
        cmd.Parameters.AddWithValue("$id",id);
        return cmd.ExecuteScalar() as byte[]??throw new InvalidDataException("找不到此附件或文件大小异常。");
    }
    public void DeleteProgress(long task,long entry){
        using var db=Open();
        using var cmd=db.CreateCommand();
        EnableAttachmentCascade(cmd);
        cmd.CommandText="DELETE FROM journal WHERE id=$entry AND task=$task";
        cmd.Parameters.AddWithValue("$entry",entry);
        cmd.Parameters.AddWithValue("$task",task);
        if(cmd.ExecuteNonQuery()!=1)throw new InvalidOperationException("进展不存在或已不属于当前任务。");
    }
    // 编辑时只接收属于当前进展的旧附件 ID。正文、新增和移除在一个事务中提交。
    public long SaveProgress(long task,long? entry,string note,IReadOnlyList<NoteFile> files){
        NoteFile.Validate(files);
        if(files.Count==0 && string.IsNullOrWhiteSpace(note))throw new ArgumentException(
            entry==null?"请填写进展，或添加截图、附件。":"进展不能为空。要删除整条进展，请取消编辑后点击该条旁的「删除」。");
        using var db=Open();
        using var tx=db.BeginTransaction();
        using var cmd=db.CreateCommand();
        cmd.Transaction=tx;
        cmd.Parameters.AddWithValue("$task",task);
        cmd.Parameters.AddWithValue("$note",note);
        if(entry==null){
            cmd.CommandText="INSERT INTO journal(day,project,task,title,note) SELECT date('now','localtime'),project,id,title,$note FROM work_item WHERE id=$task RETURNING id";
            entry=cmd.ExecuteScalar() as long? ?? throw new InvalidOperationException("任务不存在。");
        }else{
            cmd.Parameters.AddWithValue("$entry",entry.Value);
            cmd.CommandText="UPDATE journal SET note=$note WHERE id=$entry AND task=$task";
            if(cmd.ExecuteNonQuery()!=1)throw new InvalidOperationException("原进展不存在。");
        }
        cmd.Parameters.Clear();
        cmd.Parameters.AddWithValue("$entry",entry.Value);
        var retained=files.Where(f=>f.Id!=0).Select(f=>f.Id).ToHashSet();
        cmd.CommandText="SELECT id FROM note_file WHERE entry=$entry";
        List<long> old=[];
        using(var r=cmd.ExecuteReader())while(r.Read())old.Add(r.GetInt64(0));
        if(!retained.IsSubsetOf(old))throw new InvalidOperationException("附件已变更，请重新打开。");
        foreach(var id in old.Except(retained)){
            cmd.CommandText="DELETE FROM note_file WHERE entry=$entry AND id=$id";
            cmd.Parameters.AddWithValue("$id",id);cmd.ExecuteNonQuery();cmd.Parameters.RemoveAt("$id");
        }
        foreach(var file in files.Where(f=>f.Id==0)){
            cmd.Parameters.Clear();
            cmd.CommandText="INSERT INTO note_file(entry,name,content,thumb,original_path,original_size) VALUES($entry,$name,$content,$thumb,$path,$size)";
            cmd.Parameters.AddWithValue("$entry",entry.Value);
            cmd.Parameters.AddWithValue("$name",file.Name);
            // 旧表要求内容非空。原路径链接只写固定占位字节，读取时按 original_path 区分。
            cmd.Parameters.AddWithValue("$content",file.Content??new byte[]{0});
            cmd.Parameters.AddWithValue("$path",(object?)file.OriginalPath??DBNull.Value);
            cmd.Parameters.AddWithValue("$size",file.OriginalPath==null?DBNull.Value:file.Size);
            cmd.Parameters.AddWithValue("$thumb",(object?)file.Thumbnail??DBNull.Value);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        return entry.Value;
    }
}
