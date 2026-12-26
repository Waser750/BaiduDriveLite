using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Lite;
internal static class Program {
    [STAThread]
    static void Main(){
        using var single=new Mutex(true,"Local\\BaiduDriveLite.v1",out bool first);
        if(!first){MessageBox.Show("客户端已在运行。","Baidu Drive Lite");return;}
        ApplicationConfiguration.Initialize();
        try{Application.Run(new MainWindow(Vault.Home));}catch(Exception e){MessageBox.Show(Problem.Explain(e),"Baidu Drive Lite");}
    }
}
internal class MainWindow:Form {
    const string Origin="https://app.bdlite.invalid/";
    readonly WebView2 web=new(){Dock=DockStyle.Fill};
    readonly CancellationTokenSource life=new();
    readonly string home;
    readonly Auth auth;
    readonly Pan api;
    WorkQueue? queue;
    ShareSession? shares;
    Preview? preview;
    object? profile;
    bool exiting,ready,loginBusy;
    Task<string>? logoutTask;
    string PrefPath=>Path.Combine(home,"preferences.dat");
    Prefs prefs;
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr handle,int attribute,ref int value,int size);
    void PaintFrame(bool dark){
        BackColor=web.DefaultBackgroundColor=dark?Color.FromArgb(23,27,35):Color.White;
        if(IsHandleCreated&&OperatingSystem.IsWindowsVersionAtLeast(10,0,17763)){
            int flag=dark?1:0;
            DwmSetWindowAttribute(Handle,OperatingSystem.IsWindowsVersionAtLeast(10,0,18985)?20:19,ref flag,sizeof(int));
        }
    }
    static bool SystemDark(){
        try{return Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1) is 0;}
        catch{return false;}
    }
    public MainWindow(string home){
        this.home=home;auth=new(home);
        Text="Baidu Drive Lite";
        using(var icons=typeof(MainWindow).Assembly.GetManifestResourceStream("BaiduDriveLite.ui.drive.ico")!)
            Icon=new Icon(icons,SystemInformation.IconSize);
        Disposed+=(_,_)=>Icon?.Dispose();
        AutoScaleMode=AutoScaleMode.Dpi;
        StartPosition=FormStartPosition.CenterScreen;
        WindowLayout.Attach(this,Path.Combine(home,"window.dat"));
        api=new(auth);
        prefs=Prefs.Load(PrefPath);
        Pan.SmartDirect=prefs.BypassProxy;
        bool dark=prefs.Theme=="dark"||prefs.Theme=="system"&&SystemDark();
        PaintFrame(dark);
        HandleCreated+=(_,_)=>PaintFrame(dark);
        Controls.Add(web);
        Shown+=async (_,_)=>{
            try{
                var env=await CoreWebView2Environment.CreateAsync(null,Path.Combine(home,"WebView"));
                await web.EnsureCoreWebView2Async(env);
                if(exiting)return;
                var core=web.CoreWebView2;
                core.Profile.PreferredColorScheme=CoreWebView2PreferredColorScheme.Auto;
                var settings=core.Settings;
                settings.AreDefaultContextMenusEnabled=false;settings.AreDevToolsEnabled=false;
                settings.IsPasswordAutosaveEnabled=false;settings.IsGeneralAutofillEnabled=false;
                settings.IsStatusBarEnabled=false;settings.AreHostObjectsAllowed=false;
                core.NewWindowRequested+=(_,e)=>e.Handled=true;
                core.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
                core.NavigationStarting+=(_,e)=>{
                    e.Cancel=e.Uri!=Origin+"index.html";
                    if(!e.Cancel)ClosePreview();
                };
                core.DownloadStarting+=(_,e)=>e.Cancel=true;
                core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
                core.WebResourceRequested+=async (_,e)=>{
                    string name=e.Request.Uri.StartsWith(Origin,StringComparison.Ordinal)?e.Request.Uri[Origin.Length..]:"";
                    if(name.StartsWith(Preview.Prefix,StringComparison.Ordinal)){
                        var pending=e.GetDeferral();
                        try{
                            var active=preview;
                            var headers=e.Request.Headers;
                            var range=headers.Contains("Range")?headers.GetHeader("Range"):null;
                            Preview.Response reply;
                            try{
                                reply=active==null?new(404,"Not Found",""):
                                    await active.Media(name[Preview.Prefix.Length..],e.Request.Method,range);
                            }catch(OperationCanceledException){reply=new(408,"Request Timeout","");}
                            catch(Exception){reply=new(502,"Bad Gateway","");}
                            if(active!=preview||exiting)reply=new(410,"Gone","");
                            e.Response=env.CreateWebResourceResponse(reply.Bytes==null?null:new MemoryStream(reply.Bytes,false),
                                reply.Status,reply.Reason,reply.Headers+"Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nContent-Security-Policy: default-src 'none'\r\n");
                        }catch(Exception ex)when(exiting||ex is COMException or InvalidOperationException){}
                        finally{try{pending.Complete();}catch(Exception ex)when(exiting||ex is COMException or InvalidOperationException){}}
                        return;
                    }
                    string type=name switch{
                        "index.html"=>"text/html","app.css" or "preview.css"=>"text/css",
                        "app.js" or "share.js" or "preview.js" or "documents.js" or
                        "formats.js" or "legacy.js" or "pdf.js" or "pdf.worker.js" or
                        "pdf.mjs" or "pdf.worker.mjs" or "pdfmaps.js"=>"text/javascript",
                        "logo.png"=>"image/png",_=>""
                    };
                    var stream=type==""?null:Assembly.GetExecutingAssembly().GetManifestResourceStream("BaiduDriveLite.ui."+name);
                    if(name=="index.html"&&stream!=null){
                        using var reader=new StreamReader(stream);
                        var html=reader.ReadToEnd().Replace("data-theme=\"system\"",$"data-theme=\"{Prefs.NormalizeTheme(prefs.Theme)}\"");
                        stream=new MemoryStream(Encoding.UTF8.GetBytes(html));
                    }
                    e.Response=env.CreateWebResourceResponse(stream,stream==null?404:200,stream==null?"Not Found":"OK",
                        "Content-Type: "+type+"\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\n"+
                        "Content-Security-Policy: default-src 'none'; img-src 'self' blob: data:; media-src 'self' blob:; "+
                        "worker-src 'self' blob:; font-src 'self' blob: data:; connect-src 'self' blob:; "+
                        "script-src 'self'; style-src 'self' 'unsafe-inline'; form-action 'none'; base-uri 'none'\r\n");
                };
                core.WebMessageReceived+=Message;
                core.Navigate(Origin+"index.html");
            }catch(Exception e){MessageBox.Show(Problem.Explain(e),Text);Close();}
        };
        FormClosing+=async (_,e)=>{
            if(ready)return;
            e.Cancel=true;
            if(exiting)return;
            exiting=true;Enabled=false;Text="正在保存传输进度…";life.Cancel();ClosePreview();shares?.Dispose();shares=null;
            try{
                if(logoutTask!=null){
                    string warning=await logoutTask;
                    if(warning!="")MessageBox.Show(warning,Text);
                }else if(queue!=null)await queue.Stop();
            }catch(Exception err){MessageBox.Show(Problem.Explain(err),Text);}
            ready=true;BeginInvoke(Close);
        };
    }
    async void Message(object? sender,CoreWebView2WebMessageReceivedEventArgs e){
        if(exiting||e.Source!=Origin+"index.html")return;
        int id=0;object result;
        try{
            var req=JsonNode.Parse(e.WebMessageAsJson)!;id=(int)req.Num("id");
            var value=await Dispatch(req.Str("method"),req["params"]??new JsonObject());
            result=new{id,value};
        }catch(Exception x){
            var expired=x is Problem {Code: 20037 or 20039 or 20040 or 110 or 111 or -6};
            result=new{id,error=Problem.Explain(x),code=expired?"NEED_LOGIN":"ERROR"};
        }
        if(!exiting)web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(result,Vault.Json));
    }
    object SetProfile(JsonNode info){
        if(auth.User==""||auth.User!=info.Str("uk"))throw new Problem("账号不一致，请重新登录",20040);
        queue=new WorkQueue(Path.Combine(home,"tasks",auth.User),api){DirectDownload=prefs.BypassProxy,CdnFamily=prefs.CdnFamily};
        return profile=new{loggedIn=true,skippedRecords=queue.SkippedRecords,nickname=info.Str("netdisk_name",info.Str("baidu_name","百度用户")),
            memberLabel=info.Num("vip_type") switch{2=>"超级会员 SVIP",1=>"会员 VIP",_=>"普通用户"}};
    }
    string? PickFolder(string title,string initial=""){
        using var dlg=new FolderBrowserDialog{Description=title,UseDescriptionForTitle=true,InitialDirectory=initial};
        return dlg.ShowDialog(this)==DialogResult.OK?dlg.SelectedPath:null;
    }
    void ClosePreview(){
        var previous=preview;
        preview=null;
        previous?.Dispose();
    }
    async Task<string> SignOut(){
        ClosePreview();
        shares?.Dispose();shares=null;
        var previous=queue;queue=null;profile=null;
        string warning="";
        try{if(previous!=null)await previous.Stop();}
        catch{warning="部分任务的暂停状态未能保存。";}
        return warning+(await ShareBrowser.SignOut(auth,home));
    }
    async Task<object?> Dispatch(string m,JsonNode p){
        var ct=life.Token;
        if(logoutTask!=null)throw new Problem("正在清除登录数据，请稍候");
        if(m=="theme.preview"){
            PaintFrame(p["dark"]?.GetValue<bool>()==true);
            return null;
        }
        if(m=="auth.verify"){
            ClosePreview();
            if(!auth.Load())return new{loggedIn=false};
            return SetProfile(await Pan.Info(await auth.Token(ct),ct));
        }
        if(m=="auth.login"){
            if(loginBusy)throw new Problem("请先完成浏览器授权");
            loginBusy=true;
            try{
                ClosePreview();
                shares?.Dispose();shares=null;
                if(queue!=null){await queue.Stop();queue=null;profile=null;}
                return SetProfile(await auth.Connect(p.Str("key").Trim(),p.Str("secret").Trim(),ct));
            }finally{loginBusy=false;}
        }
        if(m=="auth.logout"){
            if(loginBusy)throw new Problem("请先完成浏览器授权");
            logoutTask=SignOut();
            try{return new{warning=await logoutTask};}
            finally{logoutTask=null;}
        }
        var q=queue??throw new Problem("请重新登录",20040);
        if(m.StartsWith("share.",StringComparison.Ordinal)){
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            if(q!=queue||loginBusy||logoutTask!=null)throw new Problem("账号已切换，请重新打开分享");
            shares??=new ShareSession(this,api,auth.User,ShareBrowser.ForAccount(home,auth.User));
            return await shares.Handle(m,p,ct);
        }
        var path=p.Str("pdirFid","/");
        var jobs=new List<Job>();
        switch(m){
            case "previewOpen":
                if(loginBusy||auth.User=="")throw new Problem("请先完成登录");
                var file=p["file"]?.Deserialize<Entry>(Vault.Json)??throw new Problem("请选择文件");
                ClosePreview();
                preview=new Preview(api,file,prefs);
                return new{preview.Token,url=Origin+Preview.Prefix+preview.Token,preview.Size};
            case "previewRead":
                var active=preview;
                if(active==null||active.Token!=p.Str("token"))throw new Problem("预览已关闭");
                var bytes=await active.Read(p.Num("offset",-1),p.Num("length",-1));
                if(active!=preview)throw new Problem("预览已关闭");
                return Convert.ToBase64String(bytes);
            case "previewClose":
                if(preview!=null&&preview.Token==p.Str("token"))ClosePreview();
                return null;
            case "auth.status":return profile;
            case "auth.quota":
                var cap=await api.Call("https://pan.baidu.com/api/quota","",new(){{"checkfree","1"},{"checkexpire","1"}},ct);
                return new{used=cap.Num("used"),total=cap.Num("total")};
            case "prefs":return prefs;
            case "pickDir":return PickFolder("选择下载目录",prefs.DownloadDir);
            case "settings":
                var segments=(int)p.Num("downloadSegments");
                if(segments is not (1 or 2 or 4 or 8))throw new Problem("无效的并发数");
                long family=p.Num("cdnFamily");
                if(family is not (0 or 4 or 6))throw new Problem("无效的下载线路");
                string folder=p.Str("downloadDir");
                if(!Path.IsPathFullyQualified(folder))throw new Problem("请选择有效的本地目录");
                Directory.CreateDirectory(folder);
                var next=new Prefs(folder,segments,family==0&&p["directDownload"]?.GetValue<bool>()==true,(int)family,Prefs.NormalizeTheme(p.Str("theme",prefs.Theme)));
                Vault.Save(PrefPath,next);
                if(next.BypassProxy!=prefs.BypassProxy||next.CdnFamily!=prefs.CdnFamily)ClosePreview();
                if(next.BypassProxy!=prefs.BypassProxy){shares?.Dispose();shares=null;}
                Pan.SmartDirect=next.BypassProxy;
                q.DirectDownload=next.BypassProxy;q.CdnFamily=next.CdnFamily;return prefs=next;
            case "openDir":
                string target=p.Str("id")==""?prefs.DownloadDir:Path.GetDirectoryName(q.Jobs.Single(x=>x.Id==p.Str("id")).Local)!;
                Directory.CreateDirectory(target);
                Process.Start(new ProcessStartInfo("explorer.exe"){ArgumentList={target}});return null;
            case "fs.list":case "fs.search":
                var (rows,more)=await api.List(path,(int)p.Num("page",1),100,p.Str("sort"),p.Str("keyword"),ct);
                return new{list=rows,hasMore=more,total=p.Num("page",1)==1&&!more?rows.Count:-1};
            case "fs.mkdir":
                var dir=Pan.Child(path,p.Str("name"));await api.Mkdir(dir,ct);return new{fid=dir};
            case "fs.rename":
                await api.Manage("rename",[p.Str("fid")],"",p.Str("name"),ct);return null;
            case "fs.move":case "fs.copy":case "fs.remove":
                await api.Manage(m=="fs.remove"?"delete":m[3..],p.Arr("fids").Select(x=>x!.ToString()).ToArray(),p.Str("toFid"),"",ct);return null;
            case "upload":
                q.EnsureCanAdd();
                string[] picks;
                if(p["folder"]!.GetValue<bool>()){
                    var src=PickFolder("选择上传文件夹");if(src==null)return false;picks=[src];
                }else{
                    using var dlg=new OpenFileDialog{Multiselect=true,Title="选择上传文件"};
                    if(dlg.ShowDialog(this)!=DialogResult.OK)return false;picks=dlg.FileNames;
                }
                foreach(var src in picks)await new Files(api).Upload(src,path,jobs,ct);
                q.Add(jobs);return true;
            case "download":
                q.EnsureCanAdd();
                foreach(var item in p.Arr("items")){
                    var f=item!.Deserialize<Entry>(Vault.Json)!;
                    await new Files(api).Download(f,prefs.DownloadDir,prefs.DownloadSegments,jobs,ct);
                }
                if(jobs.Count==0)return new[]{"folder"};
                return q.Add(jobs);
            case "tasks":return q.Jobs.AsEnumerable().Reverse().Select(x=>x.View()).ToArray();
            case "transfer.retry":case "transfer.resume":case "transfer.pause":case "transfer.cancel":case "transfer.clear":
                await q.Control(m[9..],p.Str("id"),prefs.DownloadSegments);return null;
        }
        throw new Problem("未知操作");
    }
}
