using System.Text.Json.Nodes;

namespace Lite;

internal record Prefs(string DownloadDir,int DownloadSegments,bool DirectDownload=false,int CdnFamily=-1,string Theme="system"){
    public bool BypassProxy=>DirectDownload||CdnFamily is 4 or 6;
    public static string NormalizeTheme(string? mode)=>mode is "light" or "dark"?mode:"system";
    public static Prefs Load(string path){
        var saved=Vault.Read<Prefs>(path);
        if(saved==null)return new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads","BaiduDriveLite"),8,false,6);
        // Pre-route settings did not include an address family. Keep explicit routes and the destination.
        saved=saved with {Theme=NormalizeTheme(saved.Theme)};
        if(saved.CdnFamily!=-1)return saved;
        return saved.DirectDownload?saved with{CdnFamily=0}:saved with{DownloadSegments=8,CdnFamily=6};
    }
}

internal class WorkQueue {
    readonly Pan api;
    readonly string root;
    public List<Job> Jobs=new();
    public bool DirectDownload {get;set;}
    public int CdnFamily {get;set;}
    Job? active;
    Task? runner;
    CancellationTokenSource? cancel;
    bool stopping;
    public WorkQueue(string directory,Pan client){
        root=directory;api=client;
        Directory.CreateDirectory(root);
        foreach(var f in Directory.GetFiles(root,"*.job").OrderBy(File.GetCreationTimeUtc)){
            var j=Vault.Read<Job>(f)!;
            if(j.Id+".job"!=Path.GetFileName(f))throw new Problem("任务编号异常");
            if(j.Status is "pending" or "running")j.Status="paused";
            Jobs.Add(j);
        }
    }
    string Record(Job j)=>Path.Combine(root,j.Id+".job");
    void Save(Job j)=>Vault.Save(Record(j),j);
    public string[] Add(List<Job> list){
        if(stopping)throw new Problem("正在退出");
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string Key(Job x)=>x.Kind=="download"?"d"+x.Local:"u"+x.Remote;
        foreach(var x in Jobs.Where(x=>x.Status!="done"))paths.Add(Key(x));
        foreach(var j in list)if(!paths.Add(Key(j)))throw new Problem("已存在相同目标的任务，请查看传输记录");
        foreach(var j in list){Save(j);Jobs.Add(j);}
        Pump();
        return list.Select(j=>j.Id).ToArray();
    }
    void Pump(){
        if(stopping||active!=null)return;
        var j=Jobs.FirstOrDefault(x=>x.Status=="pending");
        if(j==null)return;
        active=j;cancel=new();runner=Run(j,cancel.Token);
    }
    async Task Run(Job j,CancellationToken ct){
        j.DirectDownload=DirectDownload;
        j.Family=j.Kind=="download"?CdnFamily:0;
        j.Smart=j.Family==6;
        j.AutoFallback=false;
        j.CurrentFamily=j.Family;
        j.Fast=j.Weighted=j.Threads==8;
        j.Attempts++;j.Status="running";j.Error="";
        try{await Task.Run(()=>new Transfer(api).Run(j,()=>Save(j),ct));j.Status="done";}
        catch(Exception e) when(ct.IsCancellationRequested){j.Status="paused";j.Error="";_ = e;}
        catch(Exception ex){
            j.Status="error";j.Error=Problem.Explain(ex);
            if(j.Family!=0&&!j.AutoFallback&&ex is HttpRequestException or OperationCanceledException)
                j.Error+=$"。若公网 IPv{j.Family} 不可用，请改为跟随系统后重试";
        }
        finally{
            try{Save(j);}catch{j.Status="error";j.Error="任务记录写入失败，请检查磁盘空间";}
            cancel?.Dispose();cancel=null;active=null;Pump();
        }
    }
    public async Task Stop(){
        stopping=true;
        foreach(var job in Jobs.Where(x=>x.Status=="pending")){job.Status="paused";Save(job);}
        cancel?.Cancel();
        if(runner!=null)await runner;
    }
    public async Task Control(string command,string id,int threads){
        var j=Jobs.Single(x=>x.Id==id);
        if(command is "pause" or "cancel"){
            if(j==active){cancel?.Cancel();if(runner!=null)await runner;}
            if(!Jobs.Contains(j))return;
            if(command=="cancel"&&j.Status!="done"){
                if(j.Kind=="download"&&File.Exists(j.Temp))File.Delete(j.Temp);
                Vault.Forget(Record(j));Jobs.Remove(j);return;
            }
            if(j.Status=="pending"){j.Status="paused";Save(j);}
        }else if(command=="clear"&&j.Status=="done"){
            Vault.Forget(Record(j));Jobs.Remove(j);
        }else if(command is "retry" or "resume"&&j.Status is "paused" or "error"){
            j.Threads=threads;j.Status="pending";j.Error="";Save(j);Pump();
        }
    }
}

internal class Files(Pan api){
    static void SafeDirectory(string path){
        for(var d=new DirectoryInfo(path);d!=null;d=d.Parent)
            if(d.Exists&&d.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new Problem("目标含有文件系统链接，请换一个直接路径");
        Directory.CreateDirectory(path);
    }
    public async Task Download(Entry entry,string directory,int threads,List<Job> jobs,CancellationToken ct,int depth=0){
        if(depth>100)throw new Problem("目录层级太深");
        Pan.Child("/",entry.Name);
        var local=Path.Combine(directory,entry.Name);
        if(entry.Dir){
            SafeDirectory(local);
            foreach(var f in await api.Children(entry.Fid,ct)){
                if(f.Fid!=Pan.Child(entry.Fid,f.Name))throw new Problem("子目录路径不一致");
                await Download(f,local,threads,jobs,ct,depth+1);
            }
        }else{
            SafeDirectory(directory);
            if(File.Exists(local)||Directory.Exists(local)){
                var stem=Path.GetFileNameWithoutExtension(entry.Name);var ext=Path.GetExtension(entry.Name);
                for(int i=1;File.Exists(local)||Directory.Exists(local);i++)local=Path.Combine(directory,$"{stem} ({i}){ext}");
            }
            jobs.Add(Job.NewDownload(entry,local,threads));
        }
    }
    public async Task Upload(string local,string directory,List<Job> jobs,CancellationToken ct,int depth=0){
        ct.ThrowIfCancellationRequested();
        if(depth>100)throw new Problem("目录层级太深");
        var attr=File.GetAttributes(local);
        if(attr.HasFlag(FileAttributes.ReparsePoint))throw new Problem("不自动上传文件系统链接");
        var path=Pan.Child(directory,Path.GetFileName(local));
        if(!attr.HasFlag(FileAttributes.Directory)){jobs.Add(Job.NewUpload(local,path));return;}
        await api.Mkdir(path,ct);
        foreach(var child in Directory.EnumerateFileSystemEntries(local))await Upload(child,path,jobs,ct,depth+1);
    }
}
