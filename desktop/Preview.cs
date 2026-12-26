using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace Lite;

// Each window has one preview. Never pass a signed download URL or account token to the web view.
internal sealed class Preview:IDisposable {
    public const int MaxRead=2*1024*1024;
    public const string Prefix="preview/";
    public string Token {get;}=Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    public long Size=>file.Size;
    readonly Pan api;
    readonly Entry file;
    readonly Prefs prefs;
    readonly CancellationTokenSource stop=new();
    readonly SemaphoreSlim gate=new(1);
    readonly string? mime;
    string? link;
    CdnRoute? route;
    int family;

    public Preview(Pan api,Entry file,Prefs prefs){
        if(file.Dir||file.Size<0||string.IsNullOrEmpty(file.Name)||string.IsNullOrEmpty(file.Fid)||
           !file.Fid.StartsWith('/')||file.Fid.Split('/').Last()!=file.Name||
           !ulong.TryParse(file.Id,out var id)||id==0||id.ToString()!=file.Id)
            throw new Problem("文件信息无效，请刷新列表");
        this.api=api;this.file=file;this.prefs=prefs;
        family=prefs.CdnFamily;
        mime=Path.GetExtension(file.Name).ToLowerInvariant() switch {
            ".mp4" or ".m4v" or ".mp4v" or ".f4v"=>"video/mp4",
            ".webm"=>"video/webm",".ogv"=>"video/ogg",".mov" or ".qt"=>"video/quicktime",
            ".mkv"=>"video/x-matroska",".avi"=>"video/x-msvideo",".wmv"=>"video/x-ms-wmv",
            ".mpg" or ".mpeg"=>"video/mpeg",".ts" or ".m2ts"=>"video/mp2t",
            ".3gp" or ".3gpp"=>"video/3gpp",".3g2"=>"video/3gpp2",".flv"=>"video/x-flv",
            ".mp3" or ".mp2" or ".mpga"=>"audio/mpeg",".aac"=>"audio/aac",
            ".m4a" or ".m4b" or ".m4p"=>"audio/mp4",".flac"=>"audio/flac",
            ".ogg" or ".oga" or ".opus"=>"audio/ogg",".weba"=>"audio/webm",
            ".wav" or ".wave"=>"audio/wav",".wma"=>"audio/x-ms-wma",".mka"=>"audio/x-matroska",
            ".amr"=>"audio/amr",".aif" or ".aiff"=>"audio/aiff",
            _=>null
        };
    }

    async Task<string> Resolve(CancellationToken ct){
        var (data,url)=await api.Meta(file.Id,ct);
        var actual=Entry.Parse(data);
        if(actual.Dir||actual.Id!=file.Id||actual.Size!=Size||actual.Fid!=file.Fid||
           (actual.UpdatedAt>0&&file.UpdatedAt>0&&actual.UpdatedAt!=file.UpdatedAt)||
           (!string.IsNullOrEmpty(file.Md5)&&!string.IsNullOrEmpty(actual.Md5)&&
            !actual.Md5.Equals(file.Md5,StringComparison.OrdinalIgnoreCase)))
            throw new Problem("云端文件已变动，请刷新后重新预览");
        return url;
    }

    async Task<HttpResponseMessage> Request(long start,long end,CancellationToken ct){
        // Do not start the multi-lane download benchmark for a preview. Reuse one transport.
        bool refreshed=false;
        for(;;){
            ct.ThrowIfCancellationRequested();
            link??=await Resolve(ct);
            if(family is 4 or 6)route??=new CdnRoute(family,prefs.CdnFamily==6);
            HttpResponseMessage reply;
            try{reply=await api.Range(link,start,end,ct,prefs.BypassProxy,route);}
            catch(CdnUnavailable)when(prefs.CdnFamily==6&&family!=0&&!ct.IsCancellationRequested){
                route?.Dispose();route=null;family=family==6?4:0;
                continue;
            }
            if(!refreshed&&(int)reply.StatusCode is 401 or 403 or 404 or 410){
                reply.Dispose();
                link=null;refreshed=true;
                if(prefs.CdnFamily==6){route?.Dispose();route=null;family=0;}
                continue;
            }
            if(reply.RequestMessage?.RequestUri is Uri final&&reply.IsSuccessStatusCode)
                link=final.AbsoluteUri; // Pan.Range rechecks every HTTPS host, including redirects.
            return reply;
        }
    }

