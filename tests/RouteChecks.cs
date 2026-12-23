using Lite;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

internal static class RouteChecks {
    const string Link="https://d.pcs.baidu.com/entry";
    static void Check(bool ok,string name){if(!ok)throw new Problem("route test: "+name);}
    sealed class Network(byte[] bytes,string mode,CancellationTokenSource stop):Pan(new Auth(".")){
        public readonly ConcurrentQueue<(int Family,long Start)> Calls=new();
        readonly TaskCompletionSource ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
        int waiting;
        protected override async Task<HttpResponseMessage> SendRange(HttpRequestMessage req,CdnRoute? cdn,bool direct,CancellationToken ct){
            if(req.RequestUri!.AbsoluteUri==Link){
                RouteChecks.Check((mode=="trial"?cdn?.Adaptive==true:cdn==null)&&direct==(mode!="manual0"),"redirect transport");
                var redir=new HttpResponseMessage(HttpStatusCode.Found);
                redir.Headers.Location=new Uri(mode=="other"?"https://files.bdpcs.com/file":"https://node.baidupcs.com/file");
                return redir;
            }
            RouteChecks.Check(direct==(mode!="manual0"),"fallback transport");
            var range=req.Headers.Range!.Ranges.Single();
            var first=range.From!.Value;var last=range.To!.Value;
            int family=cdn?.Family??0;
            Calls.Enqueue((family,first));
            if(mode=="trial"&&family!=0)return new HttpResponseMessage(HttpStatusCode.Forbidden);
            if(mode=="concurrent"&&family==6){
                if(Interlocked.Increment(ref waiting)==8)ready.TrySetResult();
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(5),ct);
                throw new HttpRequestException("IPv6 offline");
            }
            if(mode=="system"&&family==6)throw new TaskCanceledException("connect timed out");
            if(mode=="system"&&family==4)return new HttpResponseMessage(HttpStatusCode.BadGateway);
            if(mode=="denied")return new HttpResponseMessage(HttpStatusCode.Forbidden);
            if(mode=="pause"){stop.Cancel();ct.ThrowIfCancellationRequested();}
            int length=checked((int)(last-first+1));
            int sent=family==6&&mode=="cut"?Transfer.Block+123:length;
            var result=new HttpResponseMessage(HttpStatusCode.PartialContent){
                RequestMessage=req,Content=new ByteArrayContent(bytes,(int)first,sent)
            };
            result.Content.Headers.ContentRange=new ContentRangeHeaderValue(first,last,bytes.Length);
            result.Content.Headers.ContentLength=length;
            return result;
        }
    }
    public static async Task Run(string folder){
        var fake=IPAddress.Parse("198.18.0.25");
        var v4=IPAddress.Parse("223.5.5.5");
        var v6=IPAddress.Parse("2400:3200::1");
        var requests=new List<int>();
        Task<IPAddress[]> Lookup(string host,int version,CancellationToken token){
            Check(host=="d.pcs.baidu.com","entry name only");
            requests.Add(version);
            return Task.FromResult(new[]{fake,v4,v6});
        }
        foreach(int requested in new[]{4,6}){
            var resolved=await CdnRoute.EntryAddresses("d.pcs.baidu.com",requested,[fake],Lookup,default);
            Check(resolved.SequenceEqual(new[]{requested==6?v6:v4}),"synthetic address fallback");
        }
        var normal=await CdnRoute.EntryAddresses("d.pcs.baidu.com",6,[fake,v4,v6],Lookup,default);
        Check(normal.SequenceEqual(new[]{v6,v4})&&requests.SequenceEqual(new[]{4,6}),"native answers preferred");
        foreach(string host in new[]{"d.pcs.baidu.com.evil.net","baidu.com","d.pcs.baidu.com/x","a?b.baidu.com"})
            Check((await CdnRoute.EntryAddresses(host,6,[fake],Lookup,default)).Length==0,"reject malformed host");
        var only4=await CdnRoute.EntryAddresses("d.pcs.baidu.com",6,[],(_,_,_)=>Task.FromResult(new[]{fake,v4}),default);
        Check(only4.SequenceEqual(new[]{v4}),"IPv4-only entry");
        Console.WriteLine("PASS fake IP, public entry and family fallback, mixed answers and hostname allowlist");
        string path=Path.Combine(folder,"prefs.dat");
        string dir=Path.Combine(folder,"custom");
        var fresh=Prefs.Load(path);
        Check(fresh.BypassProxy&&fresh.DownloadSegments==8&&fresh.CdnFamily==6&&!fresh.DirectDownload&&fresh.Theme=="system","fresh defaults");
        Vault.Save(path,new{downloadDir=dir,downloadSegments=4,directDownload=false,cdnFamily=4});
        Check(Prefs.Load(path)==new Prefs(dir,4,false,4,"system"),"pre-theme settings");
        foreach(var mode in new[]{"dark","light","system","unknown"}){
            Vault.Save(path,new Prefs(dir,8,false,6,mode));
            Check(Prefs.Load(path)==new Prefs(dir,8,false,6,mode=="unknown"?"system":mode),"theme round trip");
        }
        Console.WriteLine("PASS theme defaults, legacy routes and encrypted preference round trip");
        Vault.Save(path,new{downloadDir=dir,downloadSegments=4});
        Check(Prefs.Load(path)==new Prefs(dir,8,false,6),"legacy preferences");
        Vault.Save(path,new{downloadDir=dir,downloadSegments=2,directDownload=true});
        Check(Prefs.Load(path)==new Prefs(dir,2,true,0),"legacy direct");
        foreach(var family in new[]{0,4,6}){
            var p=new Prefs(dir,2,false,family);Vault.Save(path,p);
            Check(Prefs.Load(path)==p&&p.BypassProxy==(family!=0),"manual settings retained");
        }
        var data=RandomNumberGenerator.GetBytes(8*Transfer.Block);
        double baseline=0;int slow=0;
        Check(!RouteTrial.Slow(ref baseline,ref slow,100)&&!RouteTrial.Slow(ref baseline,ref slow,10)
            &&RouteTrial.Slow(ref baseline,ref slow,10),"persistent slowdown");
        using(var stop=new CancellationTokenSource()){
            var net=new Network(data,"trial",stop);
            var j=new Job{Smart=true,Size=data.Length,Family=6,Threads=4,DirectDownload=true,Local=Path.Combine(folder,"trial.bin")};
            await new Transfer(net).Receive(j,Link,()=>{},stop.Token);
            Check(j.Route=="系统解析直连"&&j.CurrentFamily==0&&j.NetworkBytes==j.Size&&
                File.ReadAllBytes(j.Local).SequenceEqual(data),"selection with failed candidates");
            Check(net.Calls.Where(c=>c.Family==0&&c.Start==net.Calls.First(x=>x.Family==0).Start).Count()==1,"reused first block");
            Console.WriteLine("PASS adaptive route, valid range reuse, rejected candidates and sustained slowdown");
        }
        foreach(string mode in new[]{"normal","concurrent","system","cut","other","denied","pause","manual4","manual0"}){
            using var stop=new CancellationTokenSource();
            var net=new Network(data,mode,stop);
            int family=mode=="manual4"?4:mode=="manual0"?0:6;
            var j=new Job{Local=Path.Combine(folder,mode+".bin"),Threads=mode=="concurrent"?8:1,
                Size=data.Length,DirectDownload=family!=0,Family=family,AutoFallback=family==6,Weighted=true,Fast=true};
            try{
                await new Transfer(net).Receive(j,Link,()=>{},stop.Token);
                Check(mode!="denied"&&mode!="pause"&&File.ReadAllBytes(j.Local).SequenceEqual(data),mode+" content");
            }catch(Problem ex)when(mode=="denied"&&ex.Message.Contains("403")){}
            catch(OperationCanceledException)when(mode=="pause"&&stop.IsCancellationRequested){}
            var calls=net.Calls.ToArray();
            var routes=calls.Select(x=>x.Family);
            if(mode=="concurrent"){
                Check(calls.Length==16&&routes.Take(8).All(x=>x==6)&&routes.Skip(8).All(x=>x==4)&&j.CurrentFamily==4,mode);
                Check(JsonSerializer.SerializeToNode(j.View())!["fallback"]!.GetValue<string>()=="公网 IPv4","reported route");
            }else if(mode=="cut"){
                Check(calls.SequenceEqual(new (int,long)[]{(6,0),(4,Transfer.Block)})&&j.NetworkBytes==data.Length+123,mode);
            }else if(mode=="system")Check(routes.SequenceEqual(new[]{6,4,0})&&j.CurrentFamily==0,mode);
            else if(mode=="other")Check(routes.SequenceEqual(new[]{0})&&j.CurrentFamily==0,mode);
            else Check(routes.SequenceEqual(new[]{family})&&j.CurrentFamily==family,mode);
        }
        Console.WriteLine("PASS defaults, migration, manual routes, IPv6 success, simultaneous failures, IPv4 and DNS fallback, truncated stream, unsupported CDN, 403 and cancellation");
    }
}
