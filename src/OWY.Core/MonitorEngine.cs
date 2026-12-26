using System.Threading.Channels;

namespace OWY.Core;

/// <summary>One accounting consumer. Display updates may coalesce only after this queue.</summary>
public sealed class MonitorEngine : IAsyncDisposable
{
    sealed record Query(int Range,int Count,string? Workload,TaskCompletionSource<HistoryView> Result);
    readonly Channel<object> queue=Channel.CreateBounded<object>(new BoundedChannelOptions(128){SingleReader=true,FullMode=BoundedChannelFullMode.Wait});
    readonly History history;
    readonly Dictionary<string,History> workloads;
    readonly Task consumer;
    MonitorReading latest=new(DateTimeOffset.UtcNow,CodexReading.Unavailable("Starting"),HardwareReading.Empty,[]);
    public MonitorReading Latest=>Volatile.Read(ref latest);
    public long JournalBytes=>history.BytesWritten+workloads.Values.Sum(h=>h.BytesWritten);
    public int JournalFlushes=>history.FlushCount+workloads.Values.Sum(h=>h.FlushCount);
    public string? HistoryIssue=>history.Issue;
    public event Action? Changed;
    public event Action<Exception>? Failed;
    public MonitorEngine(string directory)
    {
        var now=DateTimeOffset.UtcNow;history=new(directory,now);
        workloads=new(){["codex"]=new(Path.Combine(directory,"codex"),now),["cc_switch"]=new(Path.Combine(directory,"cc_switch"),now)};
        workloads["codex"].ImportCodexLegacy(history);consumer=Task.Run(Consume);
    }
    public ValueTask Publish(CodexReading reading)=>queue.Writer.WriteAsync(reading);
    public ValueTask Publish(HardwareReading reading)=>queue.Writer.WriteAsync(reading);
    public async Task<HistoryView> View(int range,int count,string? workload=null)
    {
        var result=new TaskCompletionSource<HistoryView>(TaskCreationOptions.RunContinuationsAsynchronously);
        await queue.Writer.WriteAsync(new Query(range,count,workload,result));return await result.Task;
    }
    async Task Consume()
    {
        try
        {
        await foreach(var item in queue.Reader.ReadAllAsync())
        {
            using(EcoQoS.EnterThread())
            {
                if(item is Query query)
                {try{query.Result.SetResult((query.Workload is null?history:workloads.TryGetValue(query.Workload,out var selected)?selected:throw new ArgumentOutOfRangeException(nameof(query.Workload))).View(query.Range,DateTimeOffset.UtcNow,query.Count));}catch(Exception ex){query.Result.SetException(ex);}continue;}
                var previous=Latest;var now=DateTimeOffset.UtcNow;
                var c=item as CodexReading??previous.Codex;var h=item as HardwareReading??previous.Hardware;
                // Receipt corrections are always accounted before any UI notification.
                var value=new MonitorReading(now,c,h,history.Issue is {} issue?[issue]:[]);
                history.Add(value);
                if(c.Groups.Count==0)workloads["codex"].Add(value);
                else foreach(var pair in c.Groups)
                {
                    var g=pair.Value;int bit=pair.Key=="codex"?1:2;
                    var changes=c.ReceiptChanges.Select(r=>new ReceiptChange(r.Second,
                        (pair.Key=="codex"?r.CodexTokens:r.CcSwitchTokens)??0,
                        (r.ObservedGroups&bit)!=0,(r.PartialGroups&bit)!=0)).ToArray();
                    var grouped=c with{TotalTps=g.TotalTps,AverageTps=g.AverageTps,ContributingSessions=g.ContributingSessions,
                        Pace300Tps=g.Pace300Tps,Pace300Tokens=g.Pace300Tokens,PacePartial=g.PacePartial,Coverage=g.Coverage,
                        PendingCount=g.PendingCount,ReceiptChanges=changes,Groups=[],Sessions=c.Sessions.Where(s=>s.Workload==pair.Key).ToArray()};
                    workloads[pair.Key].Add(value with{Codex=grouped,Hardware=HardwareReading.Empty});
                }
                Volatile.Write(ref latest,value);
            }
            Changed?.Invoke();
        }
        }
        catch(Exception ex)
        {
            // Release blocked producers and queries before reporting the fatal error.
            // The consumer remains faulted so shutdown cannot mistake this for success.
            queue.Writer.TryComplete(ex);
            while(queue.Reader.TryRead(out var item))if(item is Query query)query.Result.TrySetException(ex);
            Failed?.Invoke(ex);throw;
        }
    }
    public async ValueTask DisposeAsync(){queue.Writer.TryComplete();try{await consumer;}finally{history.Dispose();foreach(var child in workloads.Values)child.Dispose();}}
}
