using Lite;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;

internal static class PreviewChecks {
    static void Check(bool ok,string why){
        if(!ok)throw new Problem("preview test: "+why);
    }
    static async Task Reject(Task task){
        try{await task;}
        catch(Exception ex)when(ex is Problem or EndOfStreamException or OperationCanceledException){return;}
        throw new Exception("Invalid preview succeeded");
    }
    static readonly Prefs SystemProxy=new("",8,false,0);
    static readonly byte[] Data=new byte[Preview.MaxRead+4571];
    static readonly Entry Movie=new("/clip.MP4","123","clip.MP4",false,Data.Length,100,"abc");
    sealed class Fake(Entry file,string test=""):Pan(new Auth(".")){
        public readonly List<(int Family,bool Direct)> Transports=[];
        public int Refreshes;
        public override Task<(JsonNode Data,string Link)> Meta(string id,CancellationToken ct){
            ct.ThrowIfCancellationRequested();
            Refreshes++;
            JsonNode data=new JsonObject{
                ["path"]=file.Fid,["fs_id"]=file.Id,["size"]=file.Size,["server_mtime"]=file.UpdatedAt,["md5"]=file.Md5
            };
            return Task.FromResult((data,"https://d.pcs.baidu.com/entry?test="+Refreshes));
        }
        protected override async Task<HttpResponseMessage> SendRange(HttpRequestMessage request,CdnRoute? route,bool direct,CancellationToken ct){
            if(request.RequestUri!.Host=="d.pcs.baidu.com"){
                var redirect=new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location=new Uri("https://example.baidupcs.com/video");
                return redirect;
            }
            Transports.Add((route?.Family??0,direct));
            if(test=="offline6"&&route?.Family==6)throw new HttpRequestException();
            if(test=="stale"&&Refreshes==1||test=="denied")return new HttpResponseMessage(HttpStatusCode.Forbidden);
            if(test=="cancel")await Task.Delay(Timeout.Infinite,ct);
            var range=request.Headers.Range!.Ranges.Single();
            int start=checked((int)range.From!.Value),end=checked((int)range.To!.Value);
            int count=end-start+1;
            var r=new HttpResponseMessage(test=="full"?HttpStatusCode.OK:HttpStatusCode.PartialContent){
                RequestMessage=request,
                Content=new ByteArrayContent(Data,start,test=="short"?count-1:count)
            };
            var h=r.Content.Headers;
            h.ContentLength=count;
            if(test!="full")h.ContentRange=new ContentRangeHeaderValue(test=="wrong"?start+1:start,end,file.Size);
            if(test=="error")h.ContentType=new MediaTypeHeaderValue("text/html");
            if(test=="compressed")h.ContentEncoding.Add("gzip");
            return r;
        }
    }
    public static async Task Run(){
        new Random(22).NextBytes(Data);
        foreach(string bad in new[]{"bytes=0-5,8-10","bytes=0-3,","bytes=-0","bytes=-","bytes=7-4",
            "bytes=12-","other=1-2","bytes=999999999999999999999999-","bytes=x-y"}){
            Check(Preview.Slice(bad,12)==null,"malformed range "+bad);
        }
        Check(Preview.Slice(null,0)==null&&Preview.Slice(null,long.MaxValue)==(0L,Preview.MaxRead)&&
            Preview.Slice("bytes=-9",12)==(3L,9)&&Preview.Slice("bytes=3-100",12)==(3L,9)&&
            Preview.Slice("bytes=9223372036854775806-",long.MaxValue)==(long.MaxValue-1,1),"range bounds");

        var server=new Fake(Movie);
        using(var p=new Preview(server,Movie,SystemProxy)){
            Check((await p.Media("bad","GET",null)).Status==404&&
                (await p.Media(p.Token,"POST",null)).Status==405&&
                (await p.Media(p.Token,"HEAD",null)).Headers.Contains($"Content-Length: {Data.Length}")&&
                (await p.Media(p.Token,"GET","bytes=99999999-")).Status==416,"headers");
            await Reject(p.Read(-1,8));await Reject(p.Read(0,long.MaxValue));await Reject(p.Read(0,0));
            Check((await p.Read(Data.Length,100)).Length==0&&server.Refreshes==0,"lazy metadata");
            var first=await p.Media(p.Token,"GET","bytes=0-");
            Check(first.Status==206&&first.Bytes!=null&&first.Bytes.SequenceEqual(Data.Take(Preview.MaxRead))&&
                first.Headers.Contains($"Content-Range: bytes 0-{Preview.MaxRead-1}/{Data.Length}")&&
                first.Headers.Contains("video/mp4"),"first bounded range");
            var last=await p.Media(p.Token,"GET","bytes=-4096");
            Check(last.Status==206&&last.Bytes!.SequenceEqual(Data.TakeLast(4096))&&
                (await p.Read(Data.Length-4,128)).SequenceEqual(Data.TakeLast(4)),"tail and EOF clamp");
            Check(server.Refreshes==1&&server.Transports.All(x=>!x.Direct&&x.Family==0),"proxy preference and link cache");
            p.Dispose();
            await Reject(p.Read(0,1));
            Check((await p.Media(p.Token,"GET",null)).Status==404,"revocation");
        }
        var doc=Movie with{Name="a.pdf",Fid="/a.pdf",Size=4096};
        using(var p=new Preview(new Fake(doc,"full"),doc,SystemProxy)){
            Check((await p.Media(p.Token,"GET",null)).Status==404,"non-media MIME denied");
            Check((await p.Read(0,4096)).SequenceEqual(Data.Take(4096)),"small complete 200");
        }
        foreach(string mode in new[]{"wrong","compressed","short","error","full","denied"}){
            var fake=new Fake(Movie,mode);
            using var p=new Preview(fake,Movie,SystemProxy);
            await Reject(p.Read(13,512));
            Check(mode!="denied"||fake.Refreshes==2,"bounded retry");
        }
        var stale=new Fake(Movie,"stale");
        using(var p=new Preview(stale,Movie,new("",8,true,0))){
            Check((await p.Read(15,4)).SequenceEqual(Data.Skip(15).Take(4))&&stale.Refreshes==2&&
                stale.Transports.All(x=>x.Direct&&x.Family==0),"refresh expired URL");
        }
        var offline=new Fake(Movie,"offline6");
        using(var p=new Preview(offline,Movie,new("",8,false,6))){
            await p.Read(2,10);
            Check(offline.Transports.SequenceEqual(new[]{(6,true),(4,true)}),"automatic IPv4 fallback");
        }
        foreach(var changed in new[]{Movie with{Size=1},Movie with{UpdatedAt=101},Movie with{Md5="def"}}){
            var fake=new Fake(changed);
            using var p=new Preview(fake,Movie,SystemProxy);
            await Reject(p.Read(0,4));
            Check(fake.Transports.Count==0,"changed file");
        }
        using(var p=new Preview(new Fake(Movie,"cancel"),Movie,SystemProxy)){
            var first=p.Read(0,4);
            var next=p.Read(4,8);
            p.Dispose();
            await Reject(first.WaitAsync(TimeSpan.FromSeconds(2)));
            await Reject(next.WaitAsync(TimeSpan.FromSeconds(2)));
        }
        Console.WriteLine("PASS preview seek, EOF, signed URL retry, route preference, cancellation, MIME and range validation");
    }
}
