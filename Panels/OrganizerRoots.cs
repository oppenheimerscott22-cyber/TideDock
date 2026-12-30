using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Win32;
namespace TideDock.Panels;

public sealed partial class DesktopPanel {
    // Read only explicit storage settings, never icon coordinates, caches or MRU lists.
    static bool StorageKey(string key){
        var k=key.Replace("_","").Replace("-","").ToLowerInvariant();
        return k is "storagepath" or "storageroot" or "storagedir" or "storagefolder" or "storagerootpath"
            or "defaultmanagedstoragerootpath" or "mappedfolderpath" or "managedfolderpath"
            or "boxpath" or "boxdir" or "boxfolderpath" or "boxroot" or "collectpath" or "collectdir"
            or "organizepath" or "organizeroot" or "folderpath" or "savepath" or "savedir"
            or "收纳目录" or "收纳路径" or "存储路径" or "整理目录";
    }
    static void ReadOrganizerRoots(string user,string local,string roaming,string desktop,string docs,Action<string,string?> add,HashSet<string>? watch){
        foreach(var (label,dirs) in new (string,string[])[]{
            ("腾讯桌面整理",[@"Tencent\DeskGo",@"Tencent\DesktopMgr","DeskGo"]),
            ("360桌面助手",["360DesktopLite",@"360\360DesktopLite",@"360Safe\360DesktopLite","360Desktop"]),
            ("小智桌面",["XiaoZhiDesktop","XiaoZhiDesk"]),
            ("元气桌面",["YuanQiDesktop","YuanQiDesk"])}){
            int budget=48;
            void Accept(string key,string raw){
                if(!StorageKey(key)||raw.Length>1024)return;
                var path=raw.Trim().Trim('"');
                foreach(var (variable,value) in new[]{("%USERPROFILE%",user),("%APPDATA%",roaming),("%LOCALAPPDATA%",local)})
                    path=path.Replace(variable,value,StringComparison.OrdinalIgnoreCase);
                if(!ValidSource(path)||path.Contains('%')||path.Contains(".."))return;
                if(LocalContainer(path,desktop) is not {} dir)return;
                if(new[]{user,docs,local,roaming,Environment.SystemDirectory,Environment.GetFolderPath(Environment.SpecialFolder.Windows)}
                    .Any(x=>PathOrder.Equals(x,dir)))return;
                if(dir.Split('\\').Any(x=>x.ToLowerInvariant() is "cache" or "logs" or "temp" or "backup" or "deskwp" or "wallpaper"))return;
                add(label+" · 配置候选",dir);
            }
            foreach(string sub in dirs){
                foreach(string root in new[]{roaming,local}.Distinct(PathOrder)){
                    if(!Path.IsPathFullyQualified(root))continue;
                    foreach(string child in new[]{"","config","data","settings"}){
                        if(budget<=0||LocalContainer(Path.Combine(root,sub,child),desktop) is not {} dir)continue;
                        watch?.Add(dir);
                        foreach(var f in SafeEntries(dir).OfType<FileInfo>().Take(160)){
                            if(budget<=0)break;
                            if(f.Extension.ToLowerInvariant() is not (".json" or ".ini" or ".xml" or ".cfg"))continue;
                            var stem=Path.GetFileNameWithoutExtension(f.Name);
                            if(!new[]{"config","setting","desk","box","folder","layout","option","storage","user","profile","organize","collect","widget","360"}.Any(x=>stem.StartsWith(x,StringComparison.OrdinalIgnoreCase)))continue;
                            budget--;
                            try{ReadOrganizerFile(f,Accept);}
                            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or JsonException or System.Xml.XmlException or ArgumentException){}
                        }
                    }
                }
                if(!PathOrder.Equals(user,Folder(Environment.SpecialFolder.UserProfile)))continue;
                foreach(var child in new[]{"",@"\Settings",@"\Config"}){
                    try{
                        using var key=Registry.CurrentUser.OpenSubKey(@"Software\"+sub+child,false);
                        if(key==null)continue;
                        foreach(var k in key.GetValueNames().Where(StorageKey))
                            if(key.GetValue(k,null,RegistryValueOptions.DoNotExpandEnvironmentNames) is string value)Accept(k,value);
                    }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException){}
                }
            }
        }
    }
    static void ReadOrganizerFile(FileInfo file,Action<string,string> accept){
        if((file.Attributes&FileAttributes.ReparsePoint)!=0||file.Length>2097152)return;
        using var stream=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        using var reader=new StreamReader(stream,true);
        var text=reader.ReadToEnd().TrimStart();
        if(text.StartsWith('{')||text.StartsWith('[')&&file.Extension.Equals(".json",StringComparison.OrdinalIgnoreCase)){
            using var json=JsonDocument.Parse(text,new(){AllowTrailingCommas=true,CommentHandling=JsonCommentHandling.Skip});
            void WalkSettings(JsonElement node){
                if(node.ValueKind==JsonValueKind.Array)foreach(var item in node.EnumerateArray())WalkSettings(item);
                if(node.ValueKind!=JsonValueKind.Object)return;
                foreach(var p in node.EnumerateObject()){
                    if(p.Value.ValueKind==JsonValueKind.String)accept(p.Name,p.Value.GetString()!);
                    else if(p.Name.ToLowerInvariant() is not ("history" or "recent" or "backup" or "wallpaper" or "cache" or "downloads"))WalkSettings(p.Value);
                }
            }
            WalkSettings(json.RootElement);
        }else if(text.StartsWith('<')){
            using var xml=System.Xml.XmlReader.Create(new StringReader(text),new(){DtdProcessing=System.Xml.DtdProcessing.Prohibit,XmlResolver=null});
            foreach(var node in XDocument.Load(xml).Descendants()){
                if(!node.HasElements)accept(node.Name.LocalName,node.Value);
                foreach(var a in node.Attributes())accept(a.Name.LocalName,a.Value);
                if((node.Attribute("key")??node.Attribute("name")) is {} key)accept(key.Value,node.Attribute("value")?.Value??node.Value);
            }
        }else{
            foreach(var line in text.Split('\n')){
                int sep=line.IndexOf('=');
                if(sep>0)accept(line[..sep].Trim(),line[(sep+1)..]);
            }
        }
    }
}
