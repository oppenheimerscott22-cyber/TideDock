using System.Buffers;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace AI_Island.Services;

// DSH v3 is a sequence of Zstandard frames; some contain a whole inherited
// conversation. Retain neither chat bodies nor tool arguments in the event.
internal static class DshJournal
{
    internal const string App="DSH";
    internal readonly record struct Entry(string Type,DateTime Time,string Model,string Id,long Input,long Cache,long Output);
    internal static bool IsSession(string file){
        if(Path.GetFileName(file) is not ("session.v3.jsonl.zstd" or "session.v3.jsonl"))return false;
        string folder=Path.GetFileName(Path.GetDirectoryName(file))??"";
        return Guid.TryParseExact(folder.StartsWith("session-")?folder[8..]:folder,"D",out _);
    }

    static JsonElement Get(JsonElement j,string name)=>j.ValueKind==JsonValueKind.Object && j.TryGetProperty(name,out var v)?v:default;
    static string Str(JsonElement j,string name)=>Get(j,name) is {ValueKind:JsonValueKind.String} s?s.GetString()??"":"";
    static long Num(JsonElement j,string name)=>Get(j,name) is {ValueKind:JsonValueKind.Number} v && v.TryGetInt64(out long n) && n>0?n:0;
    static void Parse(ReadOnlyMemory<byte> line,Action<Entry> consume){
        var prefix=line.Span[..Math.Min(120,line.Length)];
        if(prefix.IndexOf("\"assistant/message\""u8)<0 && prefix.IndexOf("\"step/start\""u8)<0 &&
           prefix.IndexOf("\"turn/"u8)<0 && prefix.IndexOf("\"request/context\""u8)<0 &&
           prefix.IndexOf("\"session/end-seed\""u8)<0)return;
        try{
            using var doc=JsonDocument.Parse(line);
            var j=doc.RootElement;
            string type=Str(j,"type");
            long stamp=Num(j,"time");
            if(stamp is <946684800000 or >4102444800000)return;
            var data=Get(j,"data");
            var msg=Get(data,"message");
            var u=Get(data,"usage");
            string model=type=="request/context"?Str(data,"model"):Str(Get(msg,"source"),"model");
            long input=Num(u,"inputTokens"),read=Num(u,"cacheReadTokens"),write=Num(u,"cacheWriteTokens"),
                 output=Num(u,"outputTokens"),total=Num(u,"totalTokens");
            // outputTokens already contains reasoning; some providers include cache in input.
            if(total>0 && total==input+output && read<=input)input-=read;
            else input+=write;
            consume(new(type,DateTimeOffset.FromUnixTimeMilliseconds(stamp).UtcDateTime,
                AgentSample.Label(model),Str(msg,"id"),input,read,output));
        }catch(JsonException){}
    }

    // Only the app-private optional decoder is eligible. No shell, PATH,
    // command-line content, additional processes or changes to DSH itself.
    [StructLayout(LayoutKind.Sequential)] struct Block {
        public nint Pointer;
        public nuint Size,Position;
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate nint Create();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate nuint StreamOp(nint stream);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate nuint Decode(nint stream,ref Block output,ref Block input);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate uint Check(nuint code);
    sealed class Codec {
        readonly nint library=NativeLibrary.Load(Path.Combine(Path.GetDirectoryName(typeof(DshJournal).Assembly.Location)!,
            "tools","libzstd.dll"),typeof(DshJournal).Assembly,DllImportSearchPath.System32|DllImportSearchPath.UseDllDirectoryForDependencies);
        T Bind<T>(string name) where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library,"ZSTD_"+name));
        internal readonly Create Open;
        internal readonly StreamOp Init,Close;
        internal readonly Decode Expand;
        internal readonly Check Error;
        internal Codec(){
            Open=Bind<Create>("createDStream"); Init=Bind<StreamOp>("initDStream"); Close=Bind<StreamOp>("freeDStream");
            Expand=Bind<Decode>("decompressStream");Error=Bind<Check>("isError");
        }
    }
    static readonly Lazy<Codec> Decoder=new(()=>new());
    internal static long Read(FileStream file,long offset,long end,Action<Entry> consume){
        Codec? z=null;
        if(file.Name.EndsWith(".zstd",StringComparison.OrdinalIgnoreCase)){
            try{z=Decoder.Value;}
            catch(Exception e) when(e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException){
                throw new IOException("DSH: libzstd.dll unavailable",e);
            }
        }
        file.Position=offset;
        const int Chunk=128*1024;
        var src=ArrayPool<byte>.Shared.Rent(Chunk);
        var dst=ArrayPool<byte>.Shared.Rent(Chunk);
        var tail=ArrayPool<byte>.Shared.Rent(1024*1024);
        int buffered=0;
        bool skip=false;
        long safe=offset;
        void Lines(byte[] buffer,int length){
            for(int start=0;start<length;){
                int nl=Array.IndexOf(buffer,(byte)10,start,length-start);
                int n=(nl<0?length:nl)-start;
                if(!skip && buffered==0 && nl>=0)Parse(buffer.AsMemory(start,n),consume);
                else if(!skip){
                    if(n>tail.Length-buffered)skip=true;
                    else{
                        Buffer.BlockCopy(buffer,start,tail,buffered,n);buffered+=n;
                        if(nl>=0)Parse(tail.AsMemory(0,buffered),consume);
                    }
                }
                if(nl<0)break;
                skip=false;buffered=0;start=nl+1;
            }
        }
        nint stream=0;
        GCHandle from=default,to=default;
        try{
            if(z!=null){
                stream=z.Open();
                if(stream==0 || z.Error(z.Init(stream))!=0)throw new IOException("DSH decoder init");
                from=GCHandle.Alloc(src,GCHandleType.Pinned);
                to=GCHandle.Alloc(dst,GCHandleType.Pinned);
            }
            while(file.Position<end){
                long begin=file.Position;
                int n=file.Read(src,0,(int)Math.Min(end-begin,Chunk));
                if(n==0)throw new EndOfStreamException();
                if(z==null){
                    Lines(src,n);
                    if(!skip)safe=file.Position-buffered;
                    continue;
                }
                var input=new Block{Pointer=from.AddrOfPinnedObject(),Size=(nuint)n};
                do{
                    var output=new Block{Pointer=to.AddrOfPinnedObject(),Size=Chunk};
                    nuint prev=input.Position;
                    nuint code=z.Expand(stream,ref output,ref input);
                    if(z.Error(code)!=0)throw new IOException("DSH invalid Zstandard frame");
                    if(output.Position>0)Lines(dst,(int)output.Position);
                    if(code==0 && buffered==0 && !skip)safe=begin+(long)input.Position;
                    if(input.Position==input.Size && (output.Position<output.Size || code==0))break;
                    if(input.Position==prev && output.Position==0)throw new IOException("DSH stalled decoder");
                }while(true);
            }
            // If a writer was mid-frame, the next change retries from this boundary.
            return safe;
        }finally{
            if(stream!=0)z!.Close(stream);
            if(from.IsAllocated)from.Free();
            if(to.IsAllocated)to.Free();
            ArrayPool<byte>.Shared.Return(src,true);ArrayPool<byte>.Shared.Return(dst,true);
            ArrayPool<byte>.Shared.Return(tail,true);
        }
    }
}