    public async Task<byte[]> Read(long offset,long length){
        if(offset<0||offset>Size||length is <1 or >MaxRead)throw new Problem("预览读取范围无效");
        if(stop.IsCancellationRequested)throw new OperationCanceledException();
        if(offset==Size)return [];
        int count=(int)Math.Min(Size-offset,length);
        long end=offset+count-1;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        var ct=timeout.Token;
        await gate.WaitAsync(ct);
        try{
            timeout.CancelAfter(TimeSpan.FromSeconds(40));
            using var reply=await Request(offset,end,ct);
            var headers=reply.Content.Headers;
            var range=headers.ContentRange;
            bool valid=reply.StatusCode switch {
                HttpStatusCode.PartialContent=>range?.Unit=="bytes"&&range.From==offset&&range.To==end&&range.Length==Size,
                HttpStatusCode.OK=>offset==0&&count==Size&&range==null,
                _=>throw new Problem($"读取预览失败，HTTP {(int)reply.StatusCode}")
            };
            string? type=headers.ContentType?.MediaType?.ToLowerInvariant();
            string ext=Path.GetExtension(file.Name).ToLowerInvariant();
            if(!valid||headers.ContentLength is long n&&n!=count||
               headers.ContentEncoding.Any(x=>!x.Equals("identity",StringComparison.OrdinalIgnoreCase))||
               type=="text/html"&&ext is not (".html" or ".htm")||
               type=="application/json"&&ext is not (".json" or ".jsonl" or ".ndjson" or ".geojson" or ".ipynb"))
                throw new Problem("百度返回的预览分段与文件不符，请刷新后重试");
            var bytes=new byte[count];
            using var stream=await reply.Content.ReadAsStreamAsync(ct);
            await stream.ReadExactlyAsync(bytes,ct);
            if(headers.ContentLength==null&&await stream.ReadAsync(new byte[1],ct)!=0)
                throw new Problem("预览分段长度不正确");
            ct.ThrowIfCancellationRequested();
            return bytes;
        }finally{
            gate.Release();
            if(stop.IsCancellationRequested)ReleaseRoute();
        }
    }

    // Chromium seeks with a single open-ended range. Bound it even when the file is many GiB.
    internal static (long Start,int Length)? Slice(string? header,long size){
        if(size<=0)return null;
        long start=0,end=size-1;
        if(header!=null){
            if(header.Length>128||header.Contains(',')||!RangeHeaderValue.TryParse(header,out var request)||
               !request.Unit.Equals("bytes",StringComparison.OrdinalIgnoreCase)||request.Ranges.Count!=1)return null;
            var part=request.Ranges.Single();
            if(part.From is long first){
                start=first;
                if(part.To is long last)end=Math.Min(last,end);
            }else if(part.To is long suffix&&suffix>0){
                start=Math.Max(0,size-suffix);
            }else return null;
        }
        if(start<0||start>end)return null;
        return (start,(int)Math.Min(MaxRead,end-start+1));
    }

    internal record Response(int Status,string Reason,string Headers,byte[]? Bytes=null);
    public async Task<Response> Media(string token,string method,string? range){
        if(stop.IsCancellationRequested||token!=Token||mime==null)return new(404,"Not Found","");
        if(method is not ("GET" or "HEAD"))return new(405,"Method Not Allowed","Allow: GET, HEAD\r\n");
        string headers=$"Content-Type: {mime}\r\nAccept-Ranges: bytes\r\n";
        if(method=="HEAD")return new(200,"OK",headers+$"Content-Length: {Size}\r\n");
        if(Slice(range,Size) is not { } part)
            return new(416,"Range Not Satisfiable",$"Content-Range: bytes */{Size}\r\n");
        var data=await Read(part.Start,part.Length);
        headers+=$"Content-Length: {data.Length}\r\n";
        if(range==null&&data.Length==Size)return new(200,"OK",headers,data);
        return new(206,"Partial Content",headers+$"Content-Range: bytes {part.Start}-{part.Start+data.Length-1}/{Size}\r\n",data);
    }

    void ReleaseRoute(){
        if(!gate.Wait(0))return; // An active read will release the route in its finally block.
        try{route?.Dispose();route=null;link=null;}
        finally{gate.Release();}
    }
    public void Dispose(){
        if(stop.IsCancellationRequested)return;
        stop.Cancel();
        ReleaseRoute();
        stop.Dispose();
    }
}
