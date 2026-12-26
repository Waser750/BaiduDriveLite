using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Web;

namespace Lite;

internal class Problem(string text, int errno=0) : Exception(text) {
    public int Code {get;}=errno;
    public static string Explain(Exception e) => e switch {
        Problem => e.Message,
        OperationCanceledException => "请求已取消或超时，请重试",
        HttpRequestException => "网络请求失败，请检查连接后重试",
        CryptographicException => "当前 Windows 用户无法解密本地记录",
        UnauthorizedAccessException => "目录没有读写权限，请更换位置",
        IOException => "文件读写失败，请检查占用、路径或磁盘空间",
        _ => "操作未完成（"+e.GetType().Name+"）"
    };
}
internal static class Vault {
    public static readonly string Home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"BaiduDriveLite");
    public static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    public static T? Read<T>(string path){
        if(!File.Exists(path))return default;
        var raw=ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser);
        try{return JsonSerializer.Deserialize<T>(raw,Json) ?? throw new Problem("本地记录为空");}
        finally {CryptographicOperations.ZeroMemory(raw);}
    }
    public static void Save<T>(string path,T data,bool createOnly=false){
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var raw=JsonSerializer.SerializeToUtf8Bytes(data,Json);
        bool created=false;
        try{
            byte[] bin=ProtectedData.Protect(raw,null,DataProtectionScope.CurrentUser);
            using(var f=new FileStream(path+".new",createOnly?FileMode.CreateNew:FileMode.Create,FileAccess.Write,FileShare.None)){
                created=true;
                f.Write(bin); f.Flush(true);
            }
            File.Move(path+".new",path,!createOnly);
        } catch {
            if(createOnly&&created)File.Delete(path+".new");
            throw;
        } finally {CryptographicOperations.ZeroMemory(raw);}
    }
    public static void Forget(string path){File.Delete(path);File.Delete(path+".new");}
}
internal record Login(string Key,string Secret,string Token,string Refresh,long Expires,string User);
internal class Auth(string home) {
    const string Redirect="http://127.0.0.1:18962/baidu/oauth";
    readonly string path=Path.Combine(home,"login.dat");
    readonly SemaphoreSlim gate=new(1);
    Login? current;
    public string User=>current?.User??"";
    public bool Load()=>(current=Vault.Read<Login>(path))!=null;
    public async Task Logout(){
        await gate.WaitAsync();
        try {Vault.Forget(path);current=null;} finally {gate.Release();}
    }
    static async Task<string> GetCode(string key,CancellationToken ct){
        var state=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        using var server=new TcpListener(IPAddress.Loopback,18962);
        server.ExclusiveAddressUse=true;
        try{server.Start(6);}catch(SocketException){throw new Problem("本机授权端口 18962 已占用，请关闭旧测试窗口");}
        var url=Pan.Url("https://pan.baidu.com/union/oauth/authorize",new(){["client_id"]=key,["redirect_uri"]=Redirect,["show_dir"]="1",["state"]=state});
        var chrome=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Google","Chrome","Application","chrome.exe");
        Process.Start(new ProcessStartInfo(chrome){UseShellExecute=false,ArgumentList={url}});
        while(true){
            using var c=await server.AcceptTcpClientAsync(ct);
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(3500);
            try {
                var net=c.GetStream();
                var bytes=new byte[16384];int n=0;
                while(n<bytes.Length){
                    int got=await net.ReadAsync(bytes.AsMemory(n),timeout.Token);
                    if(got==0)break;
                    n+=got;
                    if(Encoding.ASCII.GetString(bytes,0,n).Contains("\r\n\r\n"))break;
                }
                var lines=Encoding.ASCII.GetString(bytes,0,n).Split("\r\n");
                var first=lines[0].Split(' ');
                if(first.Length!=3||first[0]!="GET"||!first[1].StartsWith("/baidu/oauth?",StringComparison.Ordinal)
                    ||!lines.Any(x=>x.Equals("Host: 127.0.0.1:18962",StringComparison.OrdinalIgnoreCase)))continue;
                var q=HttpUtility.ParseQueryString(first[1].Split('?',2)[1]);
                if(q["state"]!=state)continue;
                string code=q["code"]??"";
                string msg=code.Length>0?"已收到百度授权，请返回 Baidu Drive Lite。此页面可以关闭。":"百度授权未完成，请返回客户端重试。";
                await net.WriteAsync(Encoding.UTF8.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/plain; charset=utf-8\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n"+msg),timeout.Token);
                if(code.Length==0) throw new Problem("百度未授予权限，请重试");
                return code;
            } catch(IOException){}catch(OperationCanceledException) when(!ct.IsCancellationRequested){}
        }
    }
    static async Task<Login> Exchange(string key,string secret,string code,string refresh,string user,CancellationToken ct){
        var fields=new Dictionary<string,string>{{"client_id",key},{"client_secret",secret}};
        if(code!=""){fields["code"]=code;fields["redirect_uri"]=Redirect;}else fields["refresh_token"]=refresh;
        var url="https://pan.baidu.com/xpan/oauth/"+(code==""?"refreshtoken":"code2token");
        var doc=await Pan.Fetch(url,new StringContent(JsonSerializer.Serialize(fields),Encoding.UTF8,"application/json"),ct);
        var data=doc["data"]??doc;
        if(data["authorized_paths"] is not JsonArray paths || !paths.Any(x=>x?.ToString()=="/"))
            throw new Problem("需要在百度授权页选择「全盘授权」才能使用此版本");
        var access=data.Str("access_token");
        if(access=="")throw new Problem("百度没有返回有效令牌，请重新授权");
        return new Login(key,secret,access,data.Str("refresh_token"),DateTimeOffset.UtcNow.ToUnixTimeSeconds()+data.Num("expires_in",2592000),user);
    }
    public async Task<JsonNode> Connect(string key,string secret,CancellationToken ct){
        if(key.Length<5||key.All(char.IsDigit)||secret.Length<5)throw new Problem("请填写 AppKey 和 SecretKey");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(6));
        var code=await GetCode(key,timeout.Token);
        var candidate=await Exchange(key,secret,code,"","",ct);
        var info=await Pan.Info(candidate.Token,ct);
        if(info.Num("uk")<=0)throw new Problem("无法确认账号");
        candidate=candidate with {User=info.Str("uk")};
        Vault.Save(path,candidate);current=candidate;
        return info;
    }
    public async Task<string> Token(CancellationToken ct){
        await gate.WaitAsync(ct);
        try{
            var a=current??throw new Problem("请重新登录",20040);
            if(a.Expires<=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+600){
                if(a.Refresh=="")throw new Problem("登录已过期，请重新授权",20040);
                var b=await Exchange(a.Key,a.Secret,"",a.Refresh,a.User,ct);
                Vault.Save(path,b);current=b;a=b;
            }
            return a.Token;
        }finally{gate.Release();}
    }
}
