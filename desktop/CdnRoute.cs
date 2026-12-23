using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Lite;

internal sealed class CdnUnavailable(Exception? cause=null):HttpRequestException("CDN transport unavailable",cause);

// One transport per download. Never send a download URL or authorization to the resolver.
internal sealed class CdnRoute:IDisposable {
    static readonly HttpClient Resolver=new(new SocketsHttpHandler{UseCookies=false,UseProxy=false,AllowAutoRedirect=false}){
        Timeout=TimeSpan.FromSeconds(4),MaxResponseContentBufferSize=32768
    };
    readonly SemaphoreSlim gate=new(1);
    readonly Dictionary<(string Host,int Family),(IPAddress[] Values,long Expiry)> cache=new();
    readonly ConcurrentDictionary<IPAddress,byte> used=new();
    readonly int family;
    int position=-1,connections;
    public int Connections=>connections;
    public int Nodes=>used.Count;
    public HttpClient Client{get;}
    public int Family=>family;
    public bool AutoFallback {get;}
    public bool Adaptive {get;}
    public string Label=>family switch{6=>"网卡 IPv6",4=>"网卡 IPv4",-1=>"跟随系统代理",_=>"系统解析直连"};
    readonly NetworkInterface? nic;
    public static NetworkInterface? Physical(int version){
        try{
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n=>n.OperationalStatus==OperationalStatus.Up&&
                    n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet&&
                    !Regex.IsMatch(n.Description+" "+n.Name,"virtual|tunnel|tun[0-9_ ]|vpn|tailscale|hyper-v|tap-|wireguard|wintun",RegexOptions.IgnoreCase))
                .Where(n=>n.GetIPProperties().GatewayAddresses.Count>0&&n.GetIPProperties().UnicastAddresses.Any(u=>
                    version==6?Public(u.Address,6):u.Address.AddressFamily==AddressFamily.InterNetwork&&!u.Address.ToString().StartsWith("169.254.")))
                .OrderByDescending(n=>n.Speed).FirstOrDefault();
        }catch(NetworkInformationException){return null;}
    }
    // Per-socket routing. Windows expects IPv4 indices in network byte order, IPv6 in host order.
    public CdnRoute(int version,NetworkInterface? adapter){
        family=version;nic=adapter;Adaptive=true;
        var handler=new SocketsHttpHandler{AllowAutoRedirect=false,UseCookies=false,UseProxy=version==-1,
            MaxConnectionsPerServer=8,ConnectTimeout=TimeSpan.FromSeconds(6),PooledConnectionLifetime=TimeSpan.FromMinutes(3)};
        if(version is 4 or 6){
            ArgumentNullException.ThrowIfNull(adapter);
            handler.ConnectCallback=Connect;
        }
        Client=new(handler){Timeout=TimeSpan.FromSeconds(18)};
        Client.DefaultRequestHeaders.UserAgent.ParseAdd("pan.baidu.com");
    }
    public CdnRoute(int version,bool autoFallback=false){
        if(version is not (4 or 6))throw new ArgumentOutOfRangeException();
        family=version;
        AutoFallback=autoFallback;
        Client=new(new SocketsHttpHandler{AllowAutoRedirect=false,UseCookies=false,UseProxy=false,ConnectCallback=Connect,
            ConnectTimeout=TimeSpan.FromSeconds(autoFallback?5:10),PooledConnectionLifetime=TimeSpan.FromMinutes(3),MaxConnectionsPerServer=8}){
            Timeout=TimeSpan.FromSeconds(autoFallback?12:65)
        };
        Client.DefaultRequestHeaders.UserAgent.ParseAdd("pan.baidu.com");
    }
    public static bool Eligible(string host)=>Regex.IsMatch(host,@"\A[a-z0-9][a-z0-9-]{0,62}\.baidupcs\.com\z",RegexOptions.CultureInvariant);
    internal static bool Public(IPAddress ip,int version){
        var b=ip.GetAddressBytes();
        if(version==6){
            if(b.Length!=16||(b[0]&0xe0)!=0x20)return false;
            int first=b[0]*256+b[1],second=b[2]*256+b[3];
            return first!=0x2002&&!(first==0x2001&&(second<0x200||second==0xdb8))&&!(first==0x3fff&&second<0x1000);
        }
        if(b.Length!=4||version!=4||b[0] is 0 or 10 or 127 or >=224)return false;
        return !(b[0]==100&&b[1] is >=64 and <=127||b[0]==169&&b[1]==254||
            b[0]==172&&b[1] is >=16 and <=31||b[0]==192&&b[1] is 0 or 88 or 168||
            b[0]==198&&(b[1] is 18 or 19||b[1]==51&&b[2]==100)||b[0]==203&&b[1]==0&&b[2]==113);
    }
    internal static async Task<IPAddress[]> EntryAddresses(string host,int preferred,IPAddress[] system,
        Func<string,int,CancellationToken,Task<IPAddress[]>> lookup,CancellationToken ct){
        var usable=system.Where(ip=>Public(ip,4)||Public(ip,6)).OrderByDescending(ip=>Public(ip,preferred)).ToArray();
        if(usable.Length>0)return usable;
        // Match only a DNS name under a trusted download domain. Never pass a link or a query string.
        if(!Regex.IsMatch(host,@"\A(?:[a-z0-9][a-z0-9-]{0,62}\.)+(?:baidu|baidupcs|bdpcs|bcebos)\.com\z",RegexOptions.CultureInvariant))
            return [];
        foreach(int version in new[]{preferred,preferred==6?4:6}){
            ct.ThrowIfCancellationRequested();
            var ips=await lookup(host,version,ct);
            var result=ips.Where(ip=>Public(ip,version)).ToArray();
            if(result.Length>0)return result;
        }
        return [];
    }
    async Task<IPAddress[]> Resolve(string host,int version,CancellationToken ct){
        var key=(host,version);
        await gate.WaitAsync(ct);
        try{
            if(cache.TryGetValue(key,out var entry)&&entry.Expiry>Environment.TickCount64)return entry.Values;
            var type=version==6?"AAAA":"A";
            using var req=new HttpRequestMessage(HttpMethod.Get,"https://dns.alidns.com/resolve?name="+Uri.EscapeDataString(host)+"&type="+type);
            req.Headers.Accept.ParseAdd("application/dns-json");
            using var reply=await Resolver.SendAsync(req,ct);
            reply.EnsureSuccessStatusCode();
            var doc=JsonNode.Parse(await reply.Content.ReadAsByteArrayAsync(ct));
            var ips=new List<IPAddress>();long ttl=60;
            if(doc!=null&&doc.Num("Status",-1)==0&&doc["TC"]?.GetValue<bool>()!=true&&doc["Answer"] is JsonArray records){
                foreach(var record in records){
                    if(record==null||record.Num("type")!=(version==6?28:1)||record.Str("data").Contains('%')||
                       !IPAddress.TryParse(record.Str("data"),out var ip)||!Public(ip,version))continue;
                    if(!ips.Contains(ip))ips.Add(ip);
                    ttl=Math.Clamp(record.Num("TTL"),0,ttl);
                    if(ips.Count>=8)break;
                }
            }
            var values=ips.ToArray();
            cache[key]=(values,Environment.TickCount64+1000*(values.Length==0?10:ttl));
            return values;
        }catch(Exception ex)when(!ct.IsCancellationRequested&&ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException){
            // Coalesce failed lookups as well, so queued lanes don't serially wait for DNS.
            cache[key]=(Array.Empty<IPAddress>(),Environment.TickCount64+5000);
            throw new HttpRequestException("DNS lookup failed",ex);
        }finally{gate.Release();}
    }
    async ValueTask<Stream> Connect(SocketsHttpConnectionContext context,CancellationToken ct){
        var dest=context.DnsEndPoint;
        if(dest.Port!=443||(!Adaptive&&!Eligible(dest.Host)))throw new HttpRequestException("Invalid CDN endpoint");
        if(family==6&&!Socket.OSSupportsIPv6)throw new HttpRequestException("IPv6 unavailable");
        IPAddress[] ips;
        if(Eligible(dest.Host)){
            try{ips=await Resolve(dest.Host,family,ct);}catch(HttpRequestException)when(Adaptive){ips=[];}
            if(Adaptive&&ips.Length==0)ips=(await Dns.GetHostAddressesAsync(dest.Host,ct)).Where(ip=>Public(ip,family)).ToArray();
        }else{
            // Pan.Secure already validated this HTTPS redirect. Its entry host may be IPv4-only.
            IPAddress[] system;
            try{system=await Dns.GetHostAddressesAsync(dest.Host,ct);}
            catch(SocketException)when(Adaptive){system=[];}
            ips=await EntryAddresses(dest.Host,family,system,Resolve,ct);
        }
        int start=Interlocked.Increment(ref position)&int.MaxValue;
        for(int i=0;i<Math.Min(ips.Length,4);i++){
            ct.ThrowIfCancellationRequested();
            var ip=ips[(start+i)%ips.Length];
            var s=new Socket(ip.AddressFamily,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            try{
                if(nic!=null){
                    var p=nic.GetIPProperties();
                    if(ip.AddressFamily==AddressFamily.InterNetworkV6)
                        s.SetSocketOption(SocketOptionLevel.IPv6,(SocketOptionName)31,p.GetIPv6Properties().Index);
                    else s.SetSocketOption(SocketOptionLevel.IP,(SocketOptionName)31,IPAddress.HostToNetworkOrder(p.GetIPv4Properties().Index));
                }
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(2000);
                await s.ConnectAsync(ip,dest.Port,limit.Token);
                used[ip]=0;Interlocked.Increment(ref connections);
                return new NetworkStream(s,ownsSocket:true);
            }catch(Exception ex)when(ex is SocketException or OperationCanceledException){s.Dispose();ct.ThrowIfCancellationRequested();}
            catch{s.Dispose();throw;}
        }
        throw new HttpRequestException("No reachable CDN address");
    }
    public void Dispose(){Client.Dispose();gate.Dispose();}
}

