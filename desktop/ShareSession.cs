using System.Text.Json.Nodes;
namespace Lite;

internal sealed class ShareSession(Form parent,Pan api,string user,IShareBrowser? page=null):IDisposable {
    readonly IShareBrowser browser=page??ShareBrowser.ForAccount(Vault.Home,user);
    readonly Dictionary<string,Shared> known=new();
    readonly HashSet<string> directories=new();
    string session="",key="",share="",owner="",taskId="",target="";
    Shared[] submitted=[];
    bool busy,uncertain;
    record Shared(string Id,string Name,string Path,bool Dir,long Size);
    public void Dispose()=>browser.Dispose();
    void CheckSession(JsonNode p){
        if(session==""||session!=p.Str("session"))throw new Problem("分享预览已变化，请重新打开链接");
    }
    public async Task<object> Handle(string method,JsonNode p,CancellationToken ct){
        if(busy)throw new Problem("上次转存操作尚未结束");
        busy=true;
        try{
            if(method=="share.inspect"){
                var link=ShareLink.Parse(p.Str("text"),p.Str("code"));
                return new{url=link.Url,code=link.Code};
            }
            if(method=="share.web"){
                bool login=p["login"]?.GetValue<bool>()==true;
                var url=login?"https://pan.baidu.com/disk/main":ShareLink.Parse(p.Str("text")).Url;
                await browser.Interact(parent,url,ct);
                if(login&&session!="")await browser.Navigate(new ShareLink(key,"").Url,ct);
                return new{closed=true};
            }
            if(method=="share.preview"){
                var link=ShareLink.Parse(p.Str("text"),p.Str("code"));
                key=link.Key;
                session=owner=share=target=taskId="";
                known.Clear();directories.Clear();submitted=[];uncertain=false;
                await browser.Navigate(link.Url,ct);
                return await List("",1,link.Code,true,ct);
            }
            CheckSession(p);
            if(method=="share.list"){
                string dir=p.Str("dir");
                if(dir!=""&&!directories.Contains(dir))throw new Problem("请选择预览中显示的目录");
                return await List(dir,checked((int)p.Num("page",1)),"",false,ct);
            }
            if(method=="share.status")return await CheckProgress(ct);
            if(method!="share.save")throw new Problem("不支持的操作");
            if(uncertain||submitted.Length>0)throw new Problem("此批文件已提交，请先核对保存目录");
            var ids=p.Arr("ids").Select(x=>x!.ToString()).Distinct().ToArray();
            if(ids.Length is 0 or >100||ids.Any(id=>!known.ContainsKey(id)))throw new Problem("请从预览中选择 1 至 100 项");
            var files=ids.Select(id=>known[id]).ToArray();
            if(files.Select(f=>f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=files.Length||
                files.Any(f=>files.Any(d=>d.Dir&&f.Path.StartsWith(d.Path+"/",StringComparison.Ordinal))))
                throw new Problem("请避免选择同名项，或同时勾选文件夹和其中的文件");
            var path=p.Str("path");
            if(!path.StartsWith('/')||path.Contains('\\')||path.Split('/').Any(x=>x is "." or ".."))throw new Problem("目录无效");
            var existing=await api.Children(path,ct);
            if(files.Any(f=>existing.Any(e=>string.Equals(e.Name,f.Name,StringComparison.OrdinalIgnoreCase))))
                throw new Problem("目标目录存在同名项，请换个目录或新建文件夹。本次尚未提交");
            uncertain=true;
            var reply=await browser.Request(new{action="save",user,share,owner,ids,path},ct);
            if(reply["error"]!=null){
                if(reply["login"]!=null||reply["rejected"]!=null)uncertain=false;
                else return new{error=reply.Str("error")+"。请先检查目标目录，避免重复提交",ambiguous=true};
                return reply;
            }
            if(reply["task"]==null)return new{error="未收到转存状态，请先核对目标目录",ambiguous=true};
            target=path;taskId=reply.Str("task");submitted=files;uncertain=false;
            return new{accepted=true};
        }finally{busy=false;}
    }
    async Task<object> List(string dir,int page,string code,bool verify,CancellationToken ct){
        if(page<1||page>10000)throw new Problem("无效页码");
        var r=await browser.Request(new{action="list",key,dir,page,share,owner,verify,code},ct);
        if(r["error"]!=null)return r;
        if(r.Str("owner")==""||r.Str("share")==""||(session!=""&&(r.Str("owner")!=owner||r.Str("share")!=share)))
            throw new Problem("分享信息变化，请重新预览");
        owner=r.Str("owner");share=r.Str("share");
        if(session=="")session=Guid.NewGuid().ToString("N");
        foreach(var item in r.Arr("list")){
            var n=item??throw new Problem("分享文件信息不完整");
            var f=new Shared(n.Str("id"),n.Str("name"),n.Str("path"),n["dir"]!.GetValue<bool>(),n.Num("size"));
            if(!ulong.TryParse(f.Id,out _)||f.Name.Contains('/')||f.Name is "." or ".."||!f.Path.StartsWith('/'))throw new Problem("分享文件信息有误");
            if(known.TryGetValue(f.Id,out var old)&&old!=f)throw new Problem("分享内容已变化，请重新预览");
            known[f.Id]=f;
            if(f.Dir)directories.Add(f.Path);
        }
        return new{session,list=r["list"],more=r["more"]};
    }
    async Task<object> CheckProgress(CancellationToken ct){
        if(submitted.Length==0)throw new Problem("没有待核对的转存任务");
        if(taskId!="0"){
            var r=await browser.Request(new{action="poll",user,task=taskId,share,owner},ct);
            if(r["error"]!=null)return r;
            if(r["done"]?.GetValue<bool>()!=true)return new{pending=true,progress=r.Str("progress")};
            taskId="0";
        }
        var saved=await api.Children(target,ct);
        var items=saved.Where(x=>submitted.Any(f=>x.Name==f.Name&&x.Dir==f.Dir&&(f.Dir||f.Size==x.Size))).ToArray();
        int count=items.Length;
        return new{done=count==submitted.Length,count,total=submitted.Length,items};
    }
}
