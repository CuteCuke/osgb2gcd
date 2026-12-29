using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace OSGB2CASS.WinForms;

public abstract class SelectionPreviewSource : IDisposable
{
    public abstract int Width { get; }
    public abstract int Height { get; }
    public virtual bool IsVirtual => false;
    public abstract void Dispose();
}

public sealed class BitmapPreviewSource : SelectionPreviewSource
{
    readonly List<Bitmap> levels=new();

    public Bitmap Image { get; }
    public IReadOnlyList<Bitmap> Levels => levels;
    public override int Width => Image.Width;
    public override int Height => Image.Height;

    public BitmapPreviewSource(Bitmap image)
    {
        Image=image;
        BuildLevels();
    }

    void BuildLevels()
    {
        Bitmap current=Image;
        while(current.Width>256||current.Height>256) {
            int width=Math.Max(1,current.Width/2);
            int height=Math.Max(1,current.Height/2);
            if(width==current.Width&&height==current.Height) break;
            var next=new Bitmap(current,width,height);
            levels.Add(next);
            current=next;
        }
    }

    public override void Dispose()
    {
        foreach(Bitmap level in levels) level.Dispose();
        levels.Clear();
        Image.Dispose();
    }
}

public sealed class VirtualView : IDisposable
{
    public string Key { get; }
    public int SourceX { get; }
    public int SourceY { get; }
    public int SourceWidth { get; }
    public int SourceHeight { get; }
    public Bitmap Bitmap { get; }
    internal MemoryStream BackingStream { get; }
    public long EstimatedBytes => (long)Bitmap.Width*Bitmap.Height*4+1024;

    internal VirtualView(string key,int sourceX,int sourceY,int sourceWidth,int sourceHeight,
                         Bitmap bitmap,MemoryStream backingStream)
    {
        Key=key;
        SourceX=sourceX;
        SourceY=sourceY;
        SourceWidth=sourceWidth;
        SourceHeight=sourceHeight;
        Bitmap=bitmap;
        BackingStream=backingStream;
    }

    public void Dispose()
    {
        Bitmap.Dispose();
        BackingStream.Dispose();
    }
}

public sealed class VirtualPreviewSource : SelectionPreviewSource
{
    const int MaxCachedViews=10;
    const long MaxCacheBytes=192L*1024*1024;

    sealed class PendingRequest
    {
        public string Id { get; }
        public string Key { get; }
        public int SourceX { get; }
        public int SourceY { get; }
        public int SourceWidth { get; }
        public int SourceHeight { get; }
        public int OutputWidth { get; }
        public int OutputHeight { get; }
        public Action<VirtualView> OnReady { get; set; }
        public Action<string> OnError { get; set; }

        public PendingRequest(string id,string key,int sourceX,int sourceY,
                              int sourceWidth,int sourceHeight,int outputWidth,int outputHeight,
                              Action<VirtualView> onReady,Action<string> onError)
        {
            Id=id;
            Key=key;
            SourceX=sourceX;
            SourceY=sourceY;
            SourceWidth=sourceWidth;
            SourceHeight=sourceHeight;
            OutputWidth=outputWidth;
            OutputHeight=outputHeight;
            OnReady=onReady;
            OnError=onError;
        }
    }

    readonly Process process;
    readonly StreamWriter input;
    readonly StreamReader output;
    readonly Task<string> errorTask;
    readonly Task responseTask;
    readonly string outputDirectory;
    readonly SynchronizationContext uiContext;
    readonly object stateLock=new();
    readonly object writeLock=new();
    readonly List<VirtualView> cache=new();
    readonly Dictionary<string,VirtualView> cacheByKey=new(StringComparer.Ordinal);
    PendingRequest? inFlight;
    PendingRequest? queued;
    int nextRequestId;
    bool disposed;

    public override int Width { get; }
    public override int Height { get; }
    public int Bands { get; }
    public override bool IsVirtual => true;
    public IReadOnlyList<VirtualView> CachedViews => cache;

