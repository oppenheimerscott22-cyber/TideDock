using System.IO;

namespace TideDock.Native;

// Suggestions only. No association changes, file opens or automatic launches.
[Flags]
internal enum FileKind { None=0, Image=1, Text=2, Sheet=4, Slides=8, Pdf=16, Video=32, Audio=64, Code=128, Model=256 }
internal static partial class FileAffinity {
    internal static FileKind Classify(string name)=>Path.GetExtension(name).ToLowerInvariant() switch{
        ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" or ".tif" or ".tiff" or ".gif" or ".svg" or
        ".heic" or ".avif" or ".psd" or ".psb" or ".ai" or ".eps" or ".raw" or ".dng" or ".cr3" or ".arw"=>FileKind.Image,
        ".doc" or ".docx" or ".docm" or ".odt" or ".rtf" or ".wps"=>FileKind.Text,
        ".xls" or ".xlsx" or ".xlsm" or ".csv" or ".ods" or ".et"=>FileKind.Sheet,
        ".ppt" or ".pptx" or ".odp" or ".dps"=>FileKind.Slides,
        ".pdf"=>FileKind.Pdf,
        ".mp4" or ".mkv" or ".mov" or ".webm" or ".m4v" or ".avi" or ".mxf"=>FileKind.Video,
        ".mp3" or ".wav" or ".m4a" or ".aac" or ".ogg" or ".flac" or ".opus"=>FileKind.Audio,
        ".txt" or ".md" or ".json" or ".py" or ".ts" or ".js" or ".cpp" or ".cs" or ".java" or
        ".html" or ".css" or ".rs" or ".xml" or ".yaml" or ".go" or ".c" or ".ps1"=>FileKind.Code,
        ".blend" or ".obj" or ".fbx" or ".stl" or ".glb" or ".gltf" or ".usd"=>FileKind.Model,
        _=>FileKind.None
    };
    internal static FileKind Union(IEnumerable<string> paths){
        FileKind kinds=FileKind.None;
        foreach(var p in paths)kinds|=Classify(p);
        return kinds;
    }
}
