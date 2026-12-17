using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WorkMemo.Core;

namespace WorkMemo.Desktop;

internal static class ProgressMedia
{
    static void CheckPixels(BitmapSource image){
        if(image.PixelWidth<=0 || image.PixelHeight<=0 || (long)image.PixelWidth*image.PixelHeight>32000000 ||
           Math.Max(image.PixelWidth,image.PixelHeight)>16384)throw new InvalidDataException("图片过大，请缩小到 3200 万像素以内。");
    }
    static byte[] Png(BitmapSource image){
        CheckPixels(image);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream=new MemoryStream();
        encoder.Save(stream);
        if(stream.Length>NoteFile.MaxBytes)throw new InvalidDataException("图片超过 20 MB。");
        return stream.ToArray();
    }
    static BitmapSource Decode(byte[] data){
        using var stream=new MemoryStream(data,false);
        var options=BitmapCreateOptions.IgnoreColorProfile;
        BitmapDecoder decoder=data.AsSpan().StartsWith(new byte[]{137,80,78,71,13,10,26,10})
            ?new PngBitmapDecoder(stream,options,BitmapCacheOption.OnDemand)
            :data.AsSpan().StartsWith(new byte[]{255,216,255})?new JpegBitmapDecoder(stream,options,BitmapCacheOption.OnDemand)
            :throw new InvalidDataException("请选择有效的 PNG 或 JPG 图片。");
        var frame=decoder.Frames[0];
        CheckPixels(frame);
        var result=new WriteableBitmap(frame);
        result.Freeze();
        return result;
    }
    static NoteFile Picture(string name,byte[] bytes,BitmapSource image){
        CheckPixels(image);
        double scale=Math.Min(1,160d/Math.Max(image.PixelWidth,image.PixelHeight));
        var thumbnail=Png(new TransformedBitmap(image,new ScaleTransform(scale,scale)));
        return new(0,name,bytes.Length,thumbnail,bytes);
    }
    internal static NoteFile Screenshot(BitmapSource image)=>Picture("截图.png",Png(image),image);
    internal static NoteFile Import(string path){
        return CheckOriginal(path,Path.GetFileName(path),null);
    }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct FileInformation {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created,Accessed,Written;
        public uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
    }
    [System.Runtime.InteropServices.DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle,out FileInformation info);

