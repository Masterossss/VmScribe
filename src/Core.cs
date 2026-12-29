using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using SherpaOnnx;

namespace VmScribe;

internal record Target(int Pid, long Born, string Label) {
    static readonly string[] Names = ["vmware-vmx","vmware-vmx-debug","vmware-vmx-stats"];
    public static List<Target> List() {
        List<Target> result=[];
        foreach(var name in Names)
            foreach(var p in Process.GetProcessesByName(name)) {
                using(p) try {
                    var start=p.StartTime;
                    result.Add(new(p.Id,start.ToFileTimeUtc(),$"{name}.exe    ·    PID {p.Id}    ·    {start:MM/dd HH:mm} 启动"));
                } catch (Exception ex) when(ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        return result.OrderBy(x=>x.Born).ToList();
    }
    public Process Open() {
        Process p;
        try {p=Process.GetProcessById(Pid);}
        catch(ArgumentException){throw new InvalidOperationException("虚拟机已关闭，请刷新列表。");}
        try {
            if(!Names.Contains(p.ProcessName,StringComparer.OrdinalIgnoreCase) ||
                p.StartTime.ToFileTimeUtc()!=Born || p.HasExited)
                throw new InvalidOperationException("虚拟机进程已更换，请刷新列表。");
            return p;
        } catch {p.Dispose();throw;}
    }
}

internal sealed class Speech : IDisposable {
    readonly OnlineRecognizer model;
    readonly OnlineStream stream;
    readonly StreamWriter log;
    readonly Action<string,bool> publish;
    string last="";
    DateTime? first;
    bool finished;
    public Speech(string file, Action<string,bool> publish) {
        this.publish=publish;
        var cfg=new OnlineRecognizerConfig();
        cfg.FeatConfig.SampleRate=16000;
        cfg.FeatConfig.FeatureDim=80;
        cfg.ModelConfig.Transducer.Encoder="model/encoder.onnx";
        cfg.ModelConfig.Transducer.Decoder="model/decoder.onnx";
        cfg.ModelConfig.Transducer.Joiner="model/joiner.onnx";
        cfg.ModelConfig.Tokens="model/tokens.txt";
        cfg.ModelConfig.NumThreads=3;
        cfg.ModelConfig.Provider="cpu";
        cfg.DecodingMethod="greedy_search";
        cfg.EnableEndpoint=1;
        cfg.Rule1MinTrailingSilence=2.4f;
        cfg.Rule2MinTrailingSilence=0.85f;
        cfg.Rule3MinUtteranceLength=16f;
        foreach(var item in new (string name,long size)[]{("encoder.onnx",181895032),("decoder.onnx",13876452),("joiner.onnx",3228404),("tokens.txt",56317)}) {
            var f=new FileInfo(Path.Combine("model",item.name));
            if(!f.Exists || f.Length!=item.size) throw new IOException($"模型不完整，请检查 model 文件夹中的 {item.name}。");
        }
        model=new OnlineRecognizer(cfg);
        try {
            stream=model.CreateStream();
            if(stream.Handle==IntPtr.Zero) throw new Exception("无法打开语音模型。");
            log=new StreamWriter(new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.ReadWrite),new UTF8Encoding(true)){AutoFlush=true};
        } catch {stream?.Dispose();model.Dispose();throw;}
    }
    public void Push(float[] block,DateTime time) {
        stream.AcceptWaveform(16000,block);
        Decode(time);
    }
    void Decode(DateTime time) {
        while(model.IsReady(stream)){
            model.Decode(stream);
            var text=model.GetResult(stream).Text.Trim();
            if(text!=last) {
                last=text;
                if(text.Length>0) first??=time;
                publish(last,false);
            }
            if(model.IsEndpoint(stream)){
                Commit();
                model.Reset(stream);
            }
        }
    }
    void Commit(){
        if(last.Length>0){
            var line=$"[{first??DateTime.Now:HH:mm:ss}]  {last}";
            log.WriteLine(line);
            publish(line,true);
        }
        first=null; last="";
    }
    public void Finish() {
        if(finished) return;
        finished=true;
        stream.AcceptWaveform(16000,new float[12800]);
        stream.InputFinished();
        Decode(DateTime.Now);
        Commit();
    }
    public void Dispose(){
        try {log.Dispose();} finally {stream.Dispose();model.Dispose();}
    }
}

internal static class Capture {
    [DllImport("VmLoop.dll")] static extern int OpenSource(int pid,out IntPtr source);
    [DllImport("VmLoop.dll")] static extern int ReadSource(IntPtr source,[Out] short[] data,int max,out int length);
    [DllImport("VmLoop.dll")] static extern void CloseSource(IntPtr source);
    static void Check(int hr) {
        if(hr<0) throw new IOException($"无法捕获所选虚拟机的声音（0x{hr:X8}）。请检查 VMware 声卡，刷新后重试。");
    }
    record Block(float[] Data, DateTime Time);
    public static void Run(Target target,string file,Action<string,bool> text,Action<double> meter,Action ready,CancellationToken stop) {
        using var process=target.Open();
        using var speech=new Speech(file,text);
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(stop);
        using var queue=new BlockingCollection<Block>(300);
        var reader=Task.Factory.StartNew(()=>{
            try {
                if(process.HasExited || cancel.IsCancellationRequested) return;
                Check(OpenSource(target.Pid,out var source));
                try {
                    if(process.HasExited) return;
                    ready();
                    var buffer=new short[16000];
                    var block=new float[1600]; int pos=0,peak=0;
                    var check=Stopwatch.StartNew();
                    var received=Stopwatch.StartNew();
                    while(!cancel.IsCancellationRequested) {
                        if(check.ElapsedMilliseconds>=400) {
                            if(process.HasExited) break;
                            check.Restart();
                        }
                        Check(ReadSource(source,buffer,buffer.Length,out int n));
                        if(n>0) received.Restart();
                        else if(received.ElapsedMilliseconds>250) {
                            n=1600; Array.Clear(buffer,0,n);
                            received.Restart();
                        }
                        for(int i=0;i<n;i++) {
                            int val=buffer[i];
                            peak=Math.Max(peak,Math.Abs(val));
                            block[pos++]=val/32768f;
                            if(pos==block.Length){
                                meter(peak/32768.0);
                                if(!queue.TryAdd(new(block,DateTime.Now))) throw new Exception("识别积压超过 30 秒，已停止捕获。请关闭占用 CPU 的程序后重试。");
                                pos=0; peak=0; block=new float[1600];
                            }
                        }
                    }
                    if(pos>0) queue.TryAdd(new(block,DateTime.Now));
                } finally {CloseSource(source);}
            } finally {queue.CompleteAdding();}
        },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
        try {
            foreach(var b in queue.GetConsumingEnumerable()) speech.Push(b.Data,b.Time);
            speech.Finish();
        } finally {
            cancel.Cancel();
            reader.GetAwaiter().GetResult();
        }
    }
}
