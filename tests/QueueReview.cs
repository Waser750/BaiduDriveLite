using Lite;
using System.Text.Json.Nodes;

// Use only synthetic metadata and byte ranges. No account, filesystem profile, or real service.
internal static class QueueReview {
    sealed class LocalPan():FakePan([7]) {
        public readonly TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Continue=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Calls;
        public override async Task<(JsonNode Data,string Link)> Meta(string id,CancellationToken ct) {
            Interlocked.Increment(ref Calls);
            Entered.TrySetResult();
            await Continue.Task.WaitAsync(TimeSpan.FromSeconds(8),ct);
            return (new JsonObject {["path"]="/test.bin",["fs_id"]=1,["size"]=0},"offline");
        }
        public override Task<List<Entry>> Children(string dir,CancellationToken ct)=>
            Task.FromResult(new List<Entry>{Item("inside.txt") with{Fid=dir+"/inside.txt"}});
    }
    static Entry Item(string name)=>new("/"+name,"1",name,false,0,0,"");
    static Job Make(string dir,string file="test.bin")=>new(){Local=Path.Combine(dir,file),Remote="/"+file,
        RemoteId="1",Status="paused"};
    static string Record(string dir,Job j)=>Path.Combine(dir,j.Id+".job");
    static void Require(bool ok,string reason){if(!ok)throw new Exception(reason);}
    static async Task<bool> Reject(Func<Task> op) {
        try {await op();return false;}
        catch(Exception e) when(e is Problem or IOException or UnauthorizedAccessException){return true;}
    }
    static FileStream Block(string path)=>new(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.Read);
    public static async Task<bool> Run() {
        string root=Path.GetFullPath(Path.Combine("build","run","review-"+Guid.NewGuid().ToString("N")));
        int total=0,passed=0;
        async Task Case(string name,Func<string,LocalPan,Task> run) {
            string dir=Path.Combine(root,name);Directory.CreateDirectory(dir);total++;
            try {await run(dir,new LocalPan());Console.WriteLine("PASS review."+name);passed++;}
            catch(Exception e) {Console.WriteLine($"FAIL review.{name}: {e.GetType().Name} {e.Message}");}
        }
        foreach(var defect in new[]{"badIndex","badCounter","relativePath","tempAliasesFinal"}) {
            await Case(defect,async (dir,pan)=>{
                var bad=Make(dir);bad.Size=1;
                switch(defect) {
                    case "badIndex":bad.Parts[2]="x";break;
                    case "badCounter":bad.Saved=2;break;
                    case "relativePath":bad.Local="relative.bin";break;
                    case "tempAliasesFinal":bad.Local=bad.Temp;break;
                }
                var good=Make(dir,"good.bin");
                var original=Record(dir,bad);
                Vault.Save(original,bad);Vault.Save(Record(dir,good),good);
                var bytes=File.ReadAllBytes(original);
                var q=new WorkQueue(dir,pan);
                await q.Stop();
                Require(q.Jobs.Count==1&&q.Jobs[0].Id==good.Id&&bytes.SequenceEqual(File.ReadAllBytes(original)),
                        $"unexpected recovery count {q.Jobs.Count}");
            });
        }
        await Case("rejectInvalidBatch",async (dir,pan)=>{
            var q=new WorkQueue(dir,pan);
            var bad=Make(dir,"bad.bin");bad.Size=-1;
            bool rejected=await Reject(()=>{q.Add([Make(dir),bad]);return Task.CompletedTask;});
            await q.Stop();
            Require(rejected&&q.Jobs.Count==0&&Directory.GetFiles(dir).Length==0,"invalid batch committed");
        });
        await Case("liveIdCollision",async (dir,pan)=>{
            var q=new WorkQueue(dir,pan);
            var a=Make(dir);var b=Make(dir,"b.bin");b.Id=a.Id;
            q.Add([a]);
            File.Move(Record(dir,a),Record(dir,a)+".backup");
            bool refused=await Reject(()=>{q.Add([b]);return Task.CompletedTask;});
            await q.Stop();
            Require(refused&&q.Jobs.Count==1&&!File.Exists(Record(dir,b)),"duplicate ID in live queue");
        });
        foreach(string locked in new[]{"record","part","staging"}) {
            await Case("cancelLocked_"+locked,async (dir,pan)=>{
                var q=new WorkQueue(dir,pan);var j=Make(dir);j.Size=1;
                q.Add([j]);File.WriteAllBytes(j.Temp,[7]);
                var record=Record(dir,j);var original=File.ReadAllBytes(record);
                string target=locked switch{"part"=>j.Temp,"record"=>record,_=>record+".new"};
                using(Block(target)){
                    bool rejected=await Reject(()=>q.Control("cancel",j.Id,1));
                    Require(rejected&&q.Jobs.Contains(j)&&File.Exists(record)&&File.Exists(j.Temp),
                        $"cancel error={rejected} record={File.Exists(record)} part={File.Exists(j.Temp)}");
                }
                Require(File.ReadAllBytes(record).SequenceEqual(original)&&File.ReadAllBytes(j.Temp).SequenceEqual(new byte[]{7}),
                        "failed cancellation altered data");
                await q.Control("cancel",j.Id,1);
                Require(!File.Exists(record)&&!File.Exists(j.Temp)&&!File.Exists(record+".new")&&q.Jobs.Count==0,"retry cancel failed");
                await q.Stop();
            });
        }
        foreach(bool manual in new[]{true,false}) {
            await Case(manual?"pauseWriteFailure":"stopWriteRetry",async (dir,pan)=>{
                var q=new WorkQueue(dir,pan);var j=Make(dir);
                q.Add([j]);j.Status="pending";
                string record=Record(dir,j);Vault.Save(record,j);
                using(Block(record+".new")){
                    bool first=await Reject(()=>manual?q.Control("pause",j.Id,1):q.Stop());
                    bool second=await Reject(q.Stop);
                    Require(first&&second&&j.Status=="paused"&&pan.Calls==0,$"failure reported {first}/{second} status={j.Status}");
                }
                await q.Stop();
                var saved=Vault.Read<Job>(record)!;
                Require(saved.Status=="paused"&&saved.Error==""&&j.Error=="","stop retry left stale state");
            });
        }
        await Case("completeWriteFailure",async (dir,pan)=>{
            var j=Make(dir);j.Status="pending";
            var q=new WorkQueue(dir,pan);q.Add([j]);
            await pan.Entered.Task.WaitAsync(TimeSpan.FromSeconds(8));
            string record=Record(dir,j);
            using(Block(record+".new")){
                pan.Continue.TrySetResult();
                var work=(Task?)typeof(WorkQueue).GetField("runner",System.Reflection.BindingFlags.NonPublic|
                    System.Reflection.BindingFlags.Instance)!.GetValue(q);
                await work!.WaitAsync(TimeSpan.FromSeconds(8));
                Require(File.Exists(j.Local)&&j.Status=="done"&&j.Error.Contains("写入失败"),
                        $"completed download shown as {j.Status}");
                await q.Control("retry",j.Id,1);
                Require(pan.Calls==1&&j.Status=="done"&&await Reject(q.Stop),"restarted a completed job or hid write failure");
            }
            await q.Stop();
            var saved=Vault.Read<Job>(record)!;
            Require(saved.Status=="done"&&saved.Error==""&&pan.Calls==1,"completion not recovered");
        });
        await Case("stopActiveAndWaiting",async (dir,pan)=>{
            var a=Make(dir);var b=Make(dir,"b.bin");a.Status=b.Status="pending";
            var q=new WorkQueue(dir,pan);q.Add([a,b]);
            await pan.Entered.Task.WaitAsync(TimeSpan.FromSeconds(8));
            await q.Stop().WaitAsync(TimeSpan.FromSeconds(8));
            var reloaded=new WorkQueue(dir,pan);
            Require(pan.Calls==1&&reloaded.Jobs.Count==2&&reloaded.Jobs.All(x=>x.Status=="paused")&&
                    new[]{a,b}.All(j=>Vault.Read<Job>(Record(dir,j))!.Status=="paused"),"started waiting job during stop");
        });
        await Case("folderAfterFile",async (dir,pan)=>{
            var planner=new Files(pan);var jobs=new List<Job>();
            await planner.Download(Item("Report"),dir,1,jobs,default);
            await planner.Download(Item("report") with {Dir=true},dir,1,jobs,default);
            Require(jobs.Count==2&&!Directory.Exists(jobs[0].Local)&&Directory.Exists(Path.GetDirectoryName(jobs[1].Local)),
                    "later directory occupied an earlier file");
        });
        foreach(var kind in new[]{"dotfile","utf16Suffix","longExtension"}) {
            await Case(kind,async (dir,pan)=>{
                string name=kind switch{"dotfile"=>".env","utf16Suffix"=>new string('a',246)+"🐾XYZ.txt",
                                         _=>"x."+new string('z',253)};
                var jobs=new List<Job>();var planner=new Files(pan);
                await planner.Download(Item(name),dir,1,jobs,default);
                await planner.Download(Item(name),dir,1,jobs,default);
                var dest=Path.GetFileName(jobs[1].Local);
                Require(dest.Length<=255&&dest.Contains("(1)")&&dest.Trim()==dest&&
                        (kind!="dotfile"||dest==".env (1)")&&(kind!="utf16Suffix"||dest.EndsWith(".txt")),
                        $"invalid generated name length {dest.Length}");
                _=new System.Text.UTF8Encoding(false,true).GetBytes(dest);
                Pan.Child("/",dest);
                using var output=new FileStream(jobs[1].Local,FileMode.CreateNew,FileAccess.Write);
            });
        }
        Console.WriteLine($"REVIEW: {passed}/{total} passed");
        return total==17&&passed==total;
    }
}
