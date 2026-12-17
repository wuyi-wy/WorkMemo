using System;
using System.Windows;
using System.Collections.Generic;
using System.Windows.Controls;
using System.Windows.Input;
using System.Linq;
using WorkMemo.Core;
namespace WorkMemo.Desktop;
public partial class ProgressNote:Window
{
    readonly ReminderStore store;
    readonly long taskId;
    readonly long? entryId;
    public ProgressNote(ReminderStore store,WorkItem item,Entry? entry=null){
        InitializeComponent();
        this.store=store;
        taskId=item.Id;
        if(entry!=null){
            Title="编辑进展";
            entryId=entry.Id;
            Note.Text=entry.Note;
            pending.AddRange(store.FilesFor(entry.Id));RenderFiles();
        }
        TaskName.Text=item.Title;
        TaskName.ToolTip=item.Title;
        PreviewKeyDown+=(_,e)=>{
            if(e.Key!=Key.V || Keyboard.Modifiers!=ModifierKeys.Control)return;
            try{if(Clipboard.ContainsImage()){e.Handled=true;PasteImage(this,e);}}
            catch(Exception ex){Error.Text=ex.Message;}
        };
        Loaded+=(_,_)=>{if(ShowActivated)Note.Focus();};
    }
    readonly List<NoteFile> pending=[];
    internal void AddFiles(IEnumerable<NoteFile> additions){
        var next=pending.ToList();
        foreach(var file in additions){
            next.Add(file);
            NoteFile.Validate(next);
        }
        pending.Clear();pending.AddRange(next);
        RenderFiles();
    }
    void RenderFiles(){
        AttachmentRow.MaxHeight=pending.Count==0?135:240;
        Tiles.Children.Clear();
        foreach(var file in pending){
            var row=new StackPanel{Orientation=Orientation.Horizontal};
            row.Children.Add(ProgressMedia.Tile(this,store,file));
            var remove=new Button{Content="移除",Padding=new Thickness(4),FontSize=12,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,10,0)};
            remove.Click+=(_,_)=>{pending.Remove(file);RenderFiles();};
            row.Children.Add(remove);
            Tiles.Children.Add(row);
        }
    }
    internal Func<bool,string[]>? SmokePicker;
    internal System.Windows.Media.Imaging.BitmapSource? SmokeImage;
    void PasteImage(object sender,RoutedEventArgs e){
        Error.Text="";
        try{AddFiles([ProgressMedia.Screenshot(SmokeImage??Clipboard.GetImage()??throw new InvalidOperationException("剪贴板中没有图片。"))]);}
        catch(Exception ex){Error.Text=ex.Message;}
    }
    void ChoosePicture(object sender,RoutedEventArgs e)=>Pick(true);
    void ChooseFile(object sender,RoutedEventArgs e)=>Pick(false);
    void Pick(bool pictures){
        Error.Text="";
        var extensions=pictures?NoteFile.PictureExtensions:NoteFile.AttachmentExtensions;
        var dialog=new Microsoft.Win32.OpenFileDialog{Multiselect=true,DereferenceLinks=false,
            Filter=(pictures?"图片|":"常用附件|")+string.Join(";",extensions.Select(ext=>"*"+ext))};
        try{
            var paths=SmokePicker!=null?SmokePicker(pictures):dialog.ShowDialog(this)==true?dialog.FileNames:[];
            AddFiles(paths.Select(ProgressMedia.Import));
        }
        catch(Exception ex){Error.Text=ex.Message;}
    }
    void Save(object sender,RoutedEventArgs e){
        try{store.SaveProgress(taskId,entryId,Note.Text,pending);}
        catch(Exception ex){Error.Text=ex.Message;return;}
        DialogResult=true;
    }
}



