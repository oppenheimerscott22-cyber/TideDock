using System.Text.Json;
namespace TideDock.Space;

internal sealed class FilingRule {
    public string Widget {get;set;}="";
    public string Target {get;set;}="";
    public bool Enabled {get;set;}
    public string Include {get;set;}="";
    public string Exclude {get;set;}="";
    internal bool For(SpaceItem t)=>Target!=""?Target==t.Id:Widget!=""&&string.Equals(Widget,t.Original,StringComparison.OrdinalIgnoreCase);
    static readonly Dictionary<string,string> names=new(StringComparer.OrdinalIgnoreCase){
        ["Documents"]="文档",["Images"]="图片",["Shortcuts"]="快捷方式",["Packages"]="压缩包",
        ["Other"]="其他",["Videos"]="视频",["Audio"]="音频",["Music"]="音频",["Archives"]="压缩包",
        ["Word"]="文字",["Excel"]="表格",["PowerPoint"]="演示",["Presentations"]="演示",["Spreadsheets"]="表格"
    };
    internal static void Import(SpaceLayout model,string root){
        if(model.ImportedFiling)return;
        try{
            if(SpaceLayout.ReadSmall(Path.Combine(root,"settings.json")) is not {} raw)return;
            using var doc=JsonDocument.Parse(raw);
            var data=doc.RootElement;
            if(!data.TryGetProperty("desktopOrganizationRules",out var rules))return;
            List<FilingRule> imported=[];
            foreach(var r in rules.EnumerateArray().Take(200)){
                string[] Read(string k)=>r.TryGetProperty(k,out var a)&&a.ValueKind==JsonValueKind.Array?
                    a.EnumerateArray().Select(v=>v.GetString()??"").Where(v=>v.Length>0).ToArray():[];
                var id=r.GetProperty("targetWidgetId").GetString();
                if(string.IsNullOrEmpty(id))continue;
                var tokens=Read("categoryIds").Concat(Read("subtypeIds")).Select(v=>names.GetValueOrDefault(v,v)).Concat(Read("extensions"));
                imported.Add(new(){Widget=id,Enabled=r.TryGetProperty("isEnabled",out var e)&&e.ValueKind==JsonValueKind.True,
                    Include=string.Join(",",tokens),Exclude=string.Join(",",Read("excludedExtensions"))});
            }
            if(data.TryGetProperty("desktopAutoOrganizationDelaySeconds",out var seconds)&&seconds.TryGetInt32(out var n))
                model.FilingDelay=Math.Clamp(n,1,300);
            model.FilingRules.AddRange(imported);
            model.ImportedFiling=true;
        }catch(Exception e){App.Log("organization import "+e.GetType().Name);}
    }
    internal static SpaceItem? Match(SpaceLayout model,string path){
        var ext=Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        var type=ext switch{
            "lnk" or "url" or "appref-ms"=>"快捷方式",
            "doc" or "docx" or "wps" or "rtf" or "odt"=>"文字",
            "xlsx" or "xls" or "csv" or "et" or "ods"=>"表格",
            "ppt" or "pptx" or "dps" or "odp"=>"演示",
            "mp3" or "flac" or "wav" or "m4a" or "aac" or "ogg"=>"音频",
            "mp4" or "mkv" or "mov" or "avi" or "webm" or "wmv"=>"视频",
            _=>""
        };
        var group=type switch{"文字" or "表格" or "演示"=>"文档","音频" or "视频"=>"影音",_=>SpaceLayout.Category(path,false)};
        int best=0;SpaceItem? chosen=null;
        foreach(var t in model.Folders()){
            if(t.Managed&&t.Original!=""||t.Links.Contains(path,StringComparer.OrdinalIgnoreCase))continue;
            void Score(string include,string exclude){
                var skip=SpaceIntake.Tokens(exclude);
                if(skip.Contains(ext)||skip.Contains("*"))return;
                var tokens=SpaceIntake.Tokens(include);
                int rank=tokens.Contains(ext)?4:tokens.Contains(type)?3:tokens.Contains(group)?2:tokens.Contains("*")?1:0;
                if(rank>best){chosen=t;best=rank;}
            }
            foreach(var r in model.FilingRules.Where(r=>r.Enabled&&r.For(t)))Score(r.Include,r.Exclude);
            if(t.Managed&&t.AutoReceive)Score(t.Accept,t.Exclude);
        }
        return chosen;
    }
}
