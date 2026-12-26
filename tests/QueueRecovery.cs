using Lite;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

// Add this file to tests/ and call await QueueRecovery.Run(); from Checks.Local.
internal static class QueueRecovery {
    static void Require(bool value, string msg) { if (!value) throw new Exception(msg); }
    static void Field(WorkQueue q, string name, object value) =>
        typeof(WorkQueue).GetField(name,BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(q,value);
    public static async Task Run() {
        string root=Path.GetFullPath(Path.Combine("build","run","recovery-"+Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);
        var pan=new FakePan([1]);
        int errors=0, count=0;
        async Task Case(string name, Func<string,Task> run) {
            string dir=Path.Combine(root,name);Directory.CreateDirectory(dir);
            count++;
            try {await run(dir);Console.WriteLine("PASS queue."+name);}
            catch(Exception e) {errors++;Console.WriteLine($"FAIL queue.{name}: {e.GetType().Name} {e.Message}");}
        }
        foreach(string kind in new[]{"unreadable","malformed","wrongId","empty","missingFields"}) {
            await Case(kind,async dir=>{
                var j=new Job{Local=Path.Combine(dir,"kept.bin"),Remote="/kept.bin",Status="running",Size=1};
                Vault.Save(Path.Combine(dir,j.Id+".job"),j);
                File.WriteAllBytes(j.Temp,[9]);
                string id=Guid.NewGuid().ToString("N");
                string p=Path.Combine(dir,id+".job");
                if(kind=="unreadable") File.WriteAllBytes(p,[1,2,3]);
                if(kind=="wrongId") Vault.Save(p,j);
                if(kind=="missingFields") Vault.Save(p,new{id,remote=(string?)null,local=(string?)null});
                if(kind is "malformed" or "empty") {
                    var bytes=Encoding.UTF8.GetBytes(kind=="malformed"?"{":"null");
                    File.WriteAllBytes(p,ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser));
                }
                byte[] old=File.ReadAllBytes(p);
                var q=new WorkQueue(dir,pan);
                Require(q.Jobs.Count==1 && q.Jobs[0].Status=="paused" && q.Jobs[0].Id==j.Id,"expected one paused good job");
                Require(typeof(WorkQueue).GetProperty("SkippedRecords")?.GetValue(q) is 1,"missing skip warning");
                await q.Stop();
                Require(File.ReadAllBytes(p).SequenceEqual(old)&&File.ReadAllBytes(j.Temp).SequenceEqual(new byte[]{9}),"altered original");
            });
        }
        await Case("stopAfterIoError",async dir=>{
            var q=new WorkQueue(dir,pan);
            using var cancel=new CancellationTokenSource();
            var active=new Job{Status="running"};
            var blocked=new Job{Remote="/blocked",Local=Path.Combine(dir,"blocked")};
            var next=new Job{Remote="/next",Local=Path.Combine(dir,"next")};
            q.Jobs.AddRange([active,blocked,next]);
            Directory.CreateDirectory(Path.Combine(dir,blocked.Id+".job.new"));
            // Simulate an in-flight worker and a failed save. Never start a real transfer.
            bool drained=false;
            async Task WaitForCancel(){await Task.Delay(1);drained=cancel.IsCancellationRequested;}
            Field(q,"active",active);Field(q,"cancel",cancel);
            var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task SimulatedWorker(){await done.Task;await WaitForCancel();}
            var runner=SimulatedWorker();Field(q,"runner",runner);
            var stopping=q.Stop();done.SetResult();
            bool warned=false;
            try {await stopping;} catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or Problem){warned=true;}
            bool waited=runner.IsCompletedSuccessfully;
            await runner;
            Require(warned&&cancel.IsCancellationRequested&&drained&&waited&&next.Status=="paused"&&
                    new WorkQueue(dir,pan).Jobs.Single().Id==next.Id,
                $"warn={warned} cancel={cancel.IsCancellationRequested} drained={drained} waited={waited} next={next.Status}");
        });
        await Case("lockedRecord",async dir=>{
            var j=new Job{Kind="upload",Local=Path.Combine(dir,"a"),Remote="/a",Status="paused"};
            string record=Path.Combine(dir,j.Id+".job");
            Vault.Save(record,j);
            using(var locked=new FileStream(record,FileMode.Open,FileAccess.Read,FileShare.None)){
                var q=new WorkQueue(dir,pan);
                bool blocked=false;
                try{q.Add([new Job{Kind="upload",Local=Path.Combine(dir,"b"),Remote="/a",Status="paused"}]);}
                catch(Problem){blocked=true;}
                await q.Stop();
                Require(blocked&&q.Jobs.Count==0,"queued another upload while existing destination unknown");
            }
            Require(new WorkQueue(dir,pan).Jobs.Single().Id==j.Id,"locked record lost");
        });
        await Case("batchNames",async dir=>{
            File.WriteAllText(Path.Combine(dir,"report.txt"),"keep");
            var jobs=new List<Job>();var files=new Files(pan);
            foreach(string name in new[]{"report.txt","report (1).txt","REPORT.TXT"}){
                await files.Download(new Entry("/"+name,Guid.NewGuid().ToString("N"),name,false,1,123,""),dir,1,jobs,default);
            }
            var names=jobs.Select(x=>Path.GetFileName(x.Local)).ToArray();
            Require(names.Distinct(StringComparer.OrdinalIgnoreCase).Count()==3&&names[0]=="report (1).txt"&&
                    File.ReadAllText(Path.Combine(dir,"report.txt"))=="keep",string.Join(",",names));
        });
        foreach(var suffix in new[]{".job.new",".job"})await Case("batchWriteFailure"+suffix,async dir=>{
            var q=new WorkQueue(dir,pan);
            var one=new Job{Status="paused",Remote="/a",Local=Path.Combine(dir,"a")};
            var two=new Job{Status="paused",Remote="/b",Local=Path.Combine(dir,"b")};
            string obstacle=Path.Combine(dir,two.Id+suffix);
            Directory.CreateDirectory(obstacle);
            bool error=false;
            try {q.Add([one,two]);}catch(Exception e) when(e is IOException or UnauthorizedAccessException or Problem){error=true;}
            await q.Stop();
            Require(error&&q.Jobs.Count==0&&new WorkQueue(dir,pan).Jobs.Count==0&&
                    Directory.Exists(obstacle)&&Directory.GetFiles(dir).Length==0,
                    $"error={error} leftover={q.Jobs.Count} records={Directory.GetFiles(dir).Length}");
        });
        await Case("preserveExistingRecord",async dir=>{
            var q=new WorkQueue(dir,pan);
            var j=new Job{Status="paused",Remote="/a",Local=Path.Combine(dir,"a")};
            string old=Path.Combine(dir,j.Id+".job");
            File.WriteAllBytes(old,[4,5]);
            bool error=false;
            try{q.Add([j]);}catch(Exception e) when(e is IOException or Problem){error=true;}
            await q.Stop();
            Require(error&&q.Jobs.Count==0&&File.ReadAllBytes(old).SequenceEqual(new byte[]{4,5}),"overwrote existing record");
        });
        await Case("resumeWriteFailure",async dir=>{
            var q=new WorkQueue(dir,pan);
            var j=new Job{Kind="upload",Status="error",Error="previous",Threads=2,Remote="/x",Local=Path.Combine(dir,"absent")};
            q.Jobs.Add(j);
            Directory.CreateDirectory(Path.Combine(dir,j.Id+".job.new"));
            bool error=false;
            try{await q.Control("retry",j.Id,8);}catch(Exception e) when(e is IOException or UnauthorizedAccessException or Problem){error=true;}
            Require(error&&j.Status=="error"&&j.Error=="previous"&&j.Threads==2,$"error={error} state={j.Status}");
        });
        await Case("finalSaveFailure",async dir=>{
            var q=new WorkQueue(dir,pan);
            var j=new Job{Kind="upload",Remote="/upload",Local=Path.Combine(dir,"absent")};
            q.Jobs.Add(j);
            Directory.CreateDirectory(Path.Combine(dir,j.Id+".job.new"));
            // The source file is absent. Transfer.Upload fails locally before reaching the API.
            var run=typeof(WorkQueue).GetMethod("Run",BindingFlags.Instance|BindingFlags.NonPublic)!;
            var task=(Task)run.Invoke(q,new object[]{j,CancellationToken.None})!;
            await task;
            bool warned=false;
            try{await q.Stop();}catch(Problem){warned=true;}
            Require(j.Error.Contains("写入失败")&&warned,$"last write failed but stop warned={warned}");
        });
        await Case("closedQueue",async dir=>{
            var q=new WorkQueue(dir,pan);
            var j=new Job{Status="paused",Kind="upload",Remote="/upload",Local=Path.Combine(dir,"absent")};
            q.Add([j]);
            await q.Stop();
            try{await q.Control("resume",j.Id,1);}catch(Problem){}
            Require(j.Status=="paused"&&Vault.Read<Job>(Path.Combine(dir,j.Id+".job"))!.Status=="paused","resumed after Stop");
        });
        Console.WriteLine($"QUEUE: {count-errors}/{count} passed");
        if(errors!=0)throw new Exception($"{errors} queue regression(s)");
    }
}