    // 添加时只验证并记录路径。点击时重新验证每层目录与当前文件，避免沿用旧检查结果。
    static NoteFile CheckOriginal(string path,string name,Action<ProcessStartInfo>? launch){
        NoteFile.ValidateName(name);
        if(path.Length<4 || !char.IsAsciiLetter(path[0]) || path[1]!=':' || path[2]!='\\' ||
           path.Contains('/') || path[3..].Contains(':') || Path.GetFileName(path)!=name || Path.GetFullPath(path)!=path)
            throw new IOException("仅支持本地磁盘上的普通文件。");
        string root=path[..3];
        if(new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException("原磁盘不可用或不是本地磁盘。");
        try{
            string current=root;
            foreach(string part in path[3..].Split('\\')){
                if(part.Length==0 || part.EndsWith('.') || part.EndsWith(' ') || part.IndexOfAny(Path.GetInvalidFileNameChars())>=0 ||
                   System.Text.RegularExpressions.Regex.IsMatch(part,@"(?i)^(con|aux|prn|nul|com[0-9¹²³]|lpt[0-9¹²³]) *(?:\.|$)"))
                    throw new IOException("原路径包含无效名称。");
                current=Path.Combine(current,part);
                var attrs=File.GetAttributes(current);
                if((attrs & (FileAttributes.ReparsePoint|FileAttributes.Offline|FileAttributes.Device))!=0 ||
                   attrs.HasFlag(FileAttributes.Directory)!=(current!=path))
                    throw new IOException("路径包含链接、离线文件或非普通文件，无法打开。");
            }
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(!GetFileInformationByHandle(stream.SafeFileHandle,out var metadata) || metadata.Links!=1)
                throw new IOException("无法确认文件来源或文件存在硬链接，请选择普通文件。");
            if(stream.Length is <=0 or >NoteFile.MaxBytes)throw new IOException("文件为空或超过 20 MB。");
            Span<byte> header=stackalloc byte[(int)Math.Min(256,stream.Length)];
            stream.ReadExactly(header);
            if(header.StartsWith("MZ"u8) || header.StartsWith("#!"u8) ||
               header.StartsWith(new byte[]{76,0,0,0,1,20,2,0}) ||
               System.Text.Encoding.ASCII.GetString(header).TrimStart().StartsWith("[InternetShortcut]",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("不支持程序、脚本或快捷方式。");
            if(NoteFile.PictureExtensions.Contains(Path.GetExtension(name),StringComparer.OrdinalIgnoreCase)){
                stream.Position=0;
                var bytes=new byte[(int)stream.Length];
                stream.ReadExactly(bytes);
                Decode(bytes);
            }
            // Keep the file read-locked until the shell receives the validated path.
            launch?.Invoke(new ProcessStartInfo(path){UseShellExecute=true,Verb="open"});
            return new(0,name,(int)stream.Length,null,OriginalPath:path);
        }catch(IOException ex) when(ex is FileNotFoundException or DirectoryNotFoundException){
            throw new IOException($"路径不存在，文件可能已移动或删除。\n{path}",ex);
        }catch(IOException ex) when((ex.HResult & 0xffff) is 32 or 33){
            throw new IOException($"原文件正被占用，请关闭占用它的程序后重试。\n{path}",ex);
        }catch(UnauthorizedAccessException ex){
            throw new IOException($"没有权限读取原文件。\n{path}",ex);
        }catch(System.ComponentModel.Win32Exception ex){
            throw new IOException($"Windows 无法打开原文件，请检查默认程序和访问权限。\n{path}\n{ex.Message}",ex);
        }
    }
    internal static Button Tile(Window owner,ReminderStore store,NoteFile file){
        var panel=new StackPanel();
        if(file.Thumbnail!=null){
            try{panel.Children.Add(new Image{Source=Decode(file.Thumbnail),Width=116,Height=64,Stretch=Stretch.Uniform});}
            catch(Exception){panel.Children.Add(new TextBlock{Text="图片预览不可用"});}
        }
        panel.Children.Add(new TextBlock{Text=(file.OriginalPath==null?"存档 · ":"原件 · ")+file.Name,MaxWidth=155,TextTrimming=TextTrimming.CharacterEllipsis,FontSize=12});
        var button=new Button{Content=panel,VerticalAlignment=VerticalAlignment.Top,ToolTip=file.OriginalPath??$"{file.Name} · {Math.Ceiling(file.Size/1024d)} KB · 点击查看",Padding=new Thickness(6),Margin=new Thickness(0,4,5,3)};
        button.Click+=(_,_)=>{
            try{View(owner,store,file);}
            catch(Exception ex){if(SmokeError!=null)SmokeError(ex.Message);else MessageBox.Show(owner,ex.Message,"附件未能打开");}
        };
        return button;
    }
    internal static Action<ProcessStartInfo>? SmokeLaunch;
    internal static Action<string>? SmokeError;
    internal static void View(Window owner,ReminderStore store,NoteFile file){
        NoteFile.ValidateName(file.Name);
        if(file.OriginalPath is string path){
            CheckOriginal(path,file.Name,SmokeLaunch??(info=>Process.Start(info)?.Dispose()));
            return;
        }
        var bytes=file.Content??store.FileContent(file.Id);
        var ext=Path.GetExtension(file.Name).ToLowerInvariant();
        var viewer=new Window{Owner=owner,ShowInTaskbar=false,ShowActivated=owner.ShowActivated,Opacity=owner.Opacity,Title=file.Name,
            Width=Math.Min(840,SystemParameters.WorkArea.Width*.85),Height=Math.Min(620,SystemParameters.WorkArea.Height*.85),
            WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Brushes.White};
        var panel=new DockPanel{Margin=new Thickness(14)};
        viewer.Content=panel;
        var tools=new WrapPanel{Margin=new Thickness(0,8,0,0)};
        DockPanel.SetDock(tools,Dock.Bottom);panel.Children.Add(tools);
        void Export(bool launch){
            try{
                var save=new Microsoft.Win32.SaveFileDialog{FileName=file.Name,Filter=$"文件 (*{ext})|*{ext}",DefaultExt=ext,AddExtension=true,Title=launch?"保存副本并打开":"另存副本"};
                if(save.ShowDialog(viewer)!=true)return;
                if(!String.Equals(Path.GetExtension(save.FileName),ext,StringComparison.OrdinalIgnoreCase))throw new IOException("请保留原文件扩展名。");
                using(var output=new FileStream(save.FileName,FileMode.CreateNew,FileAccess.Write))output.Write(bytes);
                if(launch)Process.Start(new ProcessStartInfo(save.FileName){UseShellExecute=true,Verb="open"});
            }catch(Exception ex){MessageBox.Show(viewer,ex.Message,"请检查文件名或选择新的保存位置");}
        }
        var saveButton=new Button{Content="另存副本"};
        saveButton.Click+=(_,_)=>Export(false);tools.Children.Add(saveButton);
        if(file.Thumbnail!=null){
            var image=new Image{Source=Decode(bytes),Stretch=Stretch.Uniform};
            var scroll=new ScrollViewer{Content=image,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled};
            var zoom=new Button{Content="原始大小",Margin=new Thickness(6,0,0,0)};
            zoom.Click+=(_,_)=>{
                bool full=image.Stretch==Stretch.Uniform;
                image.Stretch=full?Stretch.None:Stretch.Uniform;
                scroll.HorizontalScrollBarVisibility=scroll.VerticalScrollBarVisibility=full?ScrollBarVisibility.Auto:ScrollBarVisibility.Disabled;
                zoom.Content=full?"适应窗口":"原始大小";
            };
            tools.Children.Add(zoom);panel.Children.Add(scroll);
        }else if((ext is ".txt" or ".log" or ".md" or ".csv" or ".json") && bytes.Length<=1024*1024){
            panel.Children.Add(new TextBox{Text=System.Text.Encoding.UTF8.GetString(bytes),IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        }else{
            viewer.Height=210;viewer.Width=Math.Min(viewer.Width,520);
            panel.Children.Add(new TextBlock{Text=$"{file.Name}   {Math.Ceiling(bytes.Length/1024d)} KB\n\n仅打开来源可信的文件。对副本的修改不会写回进展。",TextWrapping=TextWrapping.Wrap});
            if(ext is ".pdf" or ".docx" or ".xlsx" or ".pptx" or ".doc" or ".xls" or ".ppt" or ".odt" or ".ods" or ".vsdx"){
                var open=new Button{Content="保存副本并打开",Margin=new Thickness(8,0,0,0)};
                open.Click+=(_,_)=>Export(true);tools.Children.Add(open);
            }
        }
        viewer.ShowDialog();
    }
}

