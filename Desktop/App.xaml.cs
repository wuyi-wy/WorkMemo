using System;
using System.IO;
using System.Threading;
using System.Windows;
using WorkMemo.Core;

namespace WorkMemo.Desktop;

public partial class App : Application
{
    private Mutex? _oneInstance;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // 测试必须先分流，不能占用正常实例的互斥锁，也不能打开用户数据库。
        if(e.Args.Length==1 && e.Args[0]=="--smoke"){
            var result=Path.Combine(AppContext.BaseDirectory,"smoke-result.txt");
            try{
                var dir=Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,Guid.NewGuid().ToString()));
                var test=new MainWindow(new ReminderStore(Path.Combine(dir.FullName,"fake.db")),dir.FullName,true);
                MainWindow=test;
                test.Smoke(Path.Combine(dir.FullName,"fake.db"));
                File.WriteAllText(result,"PASS WorkMemo desktop smoke");
                test.FinishSmoke();
            }catch(Exception ex){File.WriteAllText(result,ex.ToString());Shutdown(1);}
            return;
        }
        try
        {
            var instanceName = @"Local\WorkMemo.Reminder.v1." + Environment.UserName;
            _oneInstance = new Mutex(true, instanceName, out var isNew);
            if (!isNew)
            {
                MessageBox.Show("WorkMemo 已在运行。请从任务栏右下角的托盘打开。", "WorkMemo");
                Shutdown();
                return;
            }

            var folder = DataFolder();
            Directory.CreateDirectory(folder);
            var window = new MainWindow(new ReminderStore(Path.Combine(folder, "workmemo.db")),folder);
            MainWindow = window;
            window.Show();
            window.Start();
        }
        catch (Exception ex)
        {
            MessageBox.Show("启动失败：\n" + ex.Message, "WorkMemo", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    // 数据库、设置与备份放在源码根的 data\ 子目录，随项目整体备份。从可执行文件向上找解决方案文件定位项目根；
    // 找不到时退回 LOCALAPPDATA，保证单独发布的 exe 仍能用。
    private static string DataFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "WorkMemo.slnx")))
                return Path.Combine(dir.FullName, "data");
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WorkMemo");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _oneInstance?.Dispose();
        base.OnExit(e);
    }
}



