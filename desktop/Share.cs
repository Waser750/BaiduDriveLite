using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Web;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
namespace Lite;

internal record ShareLink(string Key,string Code){
    public string Url=>"https://pan.baidu.com/s/"+Key;
    public static ShareLink Parse(string raw,string manual=""){
        if(raw.Length>8192)throw new Problem("分享文字过长");
        var matches=Regex.Matches(raw.Replace("&amp;","&"),@"(?<![a-zA-Z0-9./@:_-])(?:https?://)?(?:pan|yun)\.baidu\.com/(?:s/[A-Za-z0-9_-]+|(?:share|wap)/init)(?:\?[A-Za-z0-9_=&%+.-]+)?(?=$|[\s#，。；：？！、【】（）《》“”‘’<>""',;)\]]|[\u4e00-\u9fff])",RegexOptions.IgnoreCase);
        if(matches.Count!=1)throw new Problem("请粘贴一条百度网盘分享链接，每次处理一个分享");
        var value=matches[0].Value;
        var uri=new Uri(value.Contains("://")?value:"https://"+value);
        var query=HttpUtility.ParseQueryString(uri.Query);
        string key=uri.AbsolutePath.StartsWith("/s/")?uri.AbsolutePath[3..]:"1"+query["surl"];
        if(!Regex.IsMatch(key,@"^1[A-Za-z0-9_-]{4,80}$"))throw new Problem("链接格式无效，请使用百度网盘 /s/1… 分享链接");
        string code=manual.Trim();
        if(code=="")code=query["pwd"]??Regex.Match(raw,@"(?:提取码|提取碼|访问码|密码|口令|pwd)\s*[:：=]?\s*([A-Za-z0-9]{4})(?![a-zA-Z0-9])",RegexOptions.IgnoreCase).Groups[1].Value;
        if(code!=""&&!Regex.IsMatch(code,@"^[a-zA-Z0-9]{4}$"))throw new Problem("提取码应为四位字母或数字");
        return new(key,code);
    }
}