// Each candidate owns a different missing block. A valid result is a normal checkpoint.
internal sealed class RouteTrial:IDisposable {
    readonly List<CdnRoute> routes=new();
    static int network;
    static RouteTrial(){NetworkChange.NetworkAddressChanged+=(_,_)=>Interlocked.Increment(ref network);}
    readonly int epoch=Volatile.Read(ref network);
    static string ProxyState(){
        try{
            using var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
            return $"{key?.GetValue("ProxyEnable")} {key?.GetValue("ProxyServer")} {key?.GetValue("AutoConfigURL")}";
        }catch(Exception e)when(e is UnauthorizedAccessException or IOException or System.Security.SecurityException){return "";}
    }
    readonly string proxy=ProxyState();
    public CdnRoute? Winner;
    long tick,bytes;
    double baseline;
    int slow;
    public static bool Slow(ref double best,ref int slow,double rate){
        if(best>0&&rate<best*0.36)slow++;else slow=0;
        best=Math.Max(rate,best*0.94);
        return slow>=2;
    }
    public bool Changed(Job j){
        if(epoch!=Volatile.Read(ref network))return true;
        long now=Environment.TickCount64;
        if(now-tick<5000)return false;
        if(proxy!=ProxyState())return true;
        double rate=(j.Saved-bytes)*1000d/(now-tick);
        tick=now;bytes=j.Saved;
        return Slow(ref baseline,ref slow,rate);
    }
    public async Task Pick(Pan pan,Job j,string link,Func<int,byte[],Task> commit,CancellationToken ct){
        j.Route="正在选路";
        foreach(var v in new[]{6,4})if(CdnRoute.Physical(v) is {} nic)routes.Add(new(v,nic));
        routes.Add(new(0,null));
        var dest=new Uri(link);
        if(!HttpClient.DefaultProxy.IsBypassed(dest))routes.Add(new(-1,null));
        var ids=Enumerable.Range(0,Transfer.Count(j.Size)).Where(i=>!j.Parts.ContainsKey(i))
            .Take(routes.Count).ToArray();
        if(ids.Length==0)return;
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(12));
        async Task<(CdnRoute Route,int Index,byte[]? Data,double Rate)> Fetch(CdnRoute path,int i){
            long a=(long)i*Transfer.Block;
            int length=Transfer.Length(j.Size,i);
            var sw=System.Diagnostics.Stopwatch.StartNew();
            try{
                using var r=await pan.Range(link,a,a+length-1,budget.Token,true,path);
                var range=r.Content.Headers.ContentRange;
                if(r.StatusCode!=HttpStatusCode.PartialContent||range==null||range.Unit!="bytes"||
                   range.From!=a||range.To!=a+length-1||range.Length!=j.Size||
                   r.Content.Headers.ContentLength is long n&&n!=length||
                   r.Content.Headers.ContentType?.MediaType is "text/html" or "application/json")
                    return (path,i,null,0);
                var data=new byte[length];
                using var stream=await r.Content.ReadAsStreamAsync(budget.Token);
                await stream.ReadExactlyAsync(data,budget.Token);
                Interlocked.Add(ref j.NetworkBytes,length);
                return(path,i,data,length/Math.Max(0.001,sw.Elapsed.TotalSeconds));
            }catch(Exception ex)when(ex is IOException or HttpRequestException or OperationCanceledException or NetworkInformationException or SocketException){return(path,i,null,0);}
        }
        var tasks=routes.Zip(ids,(r,i)=>Fetch(r,i)).ToList();
        double best=0;
        while(tasks.Count>0){
            var finished=await Task.WhenAny(tasks);
            tasks.Remove(finished);
            var result=await finished;
            if(result.Data==null)continue;
            if(best==0)budget.CancelAfter(300);
            if(result.Rate>best){best=result.Rate;Winner=result.Route;}
            try{await commit(result.Index,result.Data);}
            catch{budget.Cancel();await Task.WhenAll(tasks);throw;}
        }
        ct.ThrowIfCancellationRequested();
        Winner??=routes.First(r=>r.Family==0);
        j.Route=Winner.Label;
        j.CurrentFamily=Winner.Family;
        bytes=j.Saved;tick=Environment.TickCount64;
    }
    public void Dispose(){foreach(var path in routes)path.Dispose();}
}

