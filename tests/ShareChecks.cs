using Lite;
using System.Text.Json;
using System.Text.Json.Nodes;

internal class ShareChecks {
    sealed class Catalog():Pan(new Auth(".")){
        internal readonly List<Entry> Rows=new();
        public override Task<List<Entry>> Children(string dir,CancellationToken ct)=>Task.FromResult(Rows);
    }
    sealed class Browser:IShareBrowser {
        internal int submissions;
        internal bool ready,login,timeout;
        public void Dispose(){}
        public Task Navigate(string url,CancellationToken ct)=>Task.CompletedTask;
        public Task Interact(Form f,string url,CancellationToken ct)=>Task.CompletedTask;
        public Task<JsonNode> Request(object input,CancellationToken ct){
            var p=JsonSerializer.SerializeToNode(input,Vault.Json)!;
            object result;
            switch(p.Str("action")){
                case "list":result=new{owner="12",share="34",more=false,list=new[]{new{id="9007199254740993",name="test.pdf",path="/test.pdf",dir=false,size=100}}};break;
                case "save":
                    if(!login)result=new{error="请登录",login=true};
                    else{
                        if(p.Str("user")!="5"||p.Str("path")!="/test"||p.Arr("ids").Single()!.ToString()!="9007199254740993")throw new Exception("unsafe transfer");
                        submissions++;
                        if(timeout)throw new TimeoutException();
                        result=new{task="567"};
                    }
                    break;
                case "poll":result=new{done=ready};break;
                default:throw new Exception();
            }
            return Task.FromResult(JsonSerializer.SerializeToNode(result,Vault.Json)!);
        }
    }
    static void Expect(bool flag){if(!flag)throw new Exception("share session test");}
    public static async Task Run(){
        var catalog=new Catalog();var page=new Browser();
        using var s=new ShareSession(null!,catalog,"5",page);
        async Task<JsonNode> Call(string m,object param){
            var r=await s.Handle("share."+m,JsonSerializer.SerializeToNode(param,Vault.Json)!,default);
            return JsonSerializer.SerializeToNode(r,Vault.Json)!;
        }
        async Task Reject(object arg){
            try{await Call("save",arg);throw new Exception("expected refusal");}catch(Problem){}
        }
        var open=new{text="https://pan.baidu.com/s/1abc123"};
        var r=await Call("preview",open);
        var session=r.Str("session");
        var arg=new{session,ids=new[]{"9007199254740993"},path="/test"};
        await Reject(new{session,ids=new[]{"0"},path="/test"});
        await Reject(new{session="other",arg.ids,arg.path});
        var file=new Entry("/test/test.pdf","10","test.pdf",false,100,0,"");
        catalog.Rows.Add(file);await Reject(arg);catalog.Rows.Clear();
        Expect((await Call("save",arg))["login"]!.GetValue<bool>());
        page.login=true;
        Expect((await Call("save",arg))["accepted"]!.GetValue<bool>());
        await Reject(arg);
        Expect((await Call("status",arg))["pending"]!.GetValue<bool>());
        page.ready=true;catalog.Rows.Add(file with {Size=99});
        Expect(!(await Call("status",arg))["done"]!.GetValue<bool>());
        catalog.Rows[0]=file;
        var done=await Call("status",arg);
        Expect(done["done"]!.GetValue<bool>()&&done.Arr("items").Single()!.Str("fid")=="/test/test.pdf"&&page.submissions==1);
        catalog.Rows.Clear();page.timeout=true;
        var second=new{session=(await Call("preview",open)).Str("session"),arg.ids,arg.path};
        try{await Call("save",second);throw new Exception("expected timeout");}catch(TimeoutException){}
        await Reject(second);Expect(page.submissions==2);
        Console.WriteLine("PASS preview identity, selection, collision, login, async, verify, timeout and duplicate prevention");
    }
}