internal interface IShareBrowser:IDisposable {
    Task Navigate(string url,CancellationToken ct);
    Task Interact(Form parent,string url,CancellationToken ct);
    Task<JsonNode> Request(object input,CancellationToken ct);
}
internal sealed class ShareBrowser:Form,IShareBrowser {
    readonly WebView2 view=new(){Dock=DockStyle.Fill,AllowExternalDrop=false};
    readonly Label host=new(){AutoSize=true,Text="百度网盘",Margin=new Padding(10,9,18,0)};
    readonly string folder;
    readonly bool persistent;
    string PendingClear=>Path.Combine(folder,"logout.pending");
    Task? initialization;
    TaskCompletionSource? returning;
    static readonly string script=ReadScript();
    static string ReadScript(){
        using var reader=new StreamReader(typeof(ShareBrowser).Assembly.GetManifestResourceStream("webshare.js")!);
        return reader.ReadToEnd();
    }
    public ShareBrowser(string folder):this(folder,false){}
    ShareBrowser(string folder,bool persistent){
        this.folder=folder;this.persistent=persistent;
        Text="百度网盘  ·  网页验证";Size=new(1080,740);MinimumSize=new(760,490);
        StartPosition=FormStartPosition.CenterParent;
        var bar=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,Padding=new Padding(6),BackColor=Color.White};
        var back=new Button{Text="返回纯净版并刷新",AutoSize=true};
        var reload=new Button{Text="刷新网页",AutoSize=true};
        reload.Click+=(_,_)=>view.Reload();
        back.Click+=(_,_)=>Return();
        bar.Controls.AddRange([host,reload,back]);
        Controls.Add(view);Controls.Add(bar);
        FormClosing+=(_,e)=>{if(e.CloseReason==CloseReason.UserClosing){e.Cancel=true;Return();}};
    }
    void Return(){Hide();returning?.TrySetResult();}
    protected override void Dispose(bool disposing){
        if(disposing)returning?.TrySetCanceled();
        base.Dispose(disposing);
    }
    public static bool Allowed(string value)=>Uri.TryCreate(value,UriKind.Absolute,out var u)&&u.Scheme=="https"&&u.IsDefaultPort&&
        u.UserInfo==""&&u.IdnHost is "pan.baidu.com" or "yun.baidu.com" or "passport.baidu.com" or "wappass.baidu.com" or "accounts.baidu.com" or "verify.baidu.com" or "openapi.baidu.com";
    public bool Private=>view.CoreWebView2.Profile.IsInPrivateModeEnabled;
    internal static string AccountFolder(string home,string user){
        if(!Regex.IsMatch(user,@"\A[1-9][0-9]{0,23}\z"))throw new Problem("无法识别转存账号");
        return Path.Combine(home,"ShareProfiles",user);
    }
    internal static ShareBrowser ForAccount(string home,string user)=>new(AccountFolder(home,user),true);
    internal static async Task ClearAccount(string home,string user){
        string path=AccountFolder(home,user);
        try{
            var attributes=File.GetAttributes(path);
            if(!attributes.HasFlag(FileAttributes.Directory)||attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Unexpected profile folder");
        }catch(Exception ex)when(ex is DirectoryNotFoundException or FileNotFoundException){return;}
        using var isolated=ForAccount(home,user);
        // A failed or interrupted purge must complete before any later navigation.
        File.WriteAllText(isolated.PendingClear,"clear");
        await isolated.Ensure();
    }
    internal static async Task<string> SignOut(Auth auth,string home){
        var user=auth.User;
        string warning="";
        try{
            if(user!="")await ClearAccount(home,user);
        }catch{
            warning="转存网页登录数据未能完全清除，请检查本地目录权限，并重新登录后再次退出。";
        }finally{await auth.Logout();}
        return warning;
    }
    public Task Ensure()=>initialization??=Initialize();
    async Task Initialize(){
        _=Handle;_=view.Handle;
        var transport=Pan.SmartDirect?new CoreWebView2EnvironmentOptions("--no-proxy-server"):null;
        var env=await CoreWebView2Environment.CreateAsync(null,folder,transport);
        ObjectDisposedException.ThrowIf(IsDisposed,this);
        var options=env.CreateCoreWebView2ControllerOptions();
        options.ProfileName="Share";options.IsInPrivateModeEnabled=!persistent;
        await view.EnsureCoreWebView2Async(env,options);
        var core=view.CoreWebView2??throw new Problem("网页组件初始化失败");
        if(Private==persistent)throw new Problem("无法创建指定的独立网页会话");
        if(persistent&&File.Exists(PendingClear)){
            await core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.AllProfile);
            File.Delete(PendingClear);
        }
        var s=core.Settings;
        s.IsWebMessageEnabled=false;s.AreHostObjectsAllowed=false;
        s.IsPasswordAutosaveEnabled=false;s.IsGeneralAutofillEnabled=false;
        s.AreDevToolsEnabled=false;s.AreDefaultContextMenusEnabled=false;
        core.DownloadStarting+=(_,e)=>e.Cancel=true;
        core.LaunchingExternalUriScheme+=(_,e)=>e.Cancel=true;
        core.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
        core.NavigationStarting+=(_,e)=>{if(!Allowed(e.Uri))e.Cancel=true;};
        core.SourceChanged+=(_,_)=>host.Text=Allowed(core.Source)?new Uri(core.Source).Host:"百度网盘";
        core.NewWindowRequested+=(_,e)=>{
            e.Handled=true;
            if(Visible&&e.IsUserInitiated&&Allowed(e.Uri))core.Navigate(e.Uri);
        };
    }
    public async Task Navigate(string url,CancellationToken ct){
        await Ensure();
        var core=view.CoreWebView2;
        var tcs=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        // An in-flight sign-in navigation can finish after the next request has started.
        ulong? navigation=null;
        void Start(object? _,CoreWebView2NavigationStartingEventArgs ev){
            if(ev.Uri==url&&!ev.IsRedirected)navigation=ev.NavigationId;
        }
        void Finish(object? _,CoreWebView2NavigationCompletedEventArgs ev){
            if(ev.NavigationId==navigation)tcs.TrySetResult(ev.IsSuccess);
        }
        core.NavigationStarting+=Start;
        core.NavigationCompleted+=Finish;
        try{
            core.Navigate(url);
            if(!await tcs.Task.WaitAsync(TimeSpan.FromSeconds(30),ct))throw new Problem("百度网页加载失败，请打开分享页重试");
        }catch(TimeoutException){core.Stop();throw new Problem("打开分享页超时，请重试");}
        finally{core.NavigationStarting-=Start;core.NavigationCompleted-=Finish;}
    }
    public async Task Interact(Form parent,string url,CancellationToken ct){
        await Ensure();
        returning=new(TaskCreationOptions.RunContinuationsAsynchronously);
        Location=new Point(parent.Left+(parent.Width-Width)/2,Math.Max(0,parent.Top+(parent.Height-Height)/2));
        Icon=parent.Icon;
        Show(parent);Activate();
        try{view.CoreWebView2.Navigate(url);await returning.Task.WaitAsync(ct);}
        finally{if(!IsDisposed)Hide();returning=null;}
    }
    public async Task<JsonNode> Request(object input,CancellationToken ct){
        var core=view.CoreWebView2;
        if(core==null||!Allowed(core.Source)||new Uri(core.Source).Host!="pan.baidu.com")
            throw new Problem("请完成百度网页登录或验证，再重新预览");
        var slot="__bdl"+Guid.NewGuid().ToString("N");
        var payload=JsonSerializer.Serialize(input,Vault.Json);
        // Data crosses the page boundary as JSON only. Never expose a .NET object or API token.
        var cmd="(()=>{if(location.origin!=='https://pan.baidu.com')return false;window."+slot+"=null;("+script+")("+payload+").then(v=>window."+slot+"=v,()=>window."+slot+"={error:'网页请求未完成，请打开分享页核对',verify:true});return true})()";
        if(await core.ExecuteScriptAsync(cmd)!="true")throw new Problem("网页已切换，请重新预览");
        var deadline=Environment.TickCount64+38000;
        while(Environment.TickCount64<deadline){
            await Task.Delay(130,ct);
            var reply=await core.ExecuteScriptAsync("(()=>{let v=window."+slot+";if(v)delete window."+slot+";return v===undefined?{error:'网页已跳转，请重试'}:v})()");
            if(reply!="null")return JsonNode.Parse(reply)??throw new Problem("网页响应异常");
        }
        throw new Problem("网页响应超时，请先检查网盘中是否已保存");
    }
}
