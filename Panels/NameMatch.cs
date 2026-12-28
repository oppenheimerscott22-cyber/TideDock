using System.Runtime.InteropServices;
using System.Text;
namespace TideDock.Panels;

// One worker owns the transliterator and scratch space. No dictionary install,
// file-name log, online queries or background process.
internal sealed class NameMatch(string query):IDisposable {
    readonly string[] words=query.Split(' ',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
    readonly char[] scratch=new char[4096];
    readonly StringBuilder joined=new(),initials=new();
    nint transliterator;
    bool started;
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("icu.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern nint utrans_openU(string id,int length,int direction,nint rules,int size,nint parse,ref int error);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("icu.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern void utrans_transUChars(nint t,[In,Out] char[] buf,ref int length,int capacity,int start,ref int limit,ref int error);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("icu.dll",ExactSpelling=true)] static extern void utrans_close(nint handle);
    public void Dispose(){if(transliterator!=0){utrans_close(transliterator);transliterator=0;}}
    void Romanize(string name){
        joined.Clear();initials.Clear();
        if(name.Length>500)return;
        int error=0;
        try{
            if(!started){
                started=true;
                const string id="Han-Latin; NFD; [:Nonspacing Mark:] Remove; NFC; Lower";
                transliterator=utrans_openU(id,id.Length,0,0,0,0,ref error);
            }
            if(transliterator==0)return;
            int len=name.Length,end=len;
            name.CopyTo(0,scratch,0,len);
            utrans_transUChars(transliterator,scratch,ref len,scratch.Length,0,ref end,ref error);
            if(error>0||len>scratch.Length)return;
            bool first=true;
            for(int i=0;i<len;i++){
                char c=scratch[i];
                if(!char.IsAsciiLetterOrDigit(c)){first=true;continue;}
                joined.Append(c);if(first)initials.Append(c);first=false;
            }
        }catch(Exception e) when(e is DllNotFoundException or EntryPointNotFoundException){Dispose();}
    }
    static bool Fuzzy(string value,string word){
        if(word.Length<3)return false;
        int p=0,start=-1;
        for(int i=0;i<value.Length;i++){
            if(char.ToUpperInvariant(value[i])!=char.ToUpperInvariant(word[p]))continue;
            if(start<0)start=i;
            if(++p==word.Length)return i-start<word.Length+Math.Min(5,word.Length);
        }
        return false;
    }
    internal int Score(string name){
        int rank=0;
        string? roman=null,abbr=null;
        foreach(var word in words){
            int pos=name.IndexOf(word,StringComparison.OrdinalIgnoreCase);
            if(pos>=0){rank=Math.Max(rank,pos==0?0:1);continue;}
            // Filter the suffix before transliterating anything. This also
            // makes initials + extension queries like cxwj.pdf meaningful.
            int dot=word.LastIndexOf('.');
            string needle=word;
            if(dot>0 && dot<word.Length-1){
                if(!name.AsSpan().EndsWith(word.AsSpan(dot),StringComparison.OrdinalIgnoreCase))return -1;
                needle=word[..dot];
            }
            if(needle.Length>=2 && char.IsAsciiLetter(needle[0]) && needle.All(char.IsAsciiLetterOrDigit) &&
               name.AsSpan().IndexOfAnyInRange('\u3400','\u9fff')>=0){
                if(roman==null){Romanize(name);roman=joined.ToString();abbr=initials.ToString();}
                if(roman.Contains(needle,StringComparison.OrdinalIgnoreCase)||abbr!.Contains(needle,StringComparison.OrdinalIgnoreCase)){
                    rank=Math.Max(rank,2);continue;
                }
                if(Fuzzy(abbr,needle)||Fuzzy(roman,needle)){rank=4;continue;}
            }
            if(!Fuzzy(name,word))return -1;
            rank=Math.Max(rank,3);
        }
        return rank;
    }
}
