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
    public int SkippedRecords {get;private set;}
    bool readBlocked;
    public bool DirectDownload {get;set;}
    public int CdnFamily {get;set;}
    Job? active;
    Task? runner;
    CancellationTokenSource? cancel;
    bool stopping;
    // Keep the actual transfer outcome separate from a failed status checkpoint.
    readonly Dictionary<string,string> unsaved=new();
    static void Validate(Job j){
        if(j.Id is not {Length:32}||!Guid.TryParseExact(j.Id,"N",out _)||
           j.Kind is not ("upload" or "download")||string.IsNullOrWhiteSpace(j.Remote)||
           string.IsNullOrWhiteSpace(j.Local)||!Path.IsPathFullyQualified(j.Local)||
           j.Local.Contains('\0')||Path.GetFileName(j.Local).Length==0||
           (j.Kind=="download"&&string.Equals(Path.GetFileName(j.Local),".bdl-"+j.Id+".part",StringComparison.OrdinalIgnoreCase))||
           j.Size<0||j.Size>(long)int.MaxValue*Transfer.Block||j.Saved<0||j.Saved>j.Size||
           j.Parts==null||j.Parts.Any(p=>p.Key<0||p.Key>=Transfer.Count(j.Size)||string.IsNullOrEmpty(p.Value))||
           j.Status is not ("pending" or "running" or "paused" or "error" or "done"))
            throw new Problem("任务记录异常");
    }
    public WorkQueue(string directory,Pan client){
        root=directory;api=client;
        Directory.CreateDirectory(root);
        var loaded=new List<(DateTime Created,Job Item)>();
        foreach(var f in Directory.GetFiles(root,"*.job")){
            try{
                var created=File.GetCreationTimeUtc(f);
                var j=Vault.Read<Job>(f);
                if(j==null)throw new IOException("暂时无法读取任务记录");
                Validate(j);
                if(j.Id+".job"!=Path.GetFileName(f))throw new Problem("任务编号异常");
                if(j.Status is "pending" or "running")j.Status="paused";
                loaded.Add((created,j));
            }catch(Exception ex) when(ex is Problem or IOException or UnauthorizedAccessException
                                         or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException){
                // A failed read can be temporary. Leave this record and its partial file in place.
                SkippedRecords++;
                if(ex is IOException or UnauthorizedAccessException)readBlocked=true;
            }
        }
        Jobs.AddRange(loaded.OrderBy(row=>row.Created).Select(row=>row.Item));
    }
    string Record(Job j)=>Path.Combine(root,j.Id+".job");
    void Save(Job j)=>Vault.Save(Record(j),j);
    void SaveStatus(Job j){
        if(unsaved.TryGetValue(j.Id,out var original))j.Error=original;
        try{Save(j);unsaved.Remove(j.Id);}
        catch{
            unsaved.TryAdd(j.Id,j.Error);
            j.Error="任务记录写入失败，请检查磁盘空间和写入权限"+(string.IsNullOrEmpty(j.Error)?"":"。"+j.Error);
            throw;
        }
    }
    void Remove(Job j,bool discardPartial){
        var path=Record(j);
        // Leave the partial alone if a locked record prevents cancellation.
        bool hasPartial=discardPartial&&j.Kind=="download"&&File.Exists(j.Temp);
        var previous=hasPartial?File.ReadAllBytes(path):null;
        File.Delete(path+".new");
        File.Delete(path);
        if(previous!=null){
            try{File.Delete(j.Temp);}
            catch{
                // The part may itself be in use. Restore the exact encrypted record.
                try{
                    using var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                    f.Write(previous);f.Flush(true);
                }catch{
                    readBlocked=true;
                    throw new Problem("取消失败，分片和任务记录未能同步。请备份数据并检查写入权限后重启");
                }
                throw;
            }
        }
        Jobs.Remove(j);unsaved.Remove(j.Id);
    }
    public void EnsureCanAdd(){
        if(stopping)throw new Problem("正在退出");
        if(readBlocked)throw new Problem("有任务记录被占用或不可读，请检查文件权限、解除占用并重启后再添加");
    }
    public string[] Add(List<Job> list){
        EnsureCanAdd();
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string Key(Job x)=>x.Kind=="download"?"d"+x.Local:"u"+x.Remote;
        foreach(var x in Jobs.Where(x=>x.Status!="done"))paths.Add(Key(x));
        foreach(var j in list)if(!paths.Add(Key(j)))throw new Problem("已存在相同目标的任务，请查看传输记录");
        var ids=new HashSet<string>(Jobs.Select(j=>j.Id),StringComparer.OrdinalIgnoreCase);
        foreach(var j in list){
            Validate(j);
            if(!ids.Add(j.Id))throw new Problem("任务编号已占用，请重新添加");
        }
        var staged=new List<Job>();
        try{
            foreach(var j in list){Vault.Save(Record(j),j,createOnly:true);staged.Add(j);}
        }catch{
            bool incomplete=false;
            foreach(var j in staged){
                try{File.Delete(Record(j));}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException){incomplete=true;}
            }
            if(incomplete){readBlocked=true;throw new Problem("添加失败，部分记录可能残留，请重启后核对传输记录");}
            throw;
        }
        Jobs.AddRange(list);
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
            try{SaveStatus(j);}catch{ /* The task shows the error. Stop will retry the checkpoint. */ }
            cancel?.Dispose();cancel=null;active=null;Pump();
        }
    }
    public async Task Stop(){
        stopping=true;
        cancel?.Cancel();
        if(runner!=null)await runner;
        foreach(var job in Jobs.Where(x=>x.Status=="pending"||unsaved.ContainsKey(x.Id))){
            if(job.Status=="pending")job.Status="paused";
            try{SaveStatus(job);}catch{ /* Drain all pending writes before reporting. */ }
        }
        if(unsaved.Count!=0)throw new Problem("部分任务状态未能保存，请检查磁盘空间和写入权限");
    }
    public async Task Control(string command,string id,int threads){
        if(stopping)throw new Problem("正在退出");
        var j=Jobs.Single(x=>x.Id==id);
        if(command is "pause" or "cancel"){
            if(j==active){cancel?.Cancel();if(runner!=null)await runner;}
            if(stopping||!Jobs.Contains(j))return;
            if(command=="cancel"&&j.Status!="done"){
                Remove(j,discardPartial:true);return;
            }
            if(j.Status=="pending"){j.Status="paused";SaveStatus(j);}
        }else if(command=="clear"&&j.Status=="done"){
            Remove(j,discardPartial:false);
        }else if(command is "retry" or "resume"&&j.Status is "paused" or "error"){
            var previous=(j.Threads,j.Status,j.Error);
            j.Threads=threads;j.Status="pending";j.Error="";
            try{Save(j);}catch{(j.Threads,j.Status,j.Error)=previous;throw;}
            unsaved.Remove(j.Id);Pump();
        }
    }
}