    public VirtualPreviewSource(string parserPath,string imagePath,string outputDirectory)
    {
        this.outputDirectory=outputDirectory;
        uiContext=SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        Directory.CreateDirectory(outputDirectory);
        var psi=new ProcessStartInfo(parserPath) {
            UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,
            RedirectStandardError=true,CreateNoWindow=true,
            WorkingDirectory=Path.GetDirectoryName(Path.GetFullPath(parserPath))!,
            StandardInputEncoding=Encoding.ASCII,
            StandardOutputEncoding=Encoding.UTF8,
            StandardErrorEncoding=Encoding.UTF8
        };
        psi.ArgumentList.Add("--view-server");
        psi.ArgumentList.Add(imagePath);
        psi.ArgumentList.Add(outputDirectory);
        var started=new Process { StartInfo=psi };
        started.Start();
        process=started;
        input=started.StandardInput;
        input.NewLine="\n";
        input.AutoFlush=false;
        output=started.StandardOutput;
        errorTask=started.StandardError.ReadToEndAsync();
        try {
            string? readyLine=output.ReadLine();
            if(!TryParseReady(readyLine,out int width,out int height,out int bands,out string? parserError)) {
                string stderr=WaitForStartupExit(started,errorTask);
                throw new InvalidOperationException(BuildStartupFailure(readyLine,parserError,stderr));
            }
            Width=width;
            Height=height;
            Bands=bands;
        } catch {
            StopProcess(started,input,output);
            TryDeleteDirectory(outputDirectory);
            throw;
        }
        responseTask=Task.Run(ReadResponses);
    }

    static bool TryParseReady(string? line,out int width,out int height,out int bands,out string? error)
    {
        width=0; height=0; bands=0; error=null;
        if(line==null) return false;
        if(line.StartsWith("VIEW_SERVER_ERROR,",StringComparison.Ordinal)) {
            error=line.Substring("VIEW_SERVER_ERROR,".Length);
            return false;
        }
        string[] parts=line.Split(',');
        if(parts.Length!=4||parts[0]!="READY"||
           !int.TryParse(parts[1],NumberStyles.Integer,CultureInfo.InvariantCulture,out width)||
           !int.TryParse(parts[2],NumberStyles.Integer,CultureInfo.InvariantCulture,out height)||
           !int.TryParse(parts[3],NumberStyles.Integer,CultureInfo.InvariantCulture,out bands)||
           width<=0||height<=0||bands<=0) {
            error="unexpected response: "+line;
            return false;
        }
        return true;
    }

    static string WaitForStartupExit(Process process,Task<string> errorTask)
    {
        try {
            if(!process.WaitForExit(1200)) {
                process.Kill();
                process.WaitForExit(1000);
            }
        } catch { }
        try {
            return errorTask.Wait(400)&&errorTask.IsCompletedSuccessfully?errorTask.Result:"";
        } catch {
            return "";
        }
    }

    static string BuildStartupFailure(string? readyLine,string? parserError,string stderr)
    {
        string message=readyLine==null
            ?"影像按需渲染程序未返回有效结果。"
            :parserError!=null&&readyLine.StartsWith("VIEW_SERVER_ERROR,",StringComparison.Ordinal)
                ?"无法打开影像预览："+parserError
                :"影像按需渲染程序返回了无法识别的结果："+parserError;
        string diagnostics=TrimDiagnostics(stderr);
        return string.IsNullOrEmpty(diagnostics)?message:message+Environment.NewLine+diagnostics;
    }

    static string TrimDiagnostics(string text)
    {
        text=text.Trim();
        if(text.Length<=900) return text;
        return text[^900..];
    }

