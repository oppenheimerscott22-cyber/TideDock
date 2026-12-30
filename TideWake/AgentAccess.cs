// Agent access is separate from the short-lived file transfer session.
// A grant covers a single paired owner. It never implies history, file or project access.
internal static class AgentAccess {
    internal readonly record struct Lease(DateTime Epoch,bool Trusted) {
        internal bool Allowed=>Epoch!=default;
    }
    static string Read(string file,out DateTime stamp){
        stamp=default;
        try{
            var node=new FileInfo(file);
            if(!node.Exists||node.Length is <1 or >128||(node.Attributes&FileAttributes.ReparsePoint)!=0)return "";
            var before=node.LastWriteTimeUtc;
            var text=File.ReadAllText(file);
            node.Refresh();
            if(!node.Exists||node.LastWriteTimeUtc!=before||before>DateTime.UtcNow.AddMinutes(1))return "";
            stamp=before;return text;
        }catch(IOException){}catch(UnauthorizedAccessException){}
        return "";
    }
    internal static Lease Current(string link,string owner){
        if(owner.Length!=64||!owner.All(char.IsAsciiHexDigit))return default;
        var now=DateTime.UtcNow;
        string grant=Read(Path.Combine(link,"agent-allow"),out var issued);
        if(grant.Length>65&&grant[64]==':'&&grant.AsSpan(0,64).SequenceEqual(owner)&&
           long.TryParse(grant.AsSpan(65),System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var ends)&&
           ends>DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            return new(issued,true);
        // Existing users may still explicitly approve a single task during an active link.
        // An ordinary file connection never authorizes unattended execution.
        if(Read(Path.Combine(link,"accepted"),out var accepted)==owner&&accepted>now.AddHours(-8))
            return new(accepted,false);
        return default;
    }
    internal static bool Native(string link,string owner,long epoch){
        if(epoch<=0||owner.Length!=64||!owner.All(char.IsAsciiHexDigit))return false;
        Lease lease=Current(link,owner);
        if(!lease.Trusted||lease.Epoch.Ticks!=epoch)return false;
        if(Read(Path.Combine(link,"history-device"),out var selected)!=owner)return false;
        var full=Read(Path.Combine(link,"agent-native"),out _);
        return full==FormattableString.Invariant($"{owner}:{epoch}:{selected.Ticks}");
    }
}
