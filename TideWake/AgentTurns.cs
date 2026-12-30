// All TurnBook and Slot transitions run under AgentJobs.gate. Never await under
// that lock. One resident slot per agent; the durable ledger owns older turns.
internal static partial class AgentJobs {
    readonly record struct TurnKey(string Owner,long Epoch,string Agent,string Thread,string Request){
        public static TurnKey Of(PhoneJob j)=>new(j.Owner,j.Epoch,j.Agent,j.Thread,j.Request);

        public bool Matches(string owner,long epoch,IQueryCollection q)=>
            Owner==owner&&Epoch==epoch&&(!q.TryGetValue("agent",out var agent)||agent.ToString()==Agent)&&
            (!q.TryGetValue("thread",out var thread)||thread.ToString()==Thread)&&
            (!q.TryGetValue("engine",out var engine)||engine.ToString()==AgentClients.Engine(Agent));

        // Receipt data (native ID, status, applied model, timestamps) is allowed
        // to change. An already submitted request body and destination are not.
        public static bool Replay(PhoneJob prior,PhoneJob incoming)=>
            Of(prior)==Of(incoming)&&prior.Prompt==incoming.Prompt&&prior.Project==incoming.Project&&
            prior.Model==incoming.Model&&prior.Effort==incoming.Effort&&prior.Origin==incoming.Origin&&
            prior.Existing==incoming.Existing&&prior.FromPc==incoming.FromPc&&
            prior.FileName==incoming.FileName&&prior.FileDigest==incoming.FileDigest;
    }

    sealed class Slot {
        // A single last-served immutable string per live turn, never a buffer of
        // every token. Losing this cursor only costs one full read.
        long servedRevision=-1;
        string servedText="";
        public (long From,string Prefix) SnapshotBase(long since,int length){
            var prior=servedText;
            var revision=servedRevision;
            if(!Row.Busy){servedText="";servedRevision=-1;return (-1,"");}
            servedText=Row.Answer;servedRevision=Revision;
            if(since<0||since!=revision||length!=prior.Length||length<64||
               since>Revision||char.IsHighSurrogate(prior[^1]))return (-1,"");
            return (revision,prior);
        }
        public readonly TurnKey Key;
        public PhoneJob Row {get;private set;}
        public readonly long Began=Environment.TickCount64;
        public readonly CancellationTokenSource Stop=new();
        public TaskCompletionSource<bool>? Decision;
        public AgentQuestions? Form;
        public Steering? Steer;
        public long Revision {get;private set;}
        public long Flushed;
        PhoneJob? unsavedFinal;
        TaskCompletionSource? changed;
        public Slot(PhoneJob row){Row=row;Key=TurnKey.Of(row);}

        // All clients waiting for the same revision share the notification.
        // Cancellation and timeout are local to WaitAsync, never to this source.
        public Task? Watch(long since){
            if(!Row.Busy||since!=Revision)return null;
            return (changed??=new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        }
        public bool Accepts(PhoneJob row)=>Row.Busy&&Key==TurnKey.Of(row);
        public bool Publish(PhoneJob row){
            if(!Accepts(row))return false;
            // Never mutate a step array: a response may still be serializing it.
            var steps=Row.Steps??[];
            if(row.Busy&&row.Detail.Length is >0 and <=100&&!row.Detail.Contains('\n')&&
               (steps.Length==0||steps[^1]!=row.Detail)){
                var count=Math.Min(steps.Length,15);
                var updated=new string[count+1];
                Array.Copy(steps,steps.Length-count,updated,0,count);
                updated[count]=row.Detail;
                steps=updated;
            }
            if(!row.Busy){row=row with{Challenge="",Question=""};servedText="";servedRevision=-1;}
            // A producer may publish a snapshot prepared just before the
            // steering receipt. Never lose already acknowledged user input.
            var supplements=(Row.Supplements?.Length??0)>(row.Supplements?.Length??0)?Row.Supplements:row.Supplements;
            Row=row with{Steps=steps,DurationMs=Environment.TickCount64-Began,Supplements=supplements};
            Revision++;
            var notify=changed;
            changed=null;
            notify?.TrySetResult();
            return true;
        }
        public bool RetryFinal(AgentLedger store)=>unsavedFinal==null||Save(store,false);
        public bool Save(AgentLedger store,bool partial){
            if(partial&&Row.Busy&&Environment.TickCount64-Flushed<750)return true;
            var data=unsavedFinal??Row;
            try{
                store.Write(data);
                Row=data;unsavedFinal=null;Flushed=Environment.TickCount64;
                return true;
            }
            catch(Exception){
                // Publish and save share the same gate. Pollers see the warning
                // with this revision, including on a terminal write failure.
                if(!data.Busy)unsavedFinal=data;
                Row=data with{Detail="本地记录未保存，检查磁盘空间"};
                return false;
            }
        }
    }

    sealed class TurnBook {
        readonly Dictionary<string,Slot> agents=new(StringComparer.Ordinal);
        readonly Dictionary<string,Slot> requests=new(StringComparer.Ordinal);
        public IEnumerable<Slot> Values=>agents.Values;
        public Slot? Latest {get;private set;}
        public Slot? Find(string request)=>requests.GetValueOrDefault(request);
        public Slot? ByAgent(string agent)=>agents.GetValueOrDefault(agent);
        public void Add(string agent,Slot slot){
            if(agent!=slot.Key.Agent||agents.ContainsKey(agent)||requests.ContainsKey(slot.Key.Request))
                throw new InvalidOperationException("Conflicting turn identity");
            agents.Add(agent,slot);
            requests.Add(slot.Key.Request,slot);
            Latest=slot;
        }
        public void Remove(string agent){
            if(!agents.Remove(agent,out var previous))return;
            requests.Remove(previous.Key.Request);
            if(Latest==previous)Latest=null;
        }
        public void Report(PhoneJob row,AgentLedger store,bool partial){
            if(Find(row.Request) is not {} slot||!slot.Publish(row))return;
            Latest=slot;
            slot.Save(store,partial);
        }
        // 202 + null means a replay, not permission to launch another worker.
        public int Admit(PhoneJob row,AgentLedger store,out Slot? accepted){
            accepted=null;
            var prior=Find(row.Request)?.Row;
            if(prior==null&&!store.TryLookup(row.Request,out prior))return 507;
            if(prior!=null)return TurnKey.Replay(prior,row)?202:409;
            if(ByAgent(row.Agent) is {} last){
                if(last.Row.Busy)return 429;
                // Never evict the only copy of the previous completed answer.
                if(!last.RetryFinal(store))return 507;
                if(Environment.TickCount64-last.Began<500)return 429;
            }
            try{store.Write(row);}catch{return 507;}
            Remove(row.Agent);
            Add(row.Agent,accepted=new(row));
            return 202;
        }
    }
}