internal class Files(Pan api){
    static void SafeDirectory(string path){
        for(var d=new DirectoryInfo(path);d!=null;d=d.Parent)
            if(d.Exists&&d.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new Problem("目标含有文件系统链接，请换一个直接路径");
        Directory.CreateDirectory(path);
    }
    // Windows limits each component to 255 UTF-16 code units on NTFS.
    // Retain the extension when it fits and never cut a surrogate pair.
    static string Numbered(string name,int number,bool folder){
        var suffix=$" ({number})";
        var extension=folder?"":Path.GetExtension(name);
        if(extension.Length==name.Length||extension.Length+suffix.Length>253)extension="";
        int end=Math.Min(name.Length-extension.Length,255-suffix.Length-extension.Length);
        if(end>0&&char.IsHighSurrogate(name[end-1]))end--;
        var result=name[..end]+suffix+extension;
        Pan.Child("/",result);
        return result;
    }
    public async Task Download(Entry entry,string directory,int threads,List<Job> jobs,CancellationToken ct,int depth=0){
        var planned=new HashSet<string>(jobs.Select(j=>j.Local),StringComparer.OrdinalIgnoreCase);
        await Plan(entry,directory,threads,jobs,ct,depth,planned);
    }
    async Task Plan(Entry entry,string directory,int threads,List<Job> jobs,CancellationToken ct,int depth,HashSet<string> planned){
        ct.ThrowIfCancellationRequested();
        if(depth>100)throw new Problem("目录层级太深");
        Pan.Child("/",entry.Name);
        var local=Path.Combine(directory,entry.Name);
        bool Taken()=>planned.Contains(local)||File.Exists(local)||Directory.Exists(local);
        if(entry.Dir){
            if(planned.Contains(local)||File.Exists(local))
                for(int i=1;Taken();i++)local=Path.Combine(directory,Numbered(entry.Name,i,true));
            SafeDirectory(local);
            foreach(var f in await api.Children(entry.Fid,ct)){
                if(f.Fid!=Pan.Child(entry.Fid,f.Name))throw new Problem("子目录路径不一致");
                await Plan(f,local,threads,jobs,ct,depth+1,planned);
            }
        }else{
            SafeDirectory(directory);
            for(int i=1;Taken();i++)local=Path.Combine(directory,Numbered(entry.Name,i,false));
            planned.Add(local);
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
