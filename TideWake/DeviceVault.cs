using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace TidePanel;

// Shared by Settings and TideWake. Only the irreversible device fingerprint is
// materialised in the compatibility file. No token, server path or permission
// is restored from the sealed record.
internal static class DeviceVault {
    internal const string Session="phone.session", Copy="phone.identity", Block="phone.revoked";
    const string Hold="phone.identity-hold";
    static string At(string root,string file){
        var dir=new DirectoryInfo(root);
        var path=Path.Combine(root,file);
        var f=new FileInfo(path);
        if(!dir.Exists||dir.LinkTarget!=null||dir.Attributes.HasFlag(FileAttributes.ReparsePoint)||
           f.LinkTarget!=null||Directory.Exists(path)||f.Exists&&f.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("互联数据目录不可用。");
        return path;
    }
    internal static FileStream Acquire(string root)=>new(At(root,"phone.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    internal static bool Blocked(string root){
        try{return File.Exists(At(root,Block));}catch{return true;}
    }
    static void Atomic(string root,string leaf,byte[] bytes){
        var path=At(root,leaf);
        var stage=At(root,"phone."+Guid.NewGuid().ToString("N")+".stage");
        try{
            using(var f=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                f.Write(bytes);f.Flush(true);
            }
            File.Move(stage,path,true);
        }finally{File.Delete(stage);}
    }
    static byte[] Read(string root,string leaf,int max){
        var path=At(root,leaf);
        if(!File.Exists(path))return [];
        using var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        if(f.Length>max)throw new InvalidDataException();
        var bytes=new byte[(int)f.Length];f.ReadExactly(bytes);return bytes;
    }
    internal static bool Permanent(string record){
        int colon=record.IndexOf(':');
        return colon==19&&record[..colon]=="9223372036854775807"&&record.Length==84&&
            record.AsSpan(20).IndexOfAnyExcept("0123456789ABCDEF")<0;
    }
    static byte[] Entropy(string key)=>SHA256.HashData(Encoding.ASCII.GetBytes("Tide/remembered/v1:"+key));
    internal static void IssueLocked(string root,string invitation)=>Atomic(root,"phone.pair",Encoding.ASCII.GetBytes(invitation));
    static byte[] Seal(byte[] record,string key){
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        return ProtectedData.Protect(record,Entropy(key),DataProtectionScope.CurrentUser);
    }
    // Caller holds Acquire from one-time QR validation through commit. A
    // failed replacement must never revive the old phone after a restart.
    internal static void ReplaceLocked(string root,string record,string key){
        var bytes=Encoding.ASCII.GetBytes(record);
        var sealedBytes=Permanent(record)?Seal(bytes,key):null;
        Atomic(root,Block,"replacing"u8.ToArray());
        if(sealedBytes!=null)Atomic(root,Copy,sealedBytes);
        else File.Delete(At(root,Copy));
        Atomic(root,Session,bytes);
        File.Delete(At(root,Hold));
        File.Delete(At(root,Block));
    }
    internal static void Revoke(string root,string expected,Action? clearGrants=null){
        using var guard=Acquire(root);
        var record=Encoding.ASCII.GetString(Read(root,Session,160)).Trim().Split(':');
        if(expected.Length!=64||record.Length is not (2 or 3)||record[1]!=expected)throw new InvalidOperationException("配对已变化");
        // Durable tombstone is first: interruption anywhere after here is fail closed.
        Atomic(root,Block,"revoked"u8.ToArray());
        File.Delete(At(root,Session));
        File.Delete(At(root,Copy));
        File.Delete(At(root,Hold));
        File.Delete(At(root,"phone.pair"));
        clearGrants?.Invoke();
    }
    internal enum Result { None, Active, Saved, Restored, Damaged, Revoked, Busy }
    internal static Result Reconcile(string root,string key){
        try{
            using var guard=Acquire(root);
            if(Blocked(root))return Result.Revoked;
            var active=Read(root,Session,160);
            var raw=Encoding.ASCII.GetString(active).Trim();
            var remember=new FileInfo(At(root,"remember.enabled"));
            bool keep=remember.Exists&&remember.Length<=32;
            // A rollback to a legacy build can replace a binding without
            // touching its sealed copy. Never restore across that boundary.
            if(File.Exists(At(root,Hold)))return Result.Damaged;
            if(raw.Length!=0&&!Permanent(raw)&&raw.Split(':') is [var epoch,var hash,..]&&
                long.TryParse(epoch,out _)&&hash.Length==64&&hash.AsSpan().IndexOfAnyExcept("0123456789ABCDEF")<0){
                if(File.Exists(At(root,Copy)))Atomic(root,Hold,"superseded"u8.ToArray());
                return Result.Active;
            }
            if(!keep)return raw==""?Result.None:Result.Active;
            var blob=Read(root,Copy,2048);
            if(blob.Length==0){
                if(raw==""&&!File.Exists(At(root,Copy)))return Result.None;
                if(!Permanent(raw)||File.Exists(At(root,Copy)))return Result.Damaged;
                Atomic(root,Copy,Seal(Encoding.ASCII.GetBytes(raw),key));
                return Result.Saved;
            }
            if(!OperatingSystem.IsWindows())return Result.Damaged;
            var restored=ProtectedData.Unprotect(blob,Entropy(key),DataProtectionScope.CurrentUser);
            var original=Encoding.ASCII.GetString(restored);
            if(!Permanent(original))return Result.Damaged;
            if(Permanent(raw)){
                if(raw==original)return Result.Active;
                Atomic(root,Hold,"conflict"u8.ToArray());
                return Result.Damaged;
            }
            Atomic(root,Session,restored);
            return Result.Restored;
        }catch(IOException){return Result.Busy;}
        catch(Exception e)when(e is InvalidDataException or UnauthorizedAccessException or CryptographicException or PlatformNotSupportedException){return Result.Damaged;}
    }
}
