using System.IO;
using System.Text.Json;

namespace TideMusic;

// Shared by the island and the WinUI library. No playback
// history, cover paths or account IDs. Only explicit hearts reach disk.
internal sealed class LocalHearts(string path) {
    internal sealed record Song(string Player,string Title,string Artist);
    internal static LocalHearts Library {get;}=new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AI-Island","local-likes.json"));
    readonly object sync=new();
    internal List<Song> Read(){
        lock(sync){
            try{
                using var input=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
                var rows=JsonSerializer.Deserialize<List<Song>>(input)??throw new InvalidDataException();
                if(rows.Any(x=>x==null || string.IsNullOrWhiteSpace(x.Title) || x.Player==null || x.Artist==null))
                    throw new InvalidDataException();
                return rows;
            }catch(FileNotFoundException){return [];}
            catch(DirectoryNotFoundException){return [];}
        }
    }
    internal void Save(Song item,bool liked){
        if(string.IsNullOrWhiteSpace(item.Title))throw new ArgumentException("Missing title");
        Edit(all=>{
            if(all.Contains(item)==liked)return false;
            if(liked)all.Insert(0,item);else all.RemoveAll(x=>x==item);
            return true;
        });
    }
    internal void Remove(Song[] selected){
        var remove=selected.ToHashSet();
        Edit(all=>all.RemoveAll(remove.Contains)>0);
    }
    void Edit(Func<List<Song>,bool> change){
        using var mutex=new System.Threading.Mutex(false,@"Local\TideMusic.LocalLikes.v1");
        try{if(!mutex.WaitOne(2000))throw new IOException("Library busy");}
        catch(System.Threading.AbandonedMutexException){}
        try{lock(sync){
            var all=Read();
            if(!change(all))return;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                using(var output=File.Open(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    JsonSerializer.Serialize(output,all);
                    output.Flush(true);
                }
                File.Move(temp,path,true);
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }}finally{mutex.ReleaseMutex();}
    }
}
