using System.Diagnostics;
using System.Security.Cryptography;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lite;

// Optional timing for the benchmark harness. No URLs, headers or account data.
internal sealed class Lane {
    public string? Host,Protocol;
    public bool Reuse;
    public long Offset,Bytes;
    public double Start,Headers,First,End,Read,Write,Hash,Wait,Commit;
}
internal sealed class Timing {
    readonly Stopwatch clock=Stopwatch.StartNew();
    public double Now=>clock.Elapsed.TotalSeconds;
    public readonly List<Lane> Lanes=new();
    public Lane Begin(long offset){
        var row=new Lane{Offset=offset,Start=Now};
        lock(Lanes)Lanes.Add(row);
        return row;
    }
}
internal class Job {
    [JsonIgnore] internal Timing? Trace {get;set;}
    [JsonIgnore] internal bool DirectDownload {get;set;}
    [JsonIgnore] internal int Family {get;set;}
    [JsonIgnore] internal bool Smart;
    [JsonIgnore] internal string Route="";
    [JsonIgnore] internal bool AutoFallback {get;set;}
    [JsonIgnore] internal int CurrentFamily;
    internal void Degrade(int failed){
        if(AutoFallback&&failed is 6 or 4)
            Interlocked.CompareExchange(ref CurrentFamily,failed==6?4:0,failed);
    }
    [JsonIgnore] internal bool Fast {get;set;}
    [JsonIgnore] internal bool Weighted {get;set;}
    [JsonIgnore] internal int Connections,Nodes;
    [JsonIgnore] internal bool Balance {get;set;}=true;
    public string Id {get;set;}=Guid.NewGuid().ToString("N");
    public string Kind {get;set;}="download";
    public string Remote {get;set;}="";
    public string Local {get;set;}="";
    public string RemoteId {get;set;}="";
    public string Fingerprint {get;set;}="";
    public long Size {get;set;}
    public long Stamp {get;set;}
    public int Threads {get;set;}=1;
    public string Status {get;set;}="pending";
    public string Error {get;set;}="";
    public string UploadId {get;set;}="";
    public Dictionary<int,string> Parts {get;set;}=new();
    public long Saved {get;set;}
    public int Attempts {get;set;}
    public string Name=>Remote.Split('/').Last();
    [JsonIgnore] public string Temp=>Path.Combine(Path.GetDirectoryName(Local)!,".bdl-"+Id+".part");
    [JsonIgnore] public long Transient;
    [JsonIgnore] public long VerifyTotal,VerifyDone;
    [JsonIgnore] public int Reused;
    [JsonIgnore] public long NetworkBytes;
    [JsonIgnore] public int Live,Peak;
    [JsonIgnore] public string Phase="";
    [JsonIgnore] public double Speed;
    [JsonIgnore] public long LastTick,LastBytes;
    public object View(){
        long ticks=Environment.TickCount64,done=Math.Min(Size,Saved+Interlocked.Read(ref Transient));
        if(ticks-LastTick>600){
            Speed=LastTick==0?0:Math.Max(0,(done-LastBytes)*1000d/(ticks-LastTick));
            LastBytes=done; LastTick=ticks;
        }
        var fallback=AutoFallback?Volatile.Read(ref CurrentFamily) switch{4=>"公网 IPv4",0=>DirectDownload?"系统解析直连":"跟随系统代理",_=>""}:"";
        return new{Id,Name,Kind,Size,Status,Error,Attempts,transferred=done,verifyTotal=VerifyTotal,verifyDone=VerifyDone,speed=Speed,Phase,Threads,Remote,fallback,route=Route};
    }
    public static Job NewUpload(string src,string path){
        var f=new FileInfo(src);
        if(!f.Exists||(f.Attributes&FileAttributes.ReparsePoint)!=0)throw new Problem("源文件不存在或为链接");
        return new(){Kind="upload",Remote=path,Local=src,Size=f.Length,Stamp=f.LastWriteTimeUtc.Ticks};
    }
    public static Job NewDownload(Entry file,string dest,int threads)=>new(){Remote=file.Fid,Local=dest,Size=file.Size,Threads=threads,RemoteId=file.Id,Fingerprint=file.Md5,Stamp=file.UpdatedAt};
}
internal class Transfer(Pan pan) {
    // End may only shrink. Next protects the block currently being read.
    sealed class SpanJob(int start,int end) {
        readonly int first=start;
        readonly long began=Environment.TickCount64;
        // Blocks per millisecond, including time waiting for the response.
        public double Rate(long now)=>(Next-first+0.5)/Math.Max(1,now-began);
        public int Next=start;
        public volatile int End=end;
    }
    public const int Block=4<<20;
    public static int Count(long size)=>checked((int)((size+Block-1)/Block));
    public static int Length(long size,int i)=>(int)Math.Min(Block,size-(long)i*Block);
    static string Sha(byte[] data)=>Convert.ToHexString(SHA256.HashData(data));
    static async Task Retry(Func<Task> action,CancellationToken ct){
        for(int n=0;;n++){
            ct.ThrowIfCancellationRequested();
            try{await action();return;}
            catch(Exception ex) when((ex is IOException or HttpRequestException or OperationCanceledException)&&n<2&&!ct.IsCancellationRequested){
                await Task.Delay(600*(n+1),ct);
            }
        }
    }
    public async Task Run(Job j,Action save,CancellationToken ct){
        j.Route="";j.Reused=0;j.NetworkBytes=0;j.Peak=0;j.Transient=0;j.LastTick=0;j.Speed=0;
        try {
            if(j.Kind=="upload")await Upload(j,save,ct);else await Download(j,save,ct);
            j.Parts.Clear();j.Saved=j.Size;j.UploadId="";
        } finally{j.VerifyTotal=0;j.VerifyDone=0;j.Transient=0;j.Phase="";}
    }
    async Task Upload(Job j,Action save,CancellationToken ct){
        var count=Count(j.Size);
        if(count>10000)throw new Problem("本版上传最多支持 10000 个 4 MiB 分片");
        using var src=new FileStream(j.Local,FileMode.Open,FileAccess.Read,FileShare.Read,65536,true);
        if(src.Length!=j.Size||File.GetLastWriteTimeUtc(j.Local).Ticks!=j.Stamp)throw new Problem("源文件已变化，请取消后重新添加");
        j.VerifyTotal=j.Size;
        var md5s=new List<string>();
        for(int i=0;i<count;i++){
            var block=new byte[Length(j.Size,i)];
            await src.ReadExactlyAsync(block,ct);
            md5s.Add(Convert.ToHexString(MD5.HashData(block)).ToLowerInvariant());j.VerifyDone+=block.Length;
        }
        j.VerifyTotal=0;
        string hashes=JsonSerializer.Serialize(md5s);
        string check=Sha(System.Text.Encoding.UTF8.GetBytes(hashes));
        if(j.Fingerprint!=""&&check!=j.Fingerprint)throw new Problem("源文件内容已变化，请重新添加");
        j.Fingerprint=check;
        var fields=new Dictionary<string,string>{{"path",j.Remote},{"size",j.Size.ToString()},{"isdir","0"},{"block_list",hashes},{"rtype","0"}};
        var preFields=new Dictionary<string,string>(fields){{"autoinit","1"}};
        if(j.UploadId!="")preFields["uploadid"]=j.UploadId;
        j.Phase="准备上传";
        System.Text.Json.Nodes.JsonNode pre;
        try{pre=await pan.Call("file","precreate",new(),ct,preFields);}
        catch(Problem ex) when(j.UploadId!=""&&ex.Code is 31363 or 31355 or 31362 or 31079){
            preFields.Remove("uploadid");pre=await pan.Call("file","precreate",new(),ct,preFields);
        }
        if(pre.Str("path",j.Remote)!=j.Remote)throw new Problem("目标名称冲突，请重新选择上传位置");
        if(pre.Num("return_type")==2&&pre.Num("fs_id")>0&&pre.Num("size",-1)==j.Size)return;
        string uid=pre.Str("uploadid");
        if(uid=="")throw new Problem("百度未返回上传会话");
        var missing=pre.Arr("block_list").Select(x=>int.Parse(x!.ToString())).ToHashSet();
        if(missing.Any(i=>i<0||i>=count))throw new Problem("分片列表异常");
        j.UploadId=uid;j.Parts.Clear();j.Saved=0;
        for(int i=0;i<count;i++)if(!missing.Contains(i)){
            j.Parts[i]=md5s[i];j.Saved+=Length(j.Size,i);j.Reused++;
        }
        save();ct.ThrowIfCancellationRequested();
        string host=missing.Count==0?"":await pan.UploadHost(j.Remote,uid,ct);
        j.Phase="";
        foreach(int i in missing.Order()){
            ct.ThrowIfCancellationRequested();
            src.Position=(long)i*Block;
            var block=new byte[Length(j.Size,i)];
            await src.ReadExactlyAsync(block,ct);
            await Retry(()=>pan.Slice(host,j.Remote,uid,i,block,md5s[i],ct),ct);
            j.Parts[i]=md5s[i];j.Saved+=block.Length;j.NetworkBytes+=block.Length;save();
        }
        ct.ThrowIfCancellationRequested();
        fields.Add("uploadid",uid);j.Phase="正在合并";
        var created=await pan.Call("file","create",new(),CancellationToken.None,fields);
        if(created.Str("path")!=j.Remote||created.Num("size",-1)!=j.Size||created.Num("fs_id")<=0)throw new Problem("提交结果不明确，请先刷新目录核对");
    }
    async Task Download(Job j,Action save,CancellationToken ct){
        var (n,link)=await pan.Meta(j.RemoteId,ct);
        var actual=Entry.Parse(n);
        if(actual.Size!=j.Size||actual.Fid!=j.Remote||(j.Fingerprint!=""&&actual.Md5!=""&&actual.Md5!=j.Fingerprint)
            ||(j.Stamp>0&&actual.UpdatedAt>0&&actual.UpdatedAt!=j.Stamp))
            throw new Problem("云端文件已变动，请重新添加任务");
        j.Fingerprint=actual.Md5;
        await Receive(j,link,save,ct);
    }
    internal async Task Receive(Job j,string link,Action save,CancellationToken ct){
        if(File.Exists(j.Local)||Directory.Exists(j.Local))throw new Problem("本地已存在同名文件，请更换下载位置");
        string tmp=j.Temp;
        int count=Count(j.Size);
        if(File.Exists(tmp)&&(File.GetAttributes(tmp)&FileAttributes.ReparsePoint)!=0)throw new Problem("临时路径异常");
        using(var file=new FileStream(tmp,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.Read,1,FileOptions.Asynchronous|FileOptions.RandomAccess)){
            if(file.Length!=j.Size){file.SetLength(j.Size);j.Parts.Clear();}
            var handle=file.SafeFileHandle;
            j.Saved=0;
            j.VerifyTotal=j.Parts.Sum(p=>(long)Length(j.Size,p.Key));
            foreach(var (idx,hash) in j.Parts.ToArray()){
                ct.ThrowIfCancellationRequested();
                var block=new byte[Length(j.Size,idx)];
                file.Position=(long)idx*Block;
                await file.ReadExactlyAsync(block,ct);
                if(Sha(block)!=hash)j.Parts.Remove(idx);
                else {j.Saved+=block.Length;j.Reused++;}
                j.VerifyDone+=block.Length;
            }
            j.VerifyTotal=0;
            int trials=0;
            while(j.Parts.Count<count){
            using var trial=j.Smart?new RouteTrial():null;
            if(trial!=null){
                trials++;
                await trial.Pick(pan,j,link,async (index,data)=>{
                    await RandomAccess.WriteAsync(handle,data,(long)index*Block,ct);
                    RandomAccess.FlushToDisk(handle);
                    j.Parts.Add(index,Sha(data));j.Saved+=data.Length;
                    try{save();}catch{j.Parts.Remove(index);j.Saved-=data.Length;throw;}
                },ct);
                if(j.Parts.Count==count)break;
            }
            int reroute=0;
            var left=new Queue<(int Start,int End)>();
            Volatile.Write(ref j.CurrentFamily,trial?.Winner?.Family??j.Family);
            using var route=j.Smart||j.Family==0?null:new CdnRoute(j.Family,j.AutoFallback);
            using var ipv4=j.Family==6&&j.AutoFallback?new CdnRoute(4,true):null;
            int group=Math.Max(1,(int)Math.Ceiling((double)Math.Max(1,count-j.Parts.Count)/j.Threads));
            for(int i=0;i<count;){
                if(j.Parts.ContainsKey(i)){i++;continue;}
                int first=i++;
                while(i<count&&i-first<group&&!j.Parts.ContainsKey(i))i++;
                left.Enqueue((first,i));
            }
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
            var cancel=stop.Token;
            object mutex=new();
            var active=new List<SpanJob>();
            int splits=j.Balance?j.Threads-1:0;
            SpanJob? Take(double rate){
                lock(mutex){
                    SpanJob work;
                    if(left.TryDequeue(out var range))work=new(range.Start,range.End);
                    else {
                        if(splits<=0)return null;
                        var now=Environment.TickCount64;
                        int min=j.Fast?4:8;
                        var donor=active.Where(x=>x.End-x.Next>=min)
                            .MaxBy(x=>j.Weighted?(x.End-x.Next)/x.Rate(now):x.End-x.Next);
                        if(donor==null)return null;
                        // Keep the current block with the donor. Only split unread blocks.
                        int end=donor.End;
                        int remaining=end-donor.Next;
                        int share=remaining/2;
                        if(j.Weighted&&rate>0){
                            double fraction=Math.Clamp(rate/(rate+donor.Rate(now)),0.25,0.9);
                            share=Math.Clamp((int)Math.Round(remaining*fraction),2,remaining-1);
                        }
                        int cut=end-share;
                        donor.End=cut;
                        work=new(cut,end);
                        splits--;
                    }
                    active.Add(work);
                    return work;
                }
            }
            async Task Worker(){
                try {
                    byte[]? buffer=null;
                    string? endpoint=null;
                    int openedFamily=0;
                    async Task<HttpResponseMessage> Open(long a,long b,Lane? lane){
                        string? cached=endpoint;
                        endpoint=null;
                        for(;;){
                            HttpResponseMessage? response=null;
                            var family=Volatile.Read(ref j.CurrentFamily);
                            if(openedFamily!=family)cached=null;
                            var selected=trial?.Winner??(family==0?null:family==4&&ipv4!=null?ipv4:route);
                            try{
                                response=await pan.Range(cached??link,a,b,cancel,j.DirectDownload,selected);
                                var cr=response.Content.Headers.ContentRange;
                                if(response.StatusCode!=HttpStatusCode.PartialContent&&!(response.StatusCode==HttpStatusCode.OK&&a==0&&b==j.Size-1))
                                    throw new Problem($"下载响应异常 HTTP {(int)response.StatusCode}，请重试或改用单路");
                                if((response.StatusCode==HttpStatusCode.PartialContent&&(cr==null||cr.Unit!="bytes"||cr.From!=a||cr.To!=b||cr.Length!=j.Size))
                                    ||(response.Content.Headers.ContentLength is long len&&len!=b-a+1)||response.Content.Headers.ContentType?.MediaType is "text/html" or "application/json")
                                    throw new Problem("服务器返回的分片范围或类型不正确");
                                openedFamily=family;
                                if(j.AutoFallback&&family!=0&&response.RequestMessage?.RequestUri is Uri uri&&!CdnRoute.Eligible(uri.IdnHost)){
                                    // Trusted final host outside the CDN allowlist already used the system transport.
                                    openedFamily=0;
                                    Interlocked.Exchange(ref j.CurrentFamily,0);
                                }
                                if(lane!=null)lane.Reuse=cached!=null;
                                return response;
                            }catch(CdnUnavailable)when(j.AutoFallback&&family!=0&&!cancel.IsCancellationRequested){
                                response?.Dispose();
                                j.Degrade(family);
                                cached=null;
                            }catch(Exception ex){
                                response?.Dispose();
                                if(cached==null||cancel.IsCancellationRequested||ex is not (Problem or IOException or HttpRequestException or OperationCanceledException))throw;
                                cached=null;
                            }
                        }
                    }
                    double rate=0;
                    while(Volatile.Read(ref reroute)==0&&Take(rate) is { } work){
                        int i=work.Next;
                        await Retry(async()=>{
                            int end=work.End;
                            if(i>=end)return;
                            long a=(long)i*Block,b=Math.Min((long)end*Block,j.Size)-1;
                            var trace=j.Trace;
                            var lane=trace?.Begin(a);
                            using var r=await Open(a,b,lane);
                            if(lane!=null){lane.Host=r.RequestMessage?.RequestUri?.IdnHost;lane.Protocol=r.Version.ToString();}
                            if(lane!=null)lane.Headers=trace!.Now;
                            var live=Interlocked.Increment(ref j.Live);
                            lock(mutex)j.Peak=Math.Max(j.Peak,live);
                            try{
                                await using var stream=await r.Content.ReadAsStreamAsync(cancel);
                                for(;i<work.End&&Volatile.Read(ref reroute)==0;i++){
                                    cancel.ThrowIfCancellationRequested();
                                    int length=Length(j.Size,i);
                                    if(buffer==null||buffer.Length!=length)buffer=new byte[length];
                                    var data=buffer;
                                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
                                    int pos=0;
                                    try{
                                        double tick=trace?.Now??0;
                                        while(pos<data.Length){
                                            timeout.CancelAfter(35000);
                                            int got;
                                            try{
                                                got=await stream.ReadAsync(data.AsMemory(pos),timeout.Token);
                                                if(got==0)throw new EndOfStreamException();
                                            }catch(Exception ex)when(!cancel.IsCancellationRequested&&ex is IOException or HttpRequestException or OperationCanceledException){
                                                // Retry starts at the last committed block, even if this response was truncated.
                                                j.Degrade(openedFamily);
                                                throw;
                                            }
                                            if(lane!=null&&lane.First==0)lane.First=trace!.Now;
                                            pos+=got;Interlocked.Add(ref j.Transient,got);Interlocked.Add(ref j.NetworkBytes,got);
                                        }
                                        if(lane!=null){lane.Read+=trace!.Now-tick;tick=trace.Now;lane.Bytes+=pos;}
                                        await RandomAccess.WriteAsync(handle,data,(long)i*Block,cancel);
                                        if(lane!=null){lane.Write+=trace!.Now-tick;tick=trace.Now;}
                                        var sha=Sha(data);
                                        if(lane!=null){lane.Hash+=trace!.Now-tick;tick=trace.Now;}
                                        lock(mutex){
                                            if(lane!=null){lane.Wait+=trace!.Now-tick;tick=trace.Now;}
                                            RandomAccess.FlushToDisk(handle);
                                            j.Parts.Add(i,sha);j.Saved+=pos;
                                            try{save();}
                                            catch{j.Parts.Remove(i);j.Saved-=pos;throw;}
                                            work.Next=i+1;
                                            if(trial!=null&&trials<5&&j.Size-j.Saved>=4L*Block&&trial.Changed(j))
                                                Interlocked.Exchange(ref reroute,1);
                                            if(lane!=null)lane.Commit+=trace!.Now-tick;
                                        }
                                    }finally {Interlocked.Add(ref j.Transient,-pos);}
                                }
                                // Signed address lives only in this worker, for the next range of this file.
                                if(j.Fast&&r.StatusCode==HttpStatusCode.PartialContent&&
                                   r.RequestMessage?.RequestUri is {Scheme:"https",IsDefaultPort:true,UserInfo:""} uri&&CdnRoute.Eligible(uri.IdnHost))
                                    endpoint=uri.AbsoluteUri;
                            }finally{if(lane!=null)lane.End=trace!.Now;Interlocked.Decrement(ref j.Live);}
                        },cancel);
                        lock(mutex){
                            active.Remove(work);
                            rate=work.Rate(Environment.TickCount64);
                        }
                    }
                } catch {stop.Cancel();throw;}
            }
            var tasks=Enumerable.Range(0,Math.Clamp(j.Threads,1,8)).Select(_=>Worker()).ToArray();
            try{await Task.WhenAll(tasks);}
            catch(Exception ex)when(trial!=null&&trials<3&&!ct.IsCancellationRequested&&ex is HttpRequestException or OperationCanceledException){reroute=1;}
            finally{
                j.Connections+=(trial?.Winner?.Connections??0)+(route?.Connections??0)+(ipv4?.Connections??0);
                j.Nodes=(route?.Nodes??0)+(ipv4?.Nodes??0);
            }
            if(reroute==0)break;
            ct.ThrowIfCancellationRequested();
            }
            if(j.Parts.Count!=count||j.Saved!=j.Size)throw new Problem("仍有未完成的分片");
            file.Flush(true);
        }
        ct.ThrowIfCancellationRequested();
        File.Move(tmp,j.Local,false);
    }
}
