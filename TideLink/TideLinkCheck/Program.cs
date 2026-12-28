using System.Net;
var home=Directory.CreateTempSubdirectory("TideLinkCheck").FullName;
var builder=WebApplication.CreateBuilder();
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(k=>{k.Listen(IPAddress.Loopback,0);k.Limits.MaxRequestBodySize=1024;});
await using var app=builder.Build();
string id=Guid.NewGuid().ToString("N");
app.Run(ctx=>{ctx.Items["isCurrent"]=(Func<bool>)(()=>true);return Relay.Handle(ctx,id,home);});
await app.StartAsync();
using var http=new HttpClient(new HttpClientHandler{UseProxy=false}){BaseAddress=new Uri(app.Urls.Single())};
async Task Check(string path,int code,byte[]? data=null,byte[]? expected=null){
    using var reply=data==null?await http.GetAsync(path):await http.PostAsync(path,new ByteArrayContent(data));
    var actual=await reply.Content.ReadAsByteArrayAsync();
    if((int)reply.StatusCode!=code||expected!=null&&!expected.SequenceEqual(actual))throw new Exception(path+" "+reply.StatusCode);
    Console.WriteLine("PASS "+path+" "+code);
}
try{
    var dir=Path.Combine(home,"Link");
    await Check("/link/list",403);
    await Check("/link/request",202,[]);
    if(File.ReadAllText(Path.Combine(dir,"request"))!=id)throw new Exception();
    File.WriteAllText(Path.Combine(dir,"invite"),id);
    await Check("/link/accept",204,[]);
    var data=new byte[32768];Random.Shared.NextBytes(data);
    await Check("/link/file?name=test.jpg",201,data);
    await Check("/link/file?name=test.jpg",409,data);
    await Check("/link/file?name=test.jpg",200,null,data);
    await Check("/link/music?dir=1",403,[]);
    var desk=Path.Combine(dir,"desk.json");
    var file=new FileInfo(Path.Combine(dir,"Files","test.jpg"));
    var epoch=id+"-"+File.GetLastWriteTimeUtc(Path.Combine(dir,"accepted")).Ticks;
    File.WriteAllText(desk,System.Text.Json.JsonSerializer.Serialize(new{Key=epoch,Text="hello",Media=true,Stats="",Path=file.FullName,Name=file.Name,Size=file.Length,Stamp=file.LastWriteTimeUtc.Ticks,Ticket="once"}));
    var state=await http.GetStringAsync("/link/state");
    if(!state.Contains("hello")||state.Contains(home)||state.Contains(epoch))throw new Exception("desk state");
    await Check("/link/music?dir=1",204,[]);
    await Check("/link/music?dir=2",403,[]);
    await Check("/link/text",204,[65]);
    await Check("/link/offer?ticket=wrong",403);
    await Check("/link/offer?ticket=once",200,null,data);
    File.SetLastWriteTimeUtc(desk,DateTime.UtcNow.AddSeconds(-10));
    await Check("/link/offer?ticket=once",403);
    await Check("/link/file?name=..%2Foutside.txt",400,data);
    await Check("/link/file?kind=memory&name=test.jpg",400,data);
    await Check("/link/file?kind=memory&name=note.md",201,"test"u8.ToArray());
    File.WriteAllText(Path.Combine(dir,"Memory","pc.md"),"desktop");
    await Check("/link/file?kind=memory&name=pc.md",200,null,"desktop"u8.ToArray());
    await Check("/link/list?kind=history",403);
    await Check("/link/file?kind=history&uploadOnly=1&name=Phone-100.md",201,"fake phone"u8.ToArray());
    await Check("/link/file?kind=history&uploadOnly=1&name=Phone-100.md",409,"fake phone"u8.ToArray());
    await Check("/link/file?kind=history&uploadOnly=1&name=Desktop-100.md",400,"fake phone"u8.ToArray());
    await Check("/link/file?kind=history&uploadOnly=1&name=Phone-100.md",403);
    await Check("/link/list?kind=history&uploadOnly=1",403);
    File.WriteAllText(Path.Combine(dir,"history-allow"),id);
    Directory.CreateDirectory(Path.Combine(dir,"History"));
    File.WriteAllText(Path.Combine(dir,"history-current"),"Desktop-777.md");
    File.WriteAllText(Path.Combine(dir,"History","Desktop-777.md"),"fake chat");
    File.WriteAllText(Path.Combine(dir,"History","Desktop-778.md"),"other chat");
    await Check("/link/file?kind=history&name=Desktop-777.md",200,null,"fake chat"u8.ToArray());
    await Check("/link/file?kind=history&name=Desktop-778.md",400);
    await Check("/link/file?kind=history&name=Phone-779.md",201,"fake phone"u8.ToArray());
    await Check("/link/close",204,[]);
    await Check("/link/file?kind=history&uploadOnly=1&name=Phone-101.md",403,"fake phone"u8.ToArray());
    File.WriteAllText(Path.Combine(dir,"history-device"),id);
    await Check("/link/file?kind=history&uploadOnly=1&name=Phone-101.md",201,"fake phone"u8.ToArray());
    await Check("/link/file?kind=memory&name=other.md",403,"test"u8.ToArray());
    File.Delete(Path.Combine(dir,"history-device"));
    await Check("/link/list?kind=history",403);
    await Check("/link/list",403);
    var sessions=Directory.CreateDirectory(Path.Combine(home,".codex","sessions"));
    for(int n=0;n<12;n++){
        var rollout=Path.Combine(sessions.FullName,"rollout-"+n+".jsonl");
        File.WriteAllText(rollout,"""
        {"type":"response_item","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"test"}]}}
        {"type":"response_item","payload":{"type":"message","role":"assistant","content":[{"type":"output_text","text":"response"}]}}
        """);
        File.SetLastWriteTimeUtc(rollout,new DateTime(2025,1,1,1,1,n,DateTimeKind.Utc));
    }
    var opt=new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
    System.Text.Json.JsonElement Feed(string key)=>System.Text.Json.JsonSerializer.SerializeToElement(TidePanel.ConversationFeed.Read(home,true,key,default),opt);
    var items=Feed("").GetProperty("items").EnumerateArray().ToArray();
    if(items.Length!=12||!items.Select(x=>x.GetProperty("stamp").GetInt64()).SequenceEqual(items.Select(x=>x.GetProperty("stamp").GetInt64()).OrderDescending()))throw new Exception("ordering");
    var top=items[0].GetProperty("id").GetString()!;
    var turn=Feed(top).GetProperty("turns")[0];
    if(turn[0].GetString()!="test"||turn[1].GetString()!="response")throw new Exception("turn");
    File.SetLastWriteTimeUtc(Path.Combine(sessions.FullName,"rollout-11.jsonl"),DateTime.UtcNow);
    if(Feed("").GetProperty("items")[0].GetProperty("id").GetString()!=top)throw new Exception("unstable id");
    Console.WriteLine("PASS subminute order, user/assistant order, stable key");
}finally{await app.StopAsync();Directory.Delete(home,true);}
