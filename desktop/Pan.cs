using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using D=System.Collections.Generic.Dictionary<string,string>;

namespace Lite;
internal static class Fields {
    public static string Str(this JsonNode n,string k,string fallback="")=>n[k]?.ToString()??fallback;
    public static long Num(this JsonNode n,string k,long fallback=0)=>long.TryParse(n.Str(k),out var i)?i:fallback;
    public static JsonArray Arr(this JsonNode n,string k)=>n[k] as JsonArray??throw new Problem("百度响应缺少 "+k);
}
internal record Entry(string Fid,string Id,string Name,bool Dir,long Size,long UpdatedAt,string Md5){
    public static Entry Parse(JsonNode n){
        var path=n.Str("path");
        if(!path.StartsWith('/')||n.Num("fs_id")<=0)throw new Problem("文件信息不完整");
        return new(path,n.Str("fs_id"),path.Split('/').Last(),n.Num("isdir")==1,n.Num("size"),n.Num("server_mtime",n.Num("mtime")),n.Str("md5"));
    }
}
internal class Pan(Auth auth){
    const string Base="https://pan.baidu.com/rest/2.0/xpan/";
    static HttpClient Client(bool systemProxy=true){
        var c=new HttpClient(new SocketsHttpHandler {AllowAutoRedirect=false,UseCookies=false,UseProxy=systemProxy,ConnectTimeout=TimeSpan.FromSeconds(12),
            PooledConnectionLifetime=TimeSpan.FromMinutes(8),MaxConnectionsPerServer=8}) {Timeout=TimeSpan.FromSeconds(100)};
        c.DefaultRequestHeaders.UserAgent.ParseAdd("pan.baidu.com");
        return c;
    }
    static readonly HttpClient SystemClient=Client();
    internal static volatile bool SmartDirect=true;
    internal static HttpClient Http=>SmartDirect?Direct:SystemClient;
    static readonly HttpClient Direct=Client(false);
    public static string Url(string path,D fields)=>path+(path.Contains('?')?"&":"?")+string.Join("&",fields.Select(x=>Uri.EscapeDataString(x.Key)+"="+Uri.EscapeDataString(x.Value)));
    public static async Task<JsonNode> Fetch(string url,HttpContent? payload,CancellationToken ct){
        using var req=new HttpRequestMessage(payload==null?HttpMethod.Get:HttpMethod.Post,url){Content=payload};
        using var r=await Http.SendAsync(req,ct).ConfigureAwait(false);
        var bytes=await r.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        JsonNode n;
        try{n=JsonNode.Parse(bytes)??throw new JsonException();}catch(JsonException){throw new Problem("百度返回异常，HTTP "+(int)r.StatusCode);}
        Check(n);
        if(!r.IsSuccessStatusCode) throw new Problem("百度请求失败，HTTP "+(int)r.StatusCode);
        return n;
    }
    public static void Check(JsonNode n){
        var e=(int)n.Num("errno",n.Num("error_code",n["error"]==null?0:-999));
        if(e==0)return;
        string reason=e switch{
            -8 or 31061=>"已存在同名文件，请改名后重试",-9 or 31066=>"文件不存在，请刷新目录",-10=>"网盘空间不足",
            20012 or 31034=>"请求频率受限，请稍后再试",20013 or 20020 or -7=>"无权限访问或路径不合法",
            20037 or 20039 or 20040 or 110 or 111 or -6=>"登录已失效，请重新授权",20030=>"请检查开放平台的授权回调地址",20038=>"应用密钥校验失败",
            31363=>"分片不完整，请重试",_=>"百度未完成本次操作"};
        throw new Problem($"{reason}（{e}）",e);
    }
    public static string Child(string parent,string name){
        if(string.IsNullOrWhiteSpace(name)||name.Trim()!=name||name.Length>255||name.EndsWith('.')||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||
            Regex.IsMatch(name,@"^(CON|NUL|AUX|PRN|COM\d|LPT\d)(\.|$)",RegexOptions.IgnoreCase))
            throw new Problem("文件名含有 Windows 不支持的字符，或属于保留名称");
        if(!parent.StartsWith('/')||parent.Split('/').Any(p=>p is ".." or "."))throw new Problem("目录无效");
        return parent.TrimEnd('/')+"/"+name;
    }
    public static Task<JsonNode> Info(string token,CancellationToken ct)=>Fetch(Url(Base+"nas",new(){["method"]="uinfo",["vip_version"]="v2",["access_token"]=token}),null,ct);
    public async Task<JsonNode> Call(string endpoint,string method,D q,CancellationToken ct,D? data=null){
        q["access_token"]=await auth.Token(ct);if(method!="")q["method"]=method;
        return await Fetch(Url(endpoint.StartsWith("https://")?endpoint:Base+endpoint,q),data==null?null:new FormUrlEncodedContent(data),ct);
    }
    public async Task<(List<Entry> Rows,bool More)> List(string dir,int page,int count,string order,string keyword,CancellationToken ct){
        bool search=keyword.Length>0;
        D q=search?new(){{"dir","/"},{"key",keyword},{"recursion","1"},{"page",page.ToString()},{"num","500"}}:
            new(){{"dir",dir},{"start",((page-1)*count).ToString()},{"limit",count.ToString()},{"order",order.Contains("file_name")?"name":order.Contains("size")?"size":"time"},{"desc",order.EndsWith("asc")?"0":"1"}};
        var data=await Call("file",search?"search":"list",q,ct);
        var rows=data.Arr("list").Select(x=>Entry.Parse(x!)).ToList();
        return (rows,data.Num("has_more",search?0:rows.Count==count?1:0)==1);
    }
    public virtual async Task<List<Entry>> Children(string dir,CancellationToken ct){
        var ret=new List<Entry>();
        for(int p=1;p<=1000;p++){
            var (rows,more)=await List(dir,p,1000,"file_name:asc","",ct);
            if(rows.Count>0&&ret.Count>0&&rows[0].Id==ret[0].Id)throw new Problem("目录分页异常");
            ret.AddRange(rows);
            if(!more||rows.Count==0)return ret;
        }
        throw new Problem("目录过大，请分批操作");
    }
    public async Task<JsonNode> Mkdir(string path,CancellationToken ct){
        var r=await Call("file","create",new(),ct,new(){{"path",path},{"isdir","1"},{"rtype","0"}});
        if(r.Str("path")!=path||r.Num("fs_id")<=0)throw new Problem("创建结果不明确，请刷新");
        return r;
    }
    public async Task Manage(string op,string[] paths,string dest,string name,CancellationToken ct){
        if(paths.Length is <1 or >100||paths.Any(p=>p=="/"||!p.StartsWith('/')))throw new Problem("一次可操作 1 至 100 个文件或文件夹");
        var list=new JsonArray();
        foreach(var path in paths){
            if(op=="delete"){list.Add(path);continue;}
            if(op=="rename"){Child("/",name);list.Add(new JsonObject{{"path",path},{"newname",name}});continue;}
            if(op is not ("move" or "copy")||dest==path||dest.StartsWith(path+"/",StringComparison.Ordinal))throw new Problem("目标不能位于源目录内");
            list.Add(new JsonObject{{"path",path},{"dest",dest},{"newname",path.Split('/').Last()}});
        }
        D fields=new(){{"async","0"},{"filelist",list.ToJsonString()}};
        if(op!="delete")fields.Add("ondup","fail");
        var r=await Call("file","filemanager",new(){{"opera",op}},ct,fields);
        if(r["info"] is JsonArray info)foreach(var item in info)Check(item!);
        if(r.Num("taskid")>0)throw new Problem("百度正在异步处理，请稍后刷新确认");
    }
    static bool Trusted(Uri u)=>u.Scheme=="https"&&u.IsDefaultPort&&u.UserInfo==""&&new[]{".baidu.com",".baidupcs.com",".bdpcs.com",".bcebos.com"}.Any(x=>u.IdnHost.EndsWith(x,StringComparison.OrdinalIgnoreCase));
    public virtual async Task<(JsonNode Data,string Link)> Meta(string id,CancellationToken ct){
        if(!ulong.TryParse(id,out _))throw new Problem("文件编号无效");
        var doc=await Call("multimedia","filemetas",new(){{"dlink","1"},{"fsids","["+id+"]"}},ct);
        var n=doc.Arr("list").SingleOrDefault()??throw new Problem("找不到文件，请刷新");
        Check(n);
        if(n.Str("fs_id")!=id||!Uri.TryCreate(n.Str("dlink"),UriKind.Absolute,out var uri))throw new Problem("下载地址无效");
        string link=Secure(uri).AbsoluteUri;
        return (n,Url(link,new(){{"access_token",await auth.Token(ct)}}));
    }
    static Uri Secure(Uri uri){
        if(uri.Scheme=="http"&&uri.IsDefaultPort)uri=new UriBuilder(uri){Scheme="https",Port=-1}.Uri;
        if(!Trusted(uri))throw new Problem("已阻止非百度或非 HTTPS 传输");
        return uri;
    }
    protected virtual Task<HttpResponseMessage> SendRange(HttpRequestMessage request,CdnRoute? cdn,bool direct,CancellationToken ct)
        =>(cdn?.Client??(direct?Direct:SystemClient)).SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
    public virtual async Task<HttpResponseMessage> Range(string link,long a,long b,CancellationToken ct,bool direct=false,CdnRoute? route=null){
        var u=new Uri(link);
        for(int i=0;i<7;i++){
            using var request=new HttpRequestMessage(HttpMethod.Get,Secure(u));
            var cdn=route?.Adaptive==true||CdnRoute.Eligible(u.IdnHost)?route:null;
            request.Headers.Range=new RangeHeaderValue(a,b);
            HttpResponseMessage r;
            try{r=await SendRange(request,cdn,direct,ct);}
            catch(Exception ex)when(cdn?.AutoFallback==true&&!ct.IsCancellationRequested&&
                ex is HttpRequestException or OperationCanceledException or IOException){
                throw new CdnUnavailable(ex);
            }
            if(cdn?.AutoFallback==true&&(int)r.StatusCode is 408 or 502 or 503 or 504){
                r.Dispose();
                throw new CdnUnavailable();
            }
            if((int)r.StatusCode is >=300 and <400 && r.Headers.Location!=null){
                using(r)u=new Uri(u,r.Headers.Location);
                continue;
            }
            if(route!=null&&!route.Adaptive&&!route.AutoFallback&&cdn==null&&r.IsSuccessStatusCode){
                r.Dispose();
                throw new Problem("该下载域名不支持指定公网线路，请切换为跟随系统后重试");
            }
            return r;
        }
        throw new Problem("下载重定向过多");
    }
    public async Task<string> UploadHost(string path,string uid,CancellationToken ct){
        var n=await Call("https://d.pcs.baidu.com/rest/2.0/pcs/file","locateupload",new(){{"appid","250528"},{"path",path},{"uploadid",uid},{"upload_version","2.0"}},ct);
        var options=new[]{n.Str("host")}.Concat((n["servers"] as JsonArray??new()).Select(x=>x!.Str("server")));
        foreach(var h in options)if(Uri.TryCreate(h.Contains("://")?h:"https://"+h,UriKind.Absolute,out var u)&&Trusted(new UriBuilder("https",u.IdnHost).Uri))return "https://"+u.IdnHost+"/rest/2.0/pcs/superfile2";
        throw new Problem("百度未返回可信的上传节点");
    }
    public async Task Slice(string url,string path,string uid,int idx,byte[] bytes,string md5,CancellationToken ct){
        using var form=new MultipartFormDataContent();
        form.Add(new ByteArrayContent(bytes),"file","block.bin");
        var n=await Fetch(Url(url,new(){{"method","upload"},{"type","tmpfile"},{"access_token",await auth.Token(ct)},{"path",path},{"uploadid",uid},{"partseq",idx.ToString()}}),form,ct);
        if(!md5.Equals(n.Str("md5"),StringComparison.OrdinalIgnoreCase))throw new Problem("百度返回的分片校验值不匹配");
    }
}
