using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using WorkMemo.Core;
namespace WorkMemo.Desktop;

public partial class CompletionWindow:Window
{
    readonly ReminderStore store;
    readonly WorkItem? existing;
    bool invalid;
    public long SavedId {get;private set;}
    public DateTime SavedDay {get;private set;}
    public CompletionWindow(ReminderStore store,string title,WorkItem? existing=null){
        InitializeComponent();
        this.store=store;
        this.existing=existing;
        if(existing is {Done:true}){
            Title=Heading.Text="修改完成时间";
            Confirm.Content="保存修改";
            Clock.Text=existing.CompletedAt?.ToString("HH:mm",CultureInfo.InvariantCulture)??"";
        }else if(existing!=null){
            Title="按指定时间完成";
            Heading.Text="完成当前任务";
            Confirm.Content="确认完成";
        }
        Subject.Text=title;
        Subject.ToolTip=title;
        Loaded+=(_,_)=>{if(ShowActivated)Day.Focus();};
        Day.SelectedDateChanged+=(_,_)=>{invalid=false;Error.Text="";};
        Day.SelectedDate=existing?.CompletionDate??DateTime.Today;
        MaxWidth=SystemParameters.WorkArea.Width*0.94;
    }
    void InvalidDate(object? sender,DatePickerDateValidationErrorEventArgs e){
        e.ThrowException=false;invalid=true;Error.Text="日期无效，请用日历重新选择。";
    }
    void Pick(object sender,RoutedEventArgs e){
        Day.SelectedDate=DateTime.Today.AddDays(int.Parse((string)((Button)sender).Tag));
        invalid=false;Error.Text="";
    }
    void Save(object sender,RoutedEventArgs e){
        if(invalid || Day.SelectedDate is not DateTime day){
            Error.Text="请选择有效的完成日期。";return;
        }
        TimeOnly? time=null;
        if(!string.IsNullOrWhiteSpace(Clock.Text)){
            if(!TimeOnly.TryParseExact(Clock.Text.Trim(),"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var value)){
                Error.Text="请输入 00:00 至 23:59 之间的时间，或留空。";return;
            }
            time=value;
        }
        try{
            if(existing is WorkItem item){
                if(item.Done)store.ReviseCompletion(item.Id,day,time);
                else store.CompleteAt(item.Id,day,time);
                SavedId=item.Id;
            }else SavedId=store.RecordCompleted(Subject.Text,day,time);
            SavedDay=day.Date;
        }catch(Exception ex){Error.Text=ex.Message;return;}
        DialogResult=true;
    }
}