    static void StopProcess(Process process,StreamWriter? input,StreamReader? output)
    {
        try { input?.Dispose(); } catch { }
        try {
            if(!process.HasExited) {
                if(!process.WaitForExit(120)) {
                    process.Kill();
                    process.WaitForExit(1000);
                }
            }
        } catch { }
        try { output?.Dispose(); } catch { }
        try { process.Dispose(); } catch { }
    }

    static void TryDeleteDirectory(string directory)
    {
        for(int attempt=0;attempt<3;++attempt) {
            try {
                if(Directory.Exists(directory)) Directory.Delete(directory,true);
                return;
            } catch(IOException) {
                Thread.Sleep(30);
            } catch(UnauthorizedAccessException) {
                Thread.Sleep(30);
            }
        }
    }

    public void RequestView(int sourceX,int sourceY,int sourceWidth,int sourceHeight,
                            int outputWidth,int outputHeight,
                            Action<VirtualView> onReady,Action<string> onError)
    {
        if(disposed) return;
        string key=string.Create(CultureInfo.InvariantCulture,
            $"{sourceX},{sourceY},{sourceWidth},{sourceHeight},{outputWidth},{outputHeight}");
        if(cacheByKey.TryGetValue(key,out VirtualView? cached)) {
            Touch(cached);
            onReady(cached);
            return;
        }
        PendingRequest? request=null;
        lock(stateLock) {
            if(disposed) return;
            if(inFlight!=null&&inFlight.Key==key) {
                inFlight.OnReady+=onReady;
                inFlight.OnError+=onError;
                return;
            }
            if(queued!=null&&queued.Key==key) {
                queued.OnReady+=onReady;
                queued.OnError+=onError;
                return;
            }
            var pending=new PendingRequest(
                (++nextRequestId).ToString(CultureInfo.InvariantCulture),key,
                sourceX,sourceY,sourceWidth,sourceHeight,outputWidth,outputHeight,onReady,onError);
            if(inFlight==null) {
                inFlight=pending;
                request=pending;
            } else {
                queued=pending;
            }
        }
        if(request!=null) WriteRequest(request);
    }

    void WriteRequest(PendingRequest request)
    {
        try {
            lock(writeLock) {
                input.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{request.Id},{request.SourceX},{request.SourceY},{request.SourceWidth},{request.SourceHeight},{request.OutputWidth},{request.OutputHeight}"));
                input.Flush();
            }
        } catch(Exception ex) {
            HandleFailureOnUi(request,"影像预览请求发送失败："+ex.Message);
        }
    }

    void ReadResponses()
    {
        try {
            string? line;
            while((line=output.ReadLine())!=null) {
                if(line.StartsWith("OK,",StringComparison.Ordinal)) {
                    string id=line.Substring(3).Trim();
                    PendingRequest? request;
                    lock(stateLock) request=inFlight;
                    if(request==null||request.Id!=id) continue;
                    try {
                        string path=Path.Combine(outputDirectory,"view_"+id+".bmp");
                        byte[] bytes=File.ReadAllBytes(path);
                        try { File.Delete(path); } catch(IOException) { } catch(UnauthorizedAccessException) { }
                        var stream=new MemoryStream(bytes,0,bytes.Length,false,true);
                        Bitmap bitmap;
                        try {
                            bitmap=new Bitmap(stream);
                        } catch {
                            stream.Dispose();
                            throw;
                        }
                        uiContext.Post(_=>CompleteSuccessOnUi(request,bitmap,stream),null);
                    } catch(Exception ex) {
                        uiContext.Post(_=>HandleFailureOnUi(request,"影像分块解码失败："+ex.Message),null);
                    }
                } else if(line.StartsWith("ERR,",StringComparison.Ordinal)) {
                    string[] parts=line.Split(',',3);
                    if(parts.Length<2) continue;
                    string id=parts[1];
                    string error=parts.Length>=3?parts[2]:"unknown render error";
                    PendingRequest? request;
                    lock(stateLock) request=inFlight;
                    if(request==null||request.Id!=id) continue;
                    uiContext.Post(_=>HandleFailureOnUi(request,"影像分块渲染失败："+error),null);
                }
            }
            PendingRequest? unfinished;
            lock(stateLock) unfinished=inFlight;
            if(unfinished!=null) {
                string diagnostics="";
                try {
                    if(errorTask.Wait(300)) diagnostics=TrimDiagnostics(errorTask.Result);
                } catch { }
                string message="影像按需渲染进程意外退出。"+
                    (string.IsNullOrEmpty(diagnostics)?"":Environment.NewLine+diagnostics);
                uiContext.Post(_=>HandleFailureOnUi(unfinished,message),null);
            }
        } catch(Exception ex) {
            PendingRequest? unfinished;
            lock(stateLock) unfinished=inFlight;
            if(unfinished!=null)
                uiContext.Post(_=>HandleFailureOnUi(unfinished,"影像按需渲染通信中断："+ex.Message),null);
        }
    }

