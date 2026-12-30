// Metadata for the existing, authenticated state poll. No titles, messages,
// approval handles or replies in a notification, and no extra per-job poll.
internal static class TaskNotice {
    // Deduplicate repeated state reads without exposing the approval ticket.
    internal static string Sequence(PhoneJob job,string? form){
        var id=form??job.Challenge;
        if(!job.Busy||!AgentLedger.Valid(id))return "";
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.ASCII.GetBytes("tide-notice:"+id)),0,8);
    }
    internal static string Kind(PhoneJob job,bool hasForm){
        if(job.Busy){
            if(hasForm)return "input";
            return AgentLedger.Valid(job.Challenge)?"approval":"";
        }
        return job.Status switch {
            "done"=>"done",
            "failed" or "partial" or "interrupted" or "declined"=>"attention",
            _=>""
        };
    }
}
