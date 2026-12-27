using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TideDock.Native;

// Pure, local interpreter for TideDock's shell theme snapshot. Never loads XAML,
// instantiates classes by name, runs scripts, or reads a control's text.
internal sealed class ShellRules {
    // Keep the imported blur, shape and opacity of individual controls. Only
    // adjust the neutral glass brush itself, not a second window or scrim.
    internal static uint ThemeTint(uint argb,bool dark)=>argb switch{
        0x25323232u or 0x3A232323u=>dark?0xA6101114u:0xA6F6F7F9u,
        _=>argb
    };
    internal readonly record struct Part(string Kind,string Name,int Index,string Group) {
        static readonly Regex Format=new(@"^([\w.*]+)(?:#([\w.-]+))?(?:\[(\d+)\])?(?:@(\w+))?$",RegexOptions.CultureInvariant);
        public static Part Parse(string text){
            var m=Format.Match(text.Trim());
            if(!m.Success)throw new FormatException("Unsupported selector: "+text);
            return new(m.Groups[1].Value,m.Groups[2].Value,m.Groups[3].Success?
               int.Parse(m.Groups[3].Value,CultureInfo.InvariantCulture):0,m.Groups[4].Value);
        }
        public bool Matches(Part item)=>
            (Kind=="*"||Kind==item.Kind||(!Kind.Contains('.')&&item.Kind.EndsWith("."+Kind,StringComparison.Ordinal))) &&
            (Name==""||Name==item.Name) && (Index==0||Index==item.Index);
    }
    internal readonly record struct Setter(string Property,string State,string Value,bool Capture) {
        internal static Setter Parse(string text){
            int i=text.IndexOf('=');
            if(i<=0)throw new FormatException("Empty setter");
            string[] key=text[..i].TrimEnd(':').Split('@',2);
            bool capture=text.AsSpan(i+1).StartsWith(">");
            return new(key[0],key.Length==2?key[1]:"",text[(i+(capture?2:1))..],capture);
        }
    }
    sealed record Rule(Part[] Path, Setter[] Setters) {
        internal bool Matches(Part[] parts){
            if(parts.Length<Path.Length)return false;
            for(int i=1;i<=Path.Length;i++)if(!Path[^i].Matches(parts[^i]))return false;
            return true;
        }
    }
    readonly List<Rule> rules=[];
    readonly Dictionary<string,string> constants=new(StringComparer.Ordinal);
    internal int SetterCount{get;}
    internal int StateCount{get;}
    internal int SelectorCount{get;}
    static Part[] PathOf(string path)=>path.Split('>').Select(Part.Parse).ToArray();
    internal ShellRules(JsonElement theme){
        foreach(var v in theme.GetProperty("Variables").EnumerateObject())constants.Add(v.Name,v.Value.GetString()!);
        foreach(var item in theme.GetProperty("Controls").EnumerateArray()){
            var setters=item.GetProperty("Setters").EnumerateArray().Select(x=>Setter.Parse(x.GetString()!)).ToArray();
            SetterCount+=setters.Length;SelectorCount++;StateCount+=setters.Count(x=>x.State!="");
            foreach(string s in item.GetProperty("Selector").GetString()!.Split(','))rules.Add(new(PathOf(s),setters));
        }
    }
    static readonly Regex Constant=new(@"\$(\w+)",RegexOptions.CultureInvariant);
    static readonly Regex Resource=new(@"\{ThemeResource (\w+)\}",RegexOptions.CultureInvariant);
    static readonly Regex Expression=new(@"\{\{([^{}]+)\}\}",RegexOptions.CultureInvariant);
    static string? Expr(string code,IReadOnlyDictionary<string,string>? bindings){
        var op=code.Trim().Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(bindings==null || !bindings.TryGetValue(op[0],out var text))return null;
        if(op.Length==1)return text;
        if(!double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out var x) || !double.IsFinite(x))return null;
        if(op.Length==3 && op[1]=="+" && op[2]=="8")return (x+8).ToString(CultureInfo.InvariantCulture);
        if(op.Length==7 && op[1]==">" && op[2]=="1" && op[3]=="?" && op[5]==":")return x>1?op[4]:op[6];
        return null;
    }
    internal Dictionary<string,string> Resolve(string path,string state,bool dark,IReadOnlyDictionary<string,string>? inputs){
        var parts=PathOf(path);
        // State setters outrank base setters within one rule; subsequent, more
        // specific rules can still replace individual properties.
        Dictionary<string,string> result=new(StringComparer.Ordinal);
        foreach(var rule in rules){
            if(!rule.Matches(parts))continue;
            for(int pass=0;pass<(state==""?1:2);pass++){
                foreach(var p in rule.Setters){
                    if(p.Capture || p.State!=(pass==0?"":state))continue;
                    string value=Constant.Replace(p.Value,m=>constants[m.Groups[1].Value]);
                    value=Resource.Replace(value,m=>constants.GetValueOrDefault(m.Groups[1].Value+(dark?"@Dark":"@Light"),m.Value));
                    bool missing=false;
                    value=Expression.Replace(value,m=>{
                        string? val=Expr(m.Groups[1].Value,inputs);
                        if(val==null)missing=true;
                        return val??"";
                    });
                    if(!missing)result[p.Property]=value;
                }
            }
        }
        return result;
    }
    internal Dictionary<string,string> Capture(string path,IReadOnlyDictionary<string,string> original){
        var parts=PathOf(path);
        var result=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var rule in rules.Where(r=>r.Matches(parts)))
            foreach(var p in rule.Setters)
                if(p.Capture && original.TryGetValue(p.Property,out var value))result[p.Value]=value;
        return result;
    }
}
