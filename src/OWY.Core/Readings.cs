using System.Text.Json;
using System.Text.Json.Serialization;

namespace OWY.Core;

public sealed record ReceiptChange(long Second, long OutputTokens, bool Observed, bool Partial)
{
    public long? CodexTokens {get;init;}
    public long? CcSwitchTokens {get;init;}
    public int ObservedGroups {get;init;}
    public int PartialGroups {get;init;}
}
public sealed record WorkloadReading(double? TotalTps,double? AverageTps,int ContributingSessions,
    double? Pace300Tps,long Pace300Tokens,bool PacePartial,string Coverage,int PendingCount);
public sealed record SessionReading(double Tps, string Provider, string Model)
{
    public string Workload {get;init;}="codex";
}
public sealed record CodexReading(int Version, long Sequence, double SampledAt, double? TotalTps,
    double? AverageTps, int ContributingSessions,
    [property:JsonPropertyName("pace_300_tps")] double? Pace300Tps,
    [property:JsonPropertyName("pace_300_tokens")] long Pace300Tokens, bool PacePartial,
    string Coverage, string[] Issues, int PendingCount, SessionReading[] Sessions, ReceiptChange[] ReceiptChanges)
{
    public Dictionary<string,WorkloadReading> Groups {get;init;}=[];
    public double? TelemetryReceivedAt {get;init;}
    public long TelemetryBatches {get;init;}
    public static CodexReading Unavailable(string issue) => new(1,0,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()/1000.0,null,null,0,null,0,true,"unavailable",[issue],0,[],[]);
}
public sealed record SensorValue(string Id, string Name, double? Value, string Unit, DateTimeOffset SampledAt, string Status, string Basis)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public double? Maximum {get;init;}
}
public sealed record HardwareReading(DateTimeOffset SampledAt, double? CpuPercent, double? MemoryPercent,
    long? MemoryUsedBytes, long? MemoryTotalBytes, double? UploadBytesPerSecond, double? DownloadBytesPerSecond,
    double? DiskBytesPerSecond, double? GpuPercent, double? BatteryPercent, bool OnBattery, bool BatterySaver,
    double? SystemWatts, string PowerBasis, SensorValue[] Details, string[] Issues)
{
    public double? ComponentWatts {get;init;}
    public string ComponentPowerBasis {get;init;}="unavailable";
    public string ActiveGpu {get;init;}="Unavailable";
    public string ActiveGpuKind {get;init;}="unavailable";
    public double? ActiveGpuWatts {get;init;}
    public string GpuSelectionBasis {get;init;}="GPU activity unavailable";
    public static HardwareReading Empty => new(DateTimeOffset.MinValue,null,null,null,null,null,null,null,null,null,false,false,null,"unavailable",[],[]);
}
public sealed record MonitorReading(DateTimeOffset SampledAt, CodexReading Codex, HardwareReading Hardware, string[] Issues);

public static class Protocol
{
    public const int Version=1;
    public const int MaxFrameBytes=128*1024;
    public static readonly JsonSerializerOptions Json=new(){PropertyNamingPolicy=JsonNamingPolicy.SnakeCaseLower,NumberHandling=JsonNumberHandling.Strict};
    public static CodexReading ParseCodex(string text)
    {
        if(text.Length>MaxFrameBytes)throw new InvalidDataException("Codex worker frame exceeds IPC bound");
        var r=JsonSerializer.Deserialize<CodexReading>(text,Json) ?? throw new InvalidDataException("Empty Codex frame");
        if(r.Version!=1 || r.Sequence<=0 || !double.IsFinite(r.SampledAt) || r.ContributingSessions<0
            || r.ReceiptChanges is null || r.ReceiptChanges.Length>2048 || r.Sessions is null || r.Sessions.Length>512
            || r.Issues is null || r.Issues.Length>256 || r.Coverage is not ("complete" or "partial" or "unavailable" or "initializing"))
            throw new InvalidDataException("Invalid Codex snapshot");
        foreach(var value in new[]{r.TotalTps,r.AverageTps,r.Pace300Tps})
            if(value is {} n && (!double.IsFinite(n)||n<0))throw new InvalidDataException("Invalid Codex rate");
        if(r.Pace300Tokens<0 || r.PendingCount<0 || r.Issues.Any(x=>x is null || x.Length>4096))throw new InvalidDataException("Invalid Codex coverage");
        if(r.TelemetryBatches<0 || r.TelemetryReceivedAt is {} received && (!double.IsFinite(received) || received<0 || received>r.SampledAt+1))throw new InvalidDataException("Invalid telemetry freshness");
        if(r.ReceiptChanges.Any(x=>x is null || x.OutputTokens<0 || x.Second<0 || x.Second>r.SampledAt+1))throw new InvalidDataException("Invalid output receipt");
        if(r.Sessions.Any(x=>x is null || !double.IsFinite(x.Tps)||x.Tps<0 || x.Provider is null || x.Model is null || x.Provider.Length>200 || x.Model.Length>200))throw new InvalidDataException("Invalid session projection");
        if(r.Groups is null || r.Groups.Count>2 || r.Groups.Any(p=>p.Key is not ("codex" or "cc_switch")))
            throw new InvalidDataException("Invalid token workload groups");
        foreach(var group in r.Groups.Values)
        {
            if(group is null || group.ContributingSessions<0 || group.PendingCount<0 || group.Pace300Tokens<0
                || group.Coverage is not ("complete" or "partial" or "unavailable" or "initializing")
                || new[]{group.TotalTps,group.AverageTps,group.Pace300Tps}.Any(v=>v is {} n && (!double.IsFinite(n)||n<0)))
                throw new InvalidDataException("Invalid token workload metric");
        }
        if(r.ReceiptChanges.Any(x=>x.CodexTokens is {} a && (a<0 || a>x.OutputTokens)
            || x.CcSwitchTokens is {} b && (b<0 || b>x.OutputTokens)
            || x.CodexTokens is {} c && x.CcSwitchTokens is {} d && d!=x.OutputTokens-c
            || x.ObservedGroups is <0 or >3 || x.PartialGroups is <0 or >3))
            throw new InvalidDataException("Workload receipts do not conserve combined output");
        if(r.Sessions.Any(x=>x.Workload is not ("codex" or "cc_switch")))
            throw new InvalidDataException("Invalid session workload");
        return r;
    }
}

