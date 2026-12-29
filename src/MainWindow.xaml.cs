using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace VmScribe;

public partial class MainWindow : Window {
    readonly string folder=Path.Combine(AppContext.BaseDirectory,"转写记录");
    readonly Stopwatch elapsed=new();
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(150)};
    CancellationTokenSource? cancel;
    bool closing,started;
    int lines;
    double volume;
    long heard;
    string? current;
    static readonly Brush green=new SolidColorBrush(Color.FromRgb(0,121,108));
    static readonly Brush red=new SolidColorBrush(Color.FromRgb(174,58,62));

    [STAThread] public static void Main() {
        Directory.SetCurrentDirectory(AppContext.BaseDirectory);
        var app=new Application();
        app.Run(new MainWindow());
    }
    public MainWindow() {
        InitializeComponent();
        FileInfoText.Text="自动保存到  "+folder;
        FileInfoText.ToolTip=folder;
        timer.Tick+=(_,_)=>Tick();
        Closing+=OnClose;
        Reload(this,new RoutedEventArgs());
    }
    void Reload(object sender,RoutedEventArgs e) {
        var old=Targets.SelectedItem as Target;
        var list=Target.List();
        Targets.ItemsSource=list;
        Targets.SelectedItem=list.FirstOrDefault(x=>x==old)??list.FirstOrDefault();
        Toggle.IsEnabled=list.Count>0;
        Help.Text=list.Count switch {
            0=>"未找到虚拟机。请先在 VMware 中启动虚拟机，再点击刷新。",
            1=>"已找到虚拟机。点击「开始转写」后，文字会分段自动保存。",
            _=>"已找到多个虚拟机，请根据 PID 和启动时间选择一个。"
        };
        if(current==null) State.Text=list.Count==0?"等待虚拟机":"准备就绪";
    }
    void Tick() {
        Elapsed.Text=elapsed.Elapsed.ToString(@"hh\:mm\:ss");
        Level.Width=Math.Clamp(100+36*Math.Log10(Math.Max(1e-6,Volatile.Read(ref volume))),0,100);
        if(!started || cancel?.IsCancellationRequested!=false) return;
        var seconds=(Environment.TickCount64-Interlocked.Read(ref heard))/1000;
        Help.Text=seconds>=8?"未检测到声音。请确认虚拟机正在播放，并使用 VMware 虚拟声卡。":
            "只监听所选 VMware 进程。每段确认后自动写入 TXT。";
    }
    void Meter(double v){
        Volatile.Write(ref volume,v);
        if(v>0.001) Interlocked.Exchange(ref heard, Environment.TickCount64);
    }
    void Publish(string text,bool final) {
        Dispatcher.InvokeAsync(()=>{
            if(final){
                Empty.Visibility=Visibility.Collapsed;
                bool bottom=Transcript.VerticalOffset+Transcript.ViewportHeight>=Transcript.ExtentHeight-8;
                Transcript.AppendText(text+Environment.NewLine);
                if(bottom) Transcript.ScrollToEnd();
                Count.Text=$"{++lines} 段";
                Copy.IsEnabled=true;
                Live.Text="等待下一段语音…";
            } else {
                Live.Text=text.Length>0?text:"正在聆听…";
                LiveView.ScrollToEnd();
            }
        });
    }
    void Stop() {
        if(cancel==null || cancel.IsCancellationRequested) return;
        cancel.Cancel(); Toggle.IsEnabled=false; State.Text="正在保存";
    }
    void OnClose(object? sender,CancelEventArgs e) {
        if(cancel==null) return;
        e.Cancel=true; closing=true; Stop();
    }
    async void Switch(object sender,RoutedEventArgs e) {
        if(cancel!=null){Stop();return;}
        if(Targets.SelectedItem is not Target t) return;
        using var cts=new CancellationTokenSource();
        cancel=cts; started=false;
        Toggle.Content="停止并保存"; Toggle.Background=red;
        Targets.IsEnabled=Refresh.IsEnabled=false;
        State.Text="正在加载"; Dot.Fill=green;
        Help.Text="正在打开本地模型和虚拟机音频…";
        var path=Path.Combine(folder,$"{DateTime.Now:yyyy-MM-dd_HH-mm-ss-fff}_VM{t.Pid}.txt");
        string? error=null;
        try {
            Directory.CreateDirectory(folder);
            await Task.Run(()=>Capture.Run(t,path,Publish,Meter,()=>Dispatcher.InvokeAsync(()=>{
                current=path; started=true; lines=0;
                Transcript.Clear(); Count.Text="0 段"; Copy.IsEnabled=false;
                Empty.Visibility=Visibility.Visible; Prompt.Text="等待虚拟机中的语音";
                Live.Text="正在聆听…"; State.Text="正在转写";
                FileInfoText.Text="自动保存  ·  "+Path.GetFileName(path);
                FileInfoText.ToolTip=path;
                Interlocked.Exchange(ref heard,Environment.TickCount64);
                elapsed.Restart(); timer.Start();
            }),cts.Token));
        } catch(Exception ex){error=ex.Message;}
        finally {
            elapsed.Stop();timer.Stop();Tick();Level.Width=0;
            Targets.IsEnabled=Refresh.IsEnabled=true;
            Toggle.Background=green;Toggle.Content="开始转写";
            cancel=null;Reload(this,new RoutedEventArgs());
            Dot.Fill=error!=null?red:Brushes.SlateGray;
            State.Text=error!=null?"转写中断":!cts.IsCancellationRequested?"虚拟机已退出":"已停止";
            if(started) {
                Live.Text=error!=null?"转写中断，请检查已保存的记录":lines>0?$"已保存 {lines} 段文字":"本次未识别到语音";
                Prompt.Text="本次未识别到语音";
                FileInfoText.Text=(error==null?"记录文件":"请检查文件")+"  ·  "+Path.GetFileName(path);
            }
            if(error!=null) {
                closing=false;
                MessageBox.Show(this,error,"虚拟机听写",MessageBoxButton.OK,MessageBoxImage.Warning);
            }
            if(closing) Close();
        }
    }
    async void CopyAll(object sender,RoutedEventArgs e){
        try { Clipboard.SetText(Transcript.Text); Copy.Content="已复制"; }
        catch { Copy.Content="请重试"; }
        await Task.Delay(1200); Copy.Content="复制全文";
    }
    void Folder(object sender,RoutedEventArgs e) {
        try {Directory.CreateDirectory(folder);Process.Start(new ProcessStartInfo(folder){UseShellExecute=true});}
        catch(Exception ex){MessageBox.Show(this,ex.Message);}
    }
}
