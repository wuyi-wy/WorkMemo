using System;
using System.Windows;
using WorkMemo.Core;
namespace WorkMemo.Desktop;
public partial class JournalWindow:Window
{
    private readonly ReminderStore store;
    public JournalWindow(ReminderStore store)
    {
        InitializeComponent();
        this.store=store;
        var range=ReminderStore.Period(DateTime.Today);
        FromDay.SelectedDate=range.Start;ToDay.SelectedDate=range.End;
        FromDay.SelectedDateChanged+=(_,_)=>Attempt(Refresh);
        ToDay.SelectedDateChanged+=(_,_)=>Attempt(Refresh);
        Refresh();
    }
    SummaryPeriod scope;
    private void Choose(object sender,RoutedEventArgs e){
        scope=sender==Month?SummaryPeriod.Month:sender==Custom?SummaryPeriod.Custom:SummaryPeriod.Week;
        Attempt(Refresh);
    }
    private void Refresh(){
        // 先清掉旧预览并禁用复制，日期无效时不能误复制上一次的结果。
        Hint.Text="";Weekly.Clear();RangeLabel.Text="";CopySummary.IsEnabled=false;
        var selected=scope==SummaryPeriod.Month?Month:scope==SummaryPeriod.Custom?Custom:Week;
        foreach(var button in new[]{Week,Month,Custom})
            button.Style=(Style)FindResource(button==selected?(object)"Primary":typeof(System.Windows.Controls.Button));
        RangeFields.Visibility=selected==Custom?Visibility.Visible:Visibility.Collapsed;
        var (start,end)=ReminderStore.Period(DateTime.Today,selected==Month);
        if(selected==Custom){
            start=FromDay.SelectedDate??throw new ArgumentException("请选择开始日期。");
            end=ToDay.SelectedDate??throw new ArgumentException("请选择结束日期。");
        }
        Weekly.Text=store.Summary(start,end,scope);
        RangeLabel.Text=$"{start:yyyy-MM-dd}  至  {end:yyyy-MM-dd}";
        CopySummary.IsEnabled=true;
    }
    private void Attempt(Action action){
        Hint.Text="";
        try{action();}catch(Exception ex){Hint.Text=ex.Message;}
    }
    // 自测只替换写入目标，仍从复制按钮读取屏幕上的原文，不重新生成总结。
    internal Action<string> WriteClipboard {get;set;}=Clipboard.SetText;
    private void Copy(object sender,RoutedEventArgs e)=>Attempt(()=>{
        if(!CopySummary.IsEnabled || Weekly.Text.Length==0)return;
        WriteClipboard(Weekly.Text);
        Hint.Text="工作总结已复制";
    });
}





