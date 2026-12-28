internal static class LocalApps {
    internal static string Find(string name,params string[] paths){
        var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var file=Path.Combine(local,"TideWake","paths",name+".txt");
        if(File.Exists(file)){
            string manual=File.ReadAllText(file).Trim();
            if(Path.IsPathFullyQualified(manual)&&File.Exists(manual))return manual;
        }
        foreach(var relative in paths){
            foreach(var root in new[]{Path.Combine(local,"Programs"),local,Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)}){
                string full=Path.Combine(root,relative);
                if(Path.IsPathFullyQualified(full)&&File.Exists(full))return full;
            }
        }
        return "";
    }
}
