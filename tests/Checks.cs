using Lite;
using System.Text.Json;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Diagnostics;
using System.Text.Json.Nodes;

class FakePan(byte[] bytes):Pan(new Auth(".")){
    public bool Bad;
    public readonly TaskCompletionSource Tail=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool Split;
    public bool Weighted,Stale;
    public int ReuseCalls;
    public int DirectCalls;
    public override Task<HttpResponseMessage> Range(string link,long a,long b,CancellationToken ct,bool direct=false,CdnRoute? route=null){
        if(direct)Interlocked.Increment(ref DirectCalls);
        var r=new HttpResponseMessage(HttpStatusCode.PartialContent){Content=new ByteArrayContent(bytes,(int)a,(int)(b-a+1))};
        const string final="https://example.baidupcs.com/data?signature=localtest";
        r.RequestMessage=new HttpRequestMessage(HttpMethod.Get,final);
        if(link==final){
            Interlocked.Increment(ref ReuseCalls);
            if(Stale)r.StatusCode=HttpStatusCode.Forbidden;
        }
        r.Content.Headers.ContentRange=new ContentRangeHeaderValue(Bad?a+1:a,b,bytes.Length);
        if(Split){
            if(a==0)return Delay(r,ct);
            if(a==7L*Transfer.Block||Weighted&&a>0&&a<7L*Transfer.Block)Tail.TrySetResult();
        }
        return Task.FromResult(r);
    }
    async Task<HttpResponseMessage> Delay(HttpResponseMessage r,CancellationToken ct){
        await Tail.Task.WaitAsync(TimeSpan.FromSeconds(5),ct);return r;
    }
}
class Checks {
    static void Require(bool ok,string why){if(!ok)throw new Problem(why);}
    static string Root=Path.GetFullPath("build/run");
    static string FileAt(string name)=>Path.Combine(Root,name);
    static string Hash(string path){using var f=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(f));}
    static async Task Local(){
        if(!await QueueReview.Run()){Environment.ExitCode=1;return;}
        await QueueRecovery.Run();
        await PreviewChecks.Run();
        await ShareChecks.Run();
        Require(CdnRoute.Eligible("yqall01.baidupcs.com")&&!CdnRoute.Eligible("baidupcs.com")&&
            !CdnRoute.Eligible("x.baidupcs.com.other.org")&&!CdnRoute.Eligible("x.y.baidupcs.com")&&
            !CdnRoute.Eligible("x.baidupcs.com/path")&&!CdnRoute.Eligible("x.baidu.com"),"DNS allowlist");
        foreach(var ip in new[]{"0.0.0.0","127.0.0.1","169.254.169.254","10.0.0.1","172.16.0.5","192.168.1.1","198.18.1.1","198.19.1.1","100.64.0.1","224.0.0.1","::","::1","fe80::1","fd00::1","2001:db8::1","::ffff:8.8.8.8","2002::1"}){
            Require(!CdnRoute.Public(IPAddress.Parse(ip),4)&&!CdnRoute.Public(IPAddress.Parse(ip),6),"private address "+ip);
        }
        Require(CdnRoute.Public(IPAddress.Parse("8.8.8.8"),4)&&CdnRoute.Public(IPAddress.Parse("2400:3200::1"),6)&&
            !CdnRoute.Public(IPAddress.Parse("8.8.8.8"),6)&&!CdnRoute.Public(IPAddress.Parse("2400:3200::1"),4),"public address");
        Console.WriteLine("PASS resolver hostname, family and public addresses");
        var link=ShareLink.Parse("链接：https://pan.baidu.com/s/1abcD_123-E?utm=f 提取码：zA24");
        Require(link.Key=="1abcD_123-E"&&link.Code=="zA24"&&link.Url=="https://pan.baidu.com/s/1abcD_123-E","parse");
        Require(ShareLink.Parse("https://yun.baidu.com/share/init?surl=1xyz12&pwd=H7k8").Key=="11xyz12","surl");
        Require(ShareLink.Parse("pan.baidu.com/s/1abcd?pwd=1234","5678").Code=="5678","manual");
        foreach(var bad in new[]{"https://pan.baidu.com.evil.com/s/1abcd","https://evil.com/?x=https://fakepan.baidu.com/s/1abcd","https://pan.baidu.com/s/1abcd/../disk","https://pan.baidu.com/s/1abcde?pwd=a","pan.baidu.com/s/1abcd pan.baidu.com/s/1abcdef"}){
            try{ShareLink.Parse(bad);throw new Exception("invalid url");}catch(Problem){}
        }
        Require(!ShareBrowser.Allowed("https://pan.baidu.com@other.com/")&&!ShareBrowser.Allowed("file:///c:/")&&ShareBrowser.Allowed(link.Url),"origin");
        Console.WriteLine("PASS share link, manual code, unsupported hosts and malformed input");
        var folder=FileAt(Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        await RouteChecks.Run(folder);
        var bytes=RandomNumberGenerator.GetBytes(6*Transfer.Block+317);
        var fake=new FakePan(bytes);
        var engine=new Transfer(fake);
        var j=new Job{Size=bytes.Length,Local=Path.Combine(folder,"disk.bin"),Remote="/example.bin",Threads=1};
        var state=Path.Combine(folder,"test.job");
        using var cts=new CancellationTokenSource();
        try{await engine.Receive(j,"",()=>{Vault.Save(state,j);if(j.Parts.Count==3)cts.Cancel();},cts.Token);}
        catch(OperationCanceledException){}
        Require(!File.Exists(j.Local)&&j.Parts.Count==3,"pause");
        var restored=Vault.Read<Job>(state)!;
        Require(!System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(state)).Contains("example.bin"),"DPAPI");
        using(var f=File.OpenWrite(restored.Temp)){f.WriteByte((byte)(bytes[0]^255));}
        restored.Threads=4;
        await engine.Receive(restored,"",()=>{},default);
        Require(restored.Reused==2&&File.ReadAllBytes(j.Local).SequenceEqual(bytes),"resume");
        try{await engine.Receive(restored,"",()=>{},default);throw new Exception("overwrite");}catch(Problem){}
        fake.Bad=true;
        var broken=new Job{Size=bytes.Length,Local=Path.Combine(folder,"wrong.bin")};
        try{await engine.Receive(broken,"",()=>{},default);throw new Exception("range");}catch(Problem){}
        Require(!File.Exists(broken.Local)&&broken.Parts.Count==0,"wrong range");
        foreach(string bad in new[]{"..","a/b","NUL.txt","x:ads","bad.","a\\b"}){
            try{Pan.Child("/",bad);throw new Exception("name");}catch(Problem){}
        }
        var queueDir=Path.Combine(folder,"queue");
        var planned=new List<Job>();
        await new Files(fake).Download(new Entry("/disk.bin","42","disk.bin",false,bytes.Length,123,""),folder,2,planned,default);
        var next=planned.Single();
        Require(Path.GetFileName(next.Local)=="disk (1).bin","duplicate target");
        next.Status="running";next.Parts[0]="hash";next.Saved=Transfer.Block;
        var waiting=Job.NewUpload(j.Local,"/copy.bin");
        var done=Job.NewUpload(j.Local,"/done.bin");done.Status="done";
        foreach(var entry in new[]{next,waiting,done})Vault.Save(Path.Combine(queueDir,entry.Id+".job"),entry);
        var queue=new WorkQueue(queueDir,fake);
        var partial=queue.Jobs.Single(x=>x.Id==next.Id);
        Require(queue.Jobs.Count==3&&queue.Jobs.Count(x=>x.Status=="paused")==2&&
            partial.Status=="paused"&&partial.Saved==Transfer.Block&&partial.Parts[0]=="hash","reload queue");
        try{queue.Add([Job.NewUpload(j.Local,"/copy.bin")]);throw new Exception("duplicate queued");}catch(Problem){}
        File.WriteAllBytes(next.Temp,[1,2,3]);
        await queue.Control("cancel",next.Id,2);
        await queue.Control("clear",done.Id,2);
        await queue.Stop();
        var again=new WorkQueue(queueDir,fake);
        Require(!File.Exists(next.Temp)&&again.Jobs.Single().Id==waiting.Id&&File.ReadAllBytes(j.Local).SequenceEqual(bytes),"queue cleanup");
        Console.WriteLine("PASS duplicate target, restore queue, reject duplicate job, cancel and clear");
        var data=RandomNumberGenerator.GetBytes(24*Transfer.Block+123);
        var slow=new FakePan(data){Split=true};
        var split=new Job{Local=Path.Combine(folder,"split.bin"),Remote="/split",Size=data.Length,Threads=2,Trace=new(),DirectDownload=true};
        var checkpoints=new HashSet<long>();
        await new Transfer(slow).Receive(split,"",()=>Require(checkpoints.Add(split.Saved),"duplicate checkpoint"),default);
        Require(slow.Tail.Task.IsCompletedSuccessfully&&slow.DirectCalls==3&&split.Trace.Lanes.Count==3&&split.Peak<=2&&
            split.NetworkBytes==data.Length&&checkpoints.Count==25&&File.ReadAllBytes(split.Local).SequenceEqual(data),"unbalanced ranges");
        Console.WriteLine("PASS slow initial range split, partial tail, direct routing, exact bytes");
        foreach(bool stale in new[]{false,true}){
            var server=new FakePan(data){Split=true,Weighted=true,Stale=stale};
            var weighted=new Job{Local=Path.Combine(folder,"weighted"+stale+".bin"),Size=data.Length,Threads=2,Trace=new(),Fast=true,Weighted=true};
            await new Transfer(server).Receive(weighted,"entry",()=>{},default);
            Require(server.ReuseCalls==1&&weighted.Trace.Lanes.Count==3&&weighted.Trace.Lanes.Last().Reuse==!stale&&
                weighted.Trace.Lanes.Last().Offset<7L*Transfer.Block&&weighted.NetworkBytes==data.Length&&
                File.ReadAllBytes(weighted.Local).SequenceEqual(data)&&!JsonSerializer.Serialize(weighted).Contains("localtest"),"weighted range and stale recovery");
        }
        Console.WriteLine("PASS proportional tail, CDN reuse, stale address fallback and no link in job");
        var retry=new Job{Local=Path.Combine(folder,"retry.bin"),Size=bytes.Length,Threads=1};
        bool failed=false;
        await new Transfer(new FakePan(bytes)).Receive(retry,"",()=>{
            if(!failed&&retry.Parts.Count==2){failed=true;throw new IOException("checkpoint");}
        },default);
        Require(failed&&retry.NetworkBytes==bytes.Length+Transfer.Block&&retry.Saved==bytes.Length&&File.ReadAllBytes(retry.Local).SequenceEqual(bytes),"checkpoint rollback");
        var interrupted=new FakePan(data){Split=true};
        var part=new Job{Local=Path.Combine(folder,"paused.bin"),Size=data.Length,Threads=2};
        var scheduler=new Transfer(interrupted);
        using var pause=new CancellationTokenSource();
        try{
            await scheduler.Receive(part,"",()=>{if(interrupted.Tail.Task.IsCompletedSuccessfully&&part.Parts.Count>=14)pause.Cancel();},pause.Token);
        }catch(OperationCanceledException) when(pause.IsCancellationRequested){}
        int saved=part.Parts.Count;
        Require(saved>=14&&saved<25&&!File.Exists(part.Local),"pause during split");
        part.Threads=8;part.Fast=true;part.Weighted=true;
        await new Transfer(new FakePan(data)).Receive(part,"",()=>{},default);
        Require(part.Reused==saved&&File.ReadAllBytes(part.Local).SequenceEqual(data),"resume during split");
        Console.WriteLine("PASS interrupted split resume on 8 lanes, checkpoint IO retry");
        Console.WriteLine("PASS DPAPI pause restore tamper-repair parallel-tail no-overwrite content-range paths");
    }
    static async Task Main(){Directory.CreateDirectory(Root);await Local();}
}
