internal static class LocalApps {
    internal static string Find(string name,params string[] paths){
        var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var file=Path.Combine(local,"TideWake","paths",name+".txt");
        // One stale or locked override must not break the entire client catalog.
        if(Path.IsPathFullyQualified(file)&&File.Exists(file))try{
            var info=new FileInfo(file);
            if(info.Length is >0 and <=65536&&!info.Attributes.HasFlag(FileAttributes.ReparsePoint)){
                string manual=File.ReadAllText(file).Trim();
                if(Path.IsPathFullyQualified(manual)&&!manual.StartsWith(@"\\")&&File.Exists(manual))return manual;
            }
        }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){}
        foreach(var relative in paths){
            foreach(var root in new[]{Path.Combine(local,"Programs"),local,Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)}){
                string full=Path.Combine(root,relative);
                if(Path.IsPathFullyQualified(full)&&File.Exists(full))return full;
            }
        }
        return "";
    }
}
