using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace TideDock.Panels;

public sealed partial class DesktopPanel {
    static readonly HashSet<string> OfficeParts=new(".docx .docm .xlsx .xlsm .pptx .pptm .odt .ods .odp .epub".Split(' '),PathOrder);
    // No application automation, external relationships, macros or embedded objects.
    static string ReadDocument(string file,CancellationToken cancel){
        using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        if(stream.Length>256L*1024*1024)throw new InvalidDataException();
        using var zip=new ZipArchive(stream,ZipArchiveMode.Read);
        const int max=48000;
        long remaining=24L<<20;
        var text=new StringBuilder();
        var shared=new List<string>();
        var ext=Path.GetExtension(file).ToLowerInvariant();
        bool sheet=ext is ".xlsx" or ".xlsm";
        bool slides=ext is ".pptx" or ".pptm";
        string prefix=sheet?"xl/worksheets/sheet":"ppt/slides/slide";
        IEnumerable<ZipArchiveEntry> sections;
        if(slides||sheet){
            int Order(ZipArchiveEntry z)=>int.TryParse(Path.GetFileNameWithoutExtension(z.FullName[prefix.Length..]),out var i)?i:int.MaxValue;
            sections=zip.Entries.Where(z=>z.FullName.StartsWith(prefix,StringComparison.Ordinal)&&z.FullName.EndsWith(".xml")&&Order(z)!=int.MaxValue).OrderBy(Order);
            if(sheet&&zip.GetEntry("xl/sharedStrings.xml") is {} strings)sections=sections.Prepend(strings);
        }else if(ext==".epub")sections=zip.Entries.Where(z=>Path.GetExtension(z.Name).ToLowerInvariant() is ".xhtml" or ".html");
        else sections=[zip.GetEntry(ext.StartsWith(".od")?"content.xml":"word/document.xml")??throw new InvalidDataException()];
        bool cut=false;
        foreach(var part in sections.Take(100)){
            cancel.ThrowIfCancellationRequested();
            if(part.Length>remaining){cut=true;break;}
            remaining-=part.Length;
            bool table=part.FullName=="xl/sharedStrings.xml";
            if(!table&&(sheet||slides||ext==".epub"))text.AppendLine().AppendLine("── "+part.Name+" ──");
            using var input=part.Open();
            using var xml=XmlReader.Create(input,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=24L<<20});
            while(xml.Read()){
                cancel.ThrowIfCancellationRequested();
                if(text.Length>=max){cut=true;break;}
                var name=xml.LocalName;
                if(xml.NodeType==XmlNodeType.EndElement){
                    if(name is "p" or "row" or "table-row" or "h" or "li" or "tr")text.AppendLine();
                    if(name is "tc" or "td")text.Append("    ");
                    continue;
                }
                if(xml.NodeType!=XmlNodeType.Element){
                    if((ext==".epub"||ext.StartsWith(".od"))&&xml.NodeType==XmlNodeType.Text)text.Append(xml.Value);
                    continue;
                }
                if(name is "br" or "line-break")text.AppendLine();
                if(name=="tab")text.Append("    ");
                if(sheet && ((table&&name=="si")||(!table&&name=="c"))){
                    using var subtree=xml.ReadSubtree();
                    var cell=XElement.Load(subtree);
                    string value=string.Concat(cell.Descendants().Where(n=>n.Name.LocalName is "t" or "v").Select(n=>n.Value));
                    if(table){
                        if(shared.Count>=32000){cut=true;break;}
                        shared.Add(value);
                    }else{
                        if(cell.Attribute("t")?.Value=="s")value=int.TryParse(value,out int n)&&n>=0&&n<shared.Count?shared[n]:"…";
                        text.Append(cell.Attribute("r")?.Value).Append(": ").Append(value).Append("    ");
                    }
                }else if(!sheet&&name=="t"&&ext!=".epub"&&!ext.StartsWith(".od")){
                    using var sub=xml.ReadSubtree();sub.Read();text.Append(sub.ReadElementContentAsString());
                }
            }
            if(text.Length>=max)break;
        }
        if(text.Length>max)text.Length=max;
        if(cut)text.AppendLine("\n… 已达预览上限，请打开原件查看全文");
        if(text.Length==0)text.Append("未发现可提取的正文");
        return text.ToString();
    }
}
