using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using WorkMemo.Core;
namespace WorkMemo.Desktop;
public partial class StateManager:Window
{
    readonly ReminderStore store;
    ProgressState? Current=>Rows.SelectedItem as ProgressState;
    public StateManager(ReminderStore store){
        InitializeComponent();this.store=store;Reload(1);
    }
    void Reload(int id){
        var list=store.States();Rows.ItemsSource=list;
        Rows.SelectedItem=list.First(s=>s.Id==id);
        Rows.ScrollIntoView(Rows.SelectedItem);
    }
    void SelectRow(object sender,SelectionChangedEventArgs e){
        if(Current is not {} s)return;
        Rename.IsEnabled=Switch.IsEnabled=!s.Fixed;
        Switch.Content=s.Active?"停用":"重新启用";
        Input.Text=s.Name;
        Hint.Text=s.Fixed?"待开始和已完成为固定进度。":"修改名称会同步更新引用该进度的任务。输入新名称后也可点新增。";
    }
    void Apply(Action action,bool add=false){
        if(Current is not {} s)return;
        try{
            var name=Input.Text.Trim();
            action();
            Reload(add?store.States().Single(i=>i.Name==name).Id:s.Id);
            Hint.Text="已保存到本机。";
        }catch(Exception ex){Hint.Text=ex.Message;}
    }
    void Up(object s,RoutedEventArgs e)=>Apply(()=>store.MoveState(Current!.Id,-1));
    void Down(object s,RoutedEventArgs e)=>Apply(()=>store.MoveState(Current!.Id,1));
    void Toggle(object s,RoutedEventArgs e)=>Apply(()=>store.EnableState(Current!.Id,!Current.Active));
    void Edit(object s,RoutedEventArgs e)=>Apply(()=>store.NameState(Current!.Id,Input.Text));
    void Add(object s,RoutedEventArgs e)=>Apply(()=>store.NameState(null,Input.Text),true);
}


