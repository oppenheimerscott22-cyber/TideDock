param([Parameter(Mandatory)][string]$AppPath,[switch]$Apply)
$ErrorActionPreference='Stop'
$root=(Get-Item -LiteralPath $AppPath).FullName
if(!(Test-Path -LiteralPath "$root\TideDock.exe") -or (Get-Item -LiteralPath $root).LinkType){throw 'Expected a normal TideDock application folder'}
if(!('DockStorage' -as [type])){
Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
public static class DockStorage {
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
 static extern bool CreateHardLinkW(string file,string existing,IntPtr attr);
 public static int Share(string src,string dst,bool apply) {
   var share=FileShare.Read|FileShare.Delete;
   using(var sha=SHA256.Create())
   using(var a=File.Open(src,FileMode.Open,FileAccess.Read,share))
   using(var b=File.Open(dst,FileMode.Open,FileAccess.Read,share)){
     if(a.Length!=b.Length || !sha.ComputeHash(a).SequenceEqual(sha.ComputeHash(b)))return 0;
   }
   if(!apply)return 1;
   var tmp=dst+"."+Guid.NewGuid().ToString("N")+".link";
   if(!CreateHardLinkW(tmp,src,IntPtr.Zero))return -1;
   try { File.Replace(tmp,dst,null);return 1; }
   finally { if(File.Exists(tmp))File.Delete(tmp); }
 }
}
'@
}
$saved=0L;$count=0;$skipped=0
foreach($component in 'Island','Settings'){
    $dir=Get-Item -LiteralPath "$root\$component"
    if($dir.LinkType){throw 'Unexpected component link'}
    foreach($dll in Get-ChildItem -LiteralPath $dir.FullName -File -Filter '*.dll'){
        $src=Join-Path $root $dll.Name
        if($dll.Name -match '^(Tide|AI-Island)' -or !(Test-Path -LiteralPath $src -PathType Leaf)){continue}
        $original=Get-Item -LiteralPath $src
        if(($dll.Attributes -band 1024) -or ($original.Attributes -band 1024) -or $original.Length -ne $dll.Length){continue}
        try{
            if($dll.LinkType -eq 'HardLink'){continue}
            $r=[DockStorage]::Share($src,$dll.FullName,$Apply.IsPresent)
            if($r -gt 0){$count++;$saved+=$dll.Length}elseif($r -lt 0){$skipped++}
        }catch{$skipped++}
    }
}
"$root applied=$Apply shared=$count MiB=$([math]::Round($saved/1MB,2)) skipped=$skipped"
