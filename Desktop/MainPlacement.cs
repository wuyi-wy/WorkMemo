using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace WorkMemo.Desktop;

internal readonly record struct PixelSize(int Width,int Height)
{
    public static PixelSize Default=>new(1877,1326);
    public bool Valid=>Width is >=200 and <=65535 && Height is >=150 and <=65535;
    public static PixelSize Read(string path){
        try{
            if(new FileInfo(path).Length>1024)return Default;
            var value=JsonSerializer.Deserialize<PixelSize>(File.ReadAllText(path));
            return value.Valid?value:Default;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){return Default;}
    }
    public bool Save(string path,WindowState state,bool visible,bool resized){
        if(!Valid || state!=WindowState.Normal || !visible || !resized)return false;
        try{
            File.WriteAllText(path+".tmp",JsonSerializer.Serialize(this));
            File.Move(path+".tmp",path,true);
            return true;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException){return false;}
    }

    public PixelSize Fit(int width,int height,double scale){
        // 偏好存物理像素。按窗口所在屏幕的缩放换算边距，避免跨屏反复放大。
        int Bound(int value,int available){
            int gap=Math.Min((int)Math.Ceiling(12*scale),available/40);
            return Math.Clamp(value,1,Math.Max(1,available-2*gap));
        }
        return new(Bound(Width,width),Bound(Height,height));
    }
    public Size Logical(double scale)=>new(Width/scale,Height/scale);
}

internal sealed class MainPlacement
{
    [StructLayout(LayoutKind.Sequential)]
    struct Bounds{
        public int Left,Top,Right,Bottom;
        public int Width=>Right-Left;
        public int Height=>Bottom-Top;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo{public int Size;public Bounds Monitor,Work;public uint Flags;}
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd,uint flags);
    [DllImport("user32.dll",EntryPoint="GetMonitorInfoW")] static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd,out Bounds bounds);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);

    readonly Window window;
    readonly string path;
    PixelSize preferred;
    IntPtr handle,monitor;
    bool moving,resizing,queued,applying;
    public MainPlacement(Window window,string folder){
        this.window=window;
        path=Path.Combine(folder,"main-window.json");
        preferred=PixelSize.Read(path);
        window.SourceInitialized+=(_,_)=>{
            handle=new WindowInteropHelper(window).Handle;
            HwndSource.FromHwnd(handle)!.AddHook(Hook);
            Apply(true);
        };
        window.LocationChanged+=(_,_)=>{
            if(handle!=IntPtr.Zero && !applying && MonitorFromWindow(handle,2)!=monitor)QueueFit();
        };
        window.StateChanged+=(_,_)=>QueueFit();
        window.IsVisibleChanged+=(_,_)=>{if(window.IsVisible)QueueFit();};
        window.Closed+=(_,_)=>handle=IntPtr.Zero;
    }
    void QueueFit(){
        if(queued || moving || applying || handle==IntPtr.Zero)return;
        queued=true;
        window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
            queued=false;
            if(window.IsVisible && !moving)Apply(false);
        }));
    }
    IntPtr Hook(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled){
        switch(message){
            case 0x0231: moving=true;resizing=false;break; // WM_ENTERSIZEMOVE
            case 0x0214: resizing=moving;break; // WM_SIZING
            case 0x0232: // WM_EXITSIZEMOVE
                moving=false;
                if(resizing && window.WindowState==WindowState.Normal && window.IsVisible &&
                   GetWindowRect(hwnd,out var rect) && TryWork(out var work,out var scale)){
                    var size=new PixelSize(rect.Width,rect.Height).Fit(work.Width,work.Height,scale);
                    if(size.Valid){
                        preferred=size;
                        size.Save(path,window.WindowState,window.IsVisible,resizing);
                    }
                }
                resizing=false;
                QueueFit();break;
            case 0x02E0: // WM_DPICHANGED
            case 0x007E: // WM_DISPLAYCHANGE
            case 0x001A: // WM_SETTINGCHANGE
                QueueFit();break;
        }
        return IntPtr.Zero;
    }
    bool TryWork(out Bounds work,out double scale){
        var info=new MonitorInfo{Size=Marshal.SizeOf<MonitorInfo>()};
        var current=MonitorFromWindow(handle,2);
        scale=GetDpiForWindow(handle)/96.0;
        var ok=GetMonitorInfo(current,ref info);
        work=info.Work;
        return ok && scale>0 && work.Width>0 && work.Height>0;
    }
    void Apply(bool center){
        if(handle==IntPtr.Zero || applying || window.WindowState!=WindowState.Normal ||
           !TryWork(out var work,out var scale) || !GetWindowRect(handle,out var rect))return;
        applying=true;
        try{
            monitor=MonitorFromWindow(handle,2);
            var pixels=preferred.Fit(work.Width,work.Height,scale);
            var dip=pixels.Logical(scale);
            window.MinWidth=Math.Min(760,dip.Width);
            window.MinHeight=Math.Min(500,dip.Height);
            window.Width=dip.Width;window.Height=dip.Height;
            int Position(int start,int available,int length,int old){
                int slack=available-length;
                int gap=Math.Min(slack/2,(int)Math.Ceiling(12*scale));
                return center?start+slack/2:Math.Clamp(old,start+gap,start+slack-gap);
            }
            int x=Position(work.Left,work.Width,pixels.Width,rect.Left);
            int y=Position(work.Top,work.Height,pixels.Height,rect.Top);
            SetWindowPos(handle,IntPtr.Zero,x,y,pixels.Width,pixels.Height,0x0014); // no activate or reorder
        }finally{applying=false;}
    }
    internal static void VerifyReopen(string folder){
        var file=Path.Combine(folder,"main-window.json");
        var saved=new PixelSize(1340,850);
        if(!saved.Save(file,WindowState.Normal,true,true))throw new Exception("隔离配置保存失败");
        var probe=new Window{ShowInTaskbar=false,ShowActivated=false,Opacity=0,Width=760,Height=500};
        var placement=new MainPlacement(probe,folder);
        probe.Show();probe.UpdateLayout();
        if(placement.preferred!=saved)throw new Exception("重开未读回配置");
        placement.CheckShown();
        probe.WindowState=WindowState.Maximized;
        probe.WindowState=WindowState.Minimized;
        probe.WindowState=WindowState.Normal;
        probe.Hide();probe.Close();
        if(PixelSize.Read(file)!=saved)throw new Exception("窗口状态覆盖了手调尺寸");
    }
    public void CheckShown(){
        if(!TryWork(out var work,out var scale) || !GetWindowRect(handle,out var r))throw new Exception("无法获取窗口工作区");
        var target=preferred.Fit(work.Width,work.Height,scale);
        if(r.Width!=target.Width || r.Height!=target.Height || r.Left<work.Left || r.Top<work.Top ||
           r.Right>work.Right || r.Bottom>work.Bottom)throw new Exception($"实际窗口与目标不符 {r.Width}x{r.Height} / {target}");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(path)!,"placement-check.txt"),
            $"DPI {scale*96}  Work {work.Width}x{work.Height}  Window {r.Width}x{r.Height}");
    }
}

