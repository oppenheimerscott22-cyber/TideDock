using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace TideDock.Native;

internal static partial class FileAffinity {
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)]static extern uint DragQueryFileW(nint drop,uint index,StringBuilder? buffer,uint capacity);
    [DllImport("ole32.dll")]static extern void ReleaseStgMedium(ref STGMEDIUM medium);

    internal static bool Fits(FileKind kind,string key){
        if(kind==FileKind.None)return false;
        const FileKind office=FileKind.Text|FileKind.Sheet|FileKind.Slides|FileKind.Pdf;
        FileKind accepts=key switch{
            "wps" or "wpspdf" or "et" or "wpp" or "soffice" or "soffice.bin" or "libreoffice"=>office,
            "winword" or "word" or "microsoftword"=>FileKind.Text|FileKind.Pdf,
            "excel" or "microsoftexcel"=>FileKind.Sheet,
            "powerpnt" or "powerpoint" or "microsoftpowerpoint"=>FileKind.Slides,
            "acrord32" or "acrobat" or "sumatrapdf" or "foxitpdfreader" or "msedge" or "chrome" or "quark" or "firefox"=>FileKind.Pdf,
            "photoshop" or "illustrator" or "figma" or "pixso" or "mspaint" or "paintdotnet" or "krita" or
            "lightroom" or "lightroomclassic" or "affinityphoto" or "inkscape" or "photos" or "photosapp"=>FileKind.Image,
            "jianyingpro" or "capcut" or "resolve" or "adobepremierepro" or "afterfx"=>FileKind.Video|FileKind.Audio|FileKind.Image,
            "vlc" or "potplayermini64" or "potplayermini" or "mpv"=>FileKind.Video|FileKind.Audio,
            "audacity" or "audition" or "cloudmusic" or "qqmusic" or "foobar2000"=>FileKind.Audio,
            "code" or "cursor" or "devenv" or "trae" or "traecn" or "notepad" or "notepad++" or "antigravity" or "pycharm64"=>FileKind.Code|FileKind.Sheet,
            "blender" or "maya" or "3dsmax" or "unity" or "unrealeditor"=>FileKind.Model,
            _ when key.StartsWith("adobephotoshop") || key.StartsWith("adobeillustrator") || key.StartsWith("gimp-")=>FileKind.Image,
            _ when key.StartsWith("visualstudiocode")=>FileKind.Code,
            _=>FileKind.None
        };
        return (accepts&kind)!=0;
    }
    internal static FileKind Read(IDataObject data){
        // Some mail and archive sources materialize virtual files on GetData.
        // Leave those to the receiving program, and only inspect plain HDROP.
        if(!FileHover.HasFormat(data,15) || FileHover.VirtualFiles(data))return FileKind.None;
        var format=new FORMATETC{cfFormat=15,dwAspect=DVASPECT.DVASPECT_CONTENT,lindex=-1,tymed=TYMED.TYMED_HGLOBAL};
        data.GetData(ref format,out var medium);
        try{
            if(medium.tymed!=TYMED.TYMED_HGLOBAL || medium.unionmember==0)return FileKind.None;
            var result=FileKind.None;
            var buffer=new StringBuilder(1024);
            uint count=Math.Min(64u,DragQueryFileW(medium.unionmember,uint.MaxValue,null,0));
            for(uint i=0;i<count;i++){
                uint size=DragQueryFileW(medium.unionmember,i,null,0);
                if(size>0 && size<buffer.Capacity && DragQueryFileW(medium.unionmember,i,buffer,(uint)buffer.Capacity)==size)
                    result|=Classify(buffer.ToString());
            }
            return result;
        }finally{ReleaseStgMedium(ref medium);}
    }
}
