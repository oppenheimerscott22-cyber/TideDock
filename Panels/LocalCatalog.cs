using System.Text;
using System.IO.Compression;
namespace TideDock.Panels;

public sealed partial class DesktopPanel {
    // One directory header per group, no file contents. Reader reuses a fixed char
    // buffer and constructs strings only for matched rows. No resident database.
    static readonly SemaphoreSlim ScanSlot=new(1,1);
    static readonly SemaphoreSlim QuerySlot=new(1,1);
    static readonly EnumerationOptions LocalOptions=new(){
        IgnoreInaccessible=true,AttributesToSkip=FileAttributes.System|FileAttributes.ReparsePoint|FileAttributes.Offline
    };
    static string[] FixedRoots()=>DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed&&d.IsReady).Select(d=>d.Name).ToArray();
    static string IndexName(string home)=>Path.Combine(home,"file-names.v2");
    // Each block has a small trigram filter. Misses skip decompression entirely.
    const int MaskBytes=4096, GroupChars=65536;
    static uint Fold(char c)=>c<128?(uint)(c is >= 'a' and <= 'z'?c-32:c):char.ToUpperInvariant(c);
    static int Bit(uint a,uint b,uint c)=> (int)(unchecked((a*16777619u^b)*16777619u^c)*2654435761u >> 17);
    static void Mark(byte[] mask,string name){
        uint a=0,b=0;
        for(int i=0;i<name.Length;i++){
            uint c=Fold(name[i]);
            if(i>=2){int k=Bit(a,b,c);mask[k>>3]|=(byte)(1<<(k&7));}
            a=b;b=c;
        }
    }
    static bool CouldMatch(byte[] mask,string query){
        for(int i=2;i<query.Length;i++){
            int k=Bit(Fold(query[i-2]),Fold(query[i-1]),Fold(query[i]));
            if((mask[k>>3]&(1<<(k&7)))==0)return false;
        }
        return true;
    }
    static long BuildNames(string home,string[] roots,Action<long> report,CancellationToken cancel){
        Directory.CreateDirectory(home);
        string file=IndexName(home),temp=file+".building";
        long n=0;
        var disk=new DriveInfo(Path.GetPathRoot(file)!);
        if(disk.AvailableFreeSpace<320L<<20)throw new IOException("space");
        var time=Stopwatch.StartNew();
        bool created=false;
        try{
            using(var output=new BinaryWriter(new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None,65536))){
                created=true;
                var mask=new byte[MaskBytes];
                var buf=new char[GroupChars];
                var bytes=new byte[Encoding.UTF8.GetMaxByteCount(GroupChars)];
                var compressed=new byte[BrotliEncoder.GetMaxCompressedLength(bytes.Length)];
                int used=0;
                void Flush(){
                    if(used==0)return;
                    int len=Encoding.UTF8.GetBytes(buf.AsSpan(0,used),bytes);
                    if(!BrotliEncoder.TryCompress(bytes.AsSpan(0,len),compressed,out int size,1,18))throw new IOException();
                    if(output.BaseStream.Position+MaskBytes+4+size>(192L<<20))throw new IOException("limit");
                    output.Write(size);output.Write(mask);output.Write(compressed,0,size);
                    used=0;Array.Clear(mask);
                }
                void Line(char prefix,string text){
                    buf[used++]=prefix;text.AsSpan().CopyTo(buf.AsSpan(used));used+=text.Length;buf[used++]='\n';
                }
                var dirs=new Stack<string>(roots.Reverse());
                while(dirs.TryPop(out var dir)){
                    cancel.ThrowIfCancellationRequested();
                    if(dir.Length>32000 || PathOrder.Equals(dir,home))continue;
                    bool header=true;
                    using var entries=SafeEntries(dir).GetEnumerator();
                    while(entries.MoveNext()){
                        cancel.ThrowIfCancellationRequested();
                        var f=entries.Current;
                        if(f.Name.AsSpan().IndexOfAny('\n','\r')>=0)continue;
                        if(f is DirectoryInfo)dirs.Push(f.FullName);
                        if(used+f.Name.Length+2+(header?dir.Length+2:0)>GroupChars){Flush();header=true;}
                        if(header){Line(':',dir);header=false;}
                        Mark(mask,f.Name);
                        Line(f is DirectoryInfo?'+':'-',f.Name);
                        if((++n&2047)==0){

                            if(time.ElapsedMilliseconds>450){report(n);time.Restart();}
                            Thread.Sleep(2);
                        }
                    }
                }
                Flush();
            }
            cancel.ThrowIfCancellationRequested();
            File.Move(temp,file,true);
            return n;
        }finally{if(created)try{File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
    // A trailing dot or space can be stripped by Win32, aliasing an ancestor.
    // Never enqueue that path, even if the directory isn't a reparse point.
    static bool OrdinaryName(string name)=>name.Length>0 && name[^1] is not (' ' or '.') &&
        name.AsSpan().IndexOfAny('\r','\n')<0;
    static IEnumerable<FileSystemInfo> SafeEntries(string dir){
        if(dir.Length==0||dir[^1] is '.' or ' ')yield break;
        IEnumerator<FileSystemInfo>? cursor=null;
        try{
            if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)==0)
                cursor=new DirectoryInfo(dir).EnumerateFileSystemInfos("*",LocalOptions).GetEnumerator();
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException){}
        if(cursor==null)yield break;
        using(cursor)while(true){
            bool more;
            try{more=cursor.MoveNext();}
            catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException){yield break;}
            if(!more)yield break;
            var child=cursor.Current;
            if(OrdinaryName(child.Name)&&child.FullName.Length>dir.Length)yield return child;
        }
    }
    static int QueryNames(string home,string query,int limit,CancellationToken cancel,Func<FileSystemInfo,bool> accept){
        if(query.Length==0||!File.Exists(IndexName(home)))return 0;
        int n=0;
        QuerySlot.Wait(cancel);
        try{
            using var stream=new FileStream(IndexName(home),FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,65536,FileOptions.SequentialScan);
            using var input=new BinaryReader(stream);
            var buffer=new char[GroupChars];
            var mask=new byte[MaskBytes];
            var bytes=new byte[Encoding.UTF8.GetMaxByteCount(GroupChars)];
            var compressed=new byte[BrotliEncoder.GetMaxCompressedLength(bytes.Length)];
            var roots=FixedRoots();
            while(stream.Position<stream.Length){
                cancel.ThrowIfCancellationRequested();
                int size=input.ReadInt32();
                if(size<=0||size>compressed.Length)break;
                stream.ReadExactly(mask);
                if(!CouldMatch(mask,query)){stream.Seek(size,SeekOrigin.Current);continue;}
                stream.ReadExactly(compressed.AsSpan(0,size));
                if(!BrotliDecoder.TryDecompress(compressed.AsSpan(0,size),bytes,out int len))break;
                int chars=Encoding.UTF8.GetChars(bytes.AsSpan(0,len),buffer);
                var rest=buffer.AsSpan(0,chars);
                ReadOnlySpan<char> directory=default;
                string? root=null;
                int end;
                while((end=rest.IndexOf('\n'))>=0){
                    var line=rest[..end].TrimEnd('\r');rest=rest[(end+1)..];
                    if(line.Length<2)continue;
                    if(line[0]==':'){root=null;directory=line[1..];continue;}
                    if(!line[1..].Contains(query.AsSpan(),StringComparison.OrdinalIgnoreCase))continue;
                    root??=directory.ToString();
                    cancel.ThrowIfCancellationRequested();
                    if(!roots.Any(d=>root.StartsWith(d,StringComparison.OrdinalIgnoreCase))||line[1..].IndexOfAny('\\','/',':')>=0)continue;
                    string path=Path.Combine(root,line[1..].ToString());
                    FileSystemInfo f=line[0]=='+'?new DirectoryInfo(path):new FileInfo(path);
                    if(!f.Exists)continue;
                    n++;
                    if(!accept(f)||n>=limit)return n;
                }

            }
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException){}
        finally{QuerySlot.Release();}
        return n;
    }
}