public static class Display
{
    public static string FanSpeed(SensorValue? fan)
    {
        if(fan is not {Status:"fresh",Unit:"rpm",Value:double current})return "—";
        string limit=fan.Maximum is >0?fan.Maximum.Value.ToString("N0"):"—";
        return $"{current:N0} / {limit} RPM";
    }
    public static string ReceiptInterval(ChartBin bin)
    {
        string time=DateTimeOffset.FromUnixTimeSeconds(bin.Start).ToLocalTime().ToString("MMM d HH:mm:ss");
        string interval=$"{time}  ·  {bin.End-bin.Start}s";
        if(bin.ReceivedTps is null)return interval+"  ·  No observations";
        return $"{interval}  ·  {bin.OutputTokens:N0} tokens  ·  {Rate(bin.ReceivedTps)}"+
            (bin.ReceiptCoverage<1?"  ·  partial":"");
    }

    public static string PowerSummary(HardwareReading reading)
    {
        if(reading.SystemWatts is {} system)return reading.PowerBasis+"  "+Watts(system);
        string? source=reading.ComponentPowerBasis switch
        {
            "APU"=>"AMD package", "iGPU"=>"AMD graphics", "GPU"=>"NVIDIA board",
            "APU+dGPU"=>"AMD + NVIDIA subtotal", _=>null
        };
        return source!=null && reading.ComponentWatts is {} watts?source+"  "+Watts(watts):"Power unavailable";
    }

    public static string Rate(double? value) => value is {} n ? (n>=100?n.ToString("0"):n.ToString("0.#"))+" t/s" : "— t/s";
    public static string Bytes(double? value,bool compact=false)
    {
        if(value is not double rate || !double.IsFinite(rate) || rate<0)return "—";
        // Promote a rounded 1000 to the next decimal byte unit. The narrow
        // taskbar keeps each number to three characters (e.g. 9.8MB or 120KB).
        int unit=0;
        while(unit<3 && rate>=(unit==0 || compact?999.5:999.95)){rate/=1000;unit++;}
        string number=rate.ToString(unit==0 || (compact && rate>=9.95)?"0":"0.#");
        string suffix=unit switch{0=>"B",1=>"KB",2=>"MB",_=>"GB"};
        return compact?number+suffix:number+" "+suffix+"/s";
    }
    public static string Network(double? up,double? down,bool narrow=false)
    {
        string sent=Bytes(up,true),received=Bytes(down,true);
        if(!narrow)return $"↑{sent} ↓{received}";
        // A single shared suffix is unambiguous only for equal units.
        if(sent.Length>=3 && sent[^1]=='B' && char.IsAsciiLetter(sent[^2])
            && received.EndsWith(sent[^2..],StringComparison.Ordinal))
            return $"↑{sent[..^2]} ↓{received[..^2]} {sent[^2..]}";
        return $"↑{sent}↓{received}";
    }
    public static string Tokens(long value) => value>=1_000_000 ? (value/1e6).ToString("0.#")+"M" : value>=1000?(value/1e3).ToString("0.#")+"K":value.ToString();
    public static string Watts(double? value) => value is {} w?w.ToString("0.#")+" W":"— W";
    // Taskbar only. The popup retains the source and measured precision.
    public static string Power(HardwareReading reading) =>
        (reading.SystemWatts??reading.ComponentWatts) is double watts?watts.ToString("0")+" W":"— W";
    public static string Size(double value) => value>=1L<<30?(value/(1L<<30)).ToString("0.#")+" GiB":value>=1<<20?(value/(1<<20)).ToString("0.#")+" MiB":value>=1024?(value/1024).ToString("0.#")+" KiB":value.ToString("0")+" B";
}