    void CompleteSuccessOnUi(PendingRequest request,Bitmap bitmap,MemoryStream stream)
    {
        if(disposed) {
            bitmap.Dispose();
            stream.Dispose();
            return;
        }
        lock(stateLock) {
            if(!ReferenceEquals(inFlight,request)) {
                bitmap.Dispose();
                stream.Dispose();
                return;
            }
            inFlight=null;
        }
        var view=new VirtualView(request.Key,request.SourceX,request.SourceY,
                                 request.SourceWidth,request.SourceHeight,bitmap,stream);
        AddToCache(view);
        try { request.OnReady(view); } catch(Exception ex) { Debug.WriteLine(ex); }
        DispatchQueued();
    }

    void HandleFailureOnUi(PendingRequest request,string message)
    {
        if(disposed) return;
        lock(stateLock) {
            if(!ReferenceEquals(inFlight,request)) return;
            inFlight=null;
        }
        try { request.OnError(message); } catch(Exception ex) { Debug.WriteLine(ex); }
        DispatchQueued();
    }

    void DispatchQueued()
    {
        PendingRequest? next;
        lock(stateLock) {
            if(disposed||inFlight!=null||queued==null) return;
            next=queued;
            queued=null;
            if(cacheByKey.TryGetValue(next.Key,out VirtualView? cached)) {
                Touch(cached);
                try { next.OnReady(cached); } catch(Exception ex) { Debug.WriteLine(ex); }
                DispatchQueued();
                return;
            }
            inFlight=next;
        }
        WriteRequest(next);
    }

    void Touch(VirtualView view)
    {
        if(cache.Remove(view)) cache.Add(view);
    }

    void AddToCache(VirtualView view)
    {
        if(cacheByKey.TryGetValue(view.Key,out VirtualView? existing)) {
            cache.Remove(existing);
            cacheByKey.Remove(existing.Key);
            existing.Dispose();
        }
        cache.Add(view);
        cacheByKey[view.Key]=view;
        long totalBytes=0;
        foreach(VirtualView cached in cache) totalBytes+=cached.EstimatedBytes;
        while(cache.Count>1&&(cache.Count>MaxCachedViews||totalBytes>MaxCacheBytes)) {
            VirtualView oldest=cache[0];
            cache.RemoveAt(0);
            cacheByKey.Remove(oldest.Key);
            totalBytes-=oldest.EstimatedBytes;
            oldest.Dispose();
        }
    }

    public override void Dispose()
    {
        lock(stateLock) {
            if(disposed) return;
            disposed=true;
            inFlight=null;
            queued=null;
        }
        foreach(VirtualView view in cache) view.Dispose();
        cache.Clear();
        cacheByKey.Clear();
        try {
            lock(writeLock) {
                input.WriteLine("QUIT");
                input.Flush();
            }
        } catch { }
        StopProcess(process,input,output);
        try { responseTask.Wait(500); } catch { }
        try { if(!errorTask.Wait(200)) { } } catch { }
        TryDeleteDirectory(outputDirectory);
    }
}
