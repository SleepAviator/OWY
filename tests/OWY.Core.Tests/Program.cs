using System.Text;
using OWY.Core;
using OWY.Hardware;

if(args.Contains("--direct-sensors-live")){await DirectSensorTests.Live(args);return;}
if(args.Contains("--sys-meter-live"))
{
    await using var sensors=new WindowsSensors(h=>{
        Console.WriteLine($"{h.SampledAt:HH:mm:ss} {Display.PowerSummary(h)}");
        return ValueTask.CompletedTask;
    });
    sensors.EnableTaskbarPower(true);sensors.Start();
    await Task.Delay(8000);
    Equal("System (SYS)",sensors.Latest.PowerBasis,"AC SYS meter on supported Arm devices");
    Equal(true,sensors.Latest.SystemWatts>0,"Live system rail");
    Equal<double?>(null,sensors.Latest.GpuPercent,"Power does not require GPU polling");
    sensors.EnableTaskbarPower(false);await Task.Delay(1800);
    Equal<double?>(null,sensors.Latest.SystemWatts,"Clear when hidden");
    sensors.EnableTaskbarPower(true);await Task.Delay(3000);
    Equal("System (SYS)",sensors.Latest.PowerBasis,"Meter restarts when visible");
    sensors.Suspend(true);await Task.Delay(1800);
    Equal<double?>(null,sensors.Latest.SystemWatts,"Drop SYS reading on suspension");
    sensors.Suspend(false);await Task.Delay(3000);
    Equal("System (SYS)",sensors.Latest.PowerBasis,"New baseline on resume");
    return;
}
if(args.Contains("--direct-collector-live")){await DirectSensorTests.CollectorLive(args);return;}
if(args.Contains("--nvidia-extra-active-check")){await NvidiaExtraLive.Run(args);return;}
if(args.Contains("--direct-collapsed-check")){await DirectSensorTests.CollapsedLive();return;}
if(args.Contains("--gpu-auto-live")){await GpuTests.Live();return;}
if(args.Contains("--nvidia-live")){await NvidiaTests.Live();return;}
if(args.Contains("--power-query-compare")){await PowerQueryComparison.Run(args);return;}
if(args.Contains("--ecoqos-live")){await EcoQoSTests.Live(args);return;}
if(args.Contains("--hardware-idle"))
{
    await using var sensors=new WindowsSensors(_=>ValueTask.CompletedTask,true);
    sensors.EnableTaskbarPower(args.Contains("--taskbar-power"));sensors.Start();await Task.Delay(30000);
    if(args.Contains("--clear-components")){sensors.EnableTaskbarPower(false);await Task.Delay(5000);}
    using var process=System.Diagnostics.Process.GetCurrentProcess();var before=process.TotalProcessorTime.TotalSeconds;
    var beforeCosts=sensors.CpuMilliseconds;
    var clock=System.Diagnostics.Stopwatch.StartNew();await Task.Delay(60000);process.Refresh();
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{seconds=clock.Elapsed.TotalSeconds,one_core_percent=100*(process.TotalProcessorTime.TotalSeconds-before)/clock.Elapsed.TotalSeconds,
        cpu_milliseconds=sensors.CpuMilliseconds.ToDictionary(p=>p.Key,p=>p.Value-beforeCosts.GetValueOrDefault(p.Key)),devices=sensors.DeviceDiagnostics},Protocol.Json));
    return;
}

static void Equal<T>(T expected,T actual,string scenario) {if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new InvalidOperationException($"{scenario}: expected {expected}, got {actual}");}
var root=Path.Combine(Path.GetTempPath(),"OWY-tests-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    EcoQoSTests.Run();
    TaskbarGeometryTests.Run();
    await GpuTests.Run();
    NvidiaTests.Run();
    DirectSensorTests.Run();
    var protocol=Protocol.ParseCodex("""
        {"version":1,"sequence":1,"sampled_at":1791504000,"total_tps":120,"average_tps":40,
         "contributing_sessions":3,"pace_300_tps":2.5,"pace_300_tokens":750,"pace_partial":false,
         "coverage":"complete","issues":[],"pending_count":0,"sessions":[],"receipt_changes":[]}
        """);
    Equal(2.5d,protocol.Pace300Tps!.Value,"Python IPC five minute rate field");
    Equal(750L,protocol.Pace300Tokens,"Python IPC output count field");
    var mixed=Protocol.ParseCodex("""
        {"version":1,"sequence":1,"sampled_at":1791504000,"total_tps":100,"average_tps":50,
         "contributing_sessions":2,"pace_300_tps":1.6666666666666667,"pace_300_tokens":500,"pace_partial":false,
         "coverage":"complete","issues":[],"pending_count":0,"sessions":[],
         "groups":{"codex":{"total_tps":60,"average_tps":60,"contributing_sessions":1,"pace_300_tps":1,"pace_300_tokens":300,"pace_partial":false,"coverage":"complete","pending_count":0},
                   "cc_switch":{"total_tps":40,"average_tps":40,"contributing_sessions":1,"pace_300_tps":0.6666666666666666,"pace_300_tokens":200,"pace_partial":false,"coverage":"complete","pending_count":0}},
         "receipt_changes":[{"second":1791503999,"output_tokens":500,"observed":true,"partial":false,"codex_tokens":300,"cc_switch_tokens":200,"observed_groups":3,"partial_groups":0}]}
        """);
    Equal(40d,mixed.Groups["cc_switch"].TotalTps!.Value,"CC-Switch IPC is preserved");
    var groupRoot=Path.Combine(root,"workloads");
    // Restarted history is coarse by minute: use a completed minute so this
    // assertion never depends on the wall clock's position within a minute.
    var groupNow=DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()/60*60-2);
    var groupStamp=groupNow.ToUnixTimeSeconds();
    await using(var engine=new MonitorEngine(groupRoot))
    {
        await engine.Publish(mixed with{SampledAt=groupStamp,ReceiptChanges=[mixed.ReceiptChanges[0] with{Second=groupStamp}]});
        var combined=await engine.View(600,120);
        Equal(500L,combined.OutputTokens,"Combined history counts both sources once");
        Equal(300L,(await engine.View(600,120,"codex")).OutputTokens,"Codex history stays separate");
        Equal(200L,(await engine.View(600,120,"cc_switch")).OutputTokens,"CC-Switch history stays separate");
        Equal(0L,engine.JournalBytes,"Workload charts do not introduce per-second writes");
    }
    using(var restoredCombined=new History(groupRoot,DateTimeOffset.UtcNow))
    using(var legacy=new History(Path.Combine(root,"legacy-import"),DateTimeOffset.UtcNow))
    {
        legacy.ImportCodexLegacy(restoredCombined);
        Equal(0L,legacy.View(600,DateTimeOffset.UtcNow).OutputTokens,"Mixed history never becomes legacy Codex");
    }
    await using(var restoredEngine=new MonitorEngine(groupRoot))
    {
        Equal(500L,(await restoredEngine.View(600,120)).OutputTokens,"Combined history survives restart");
        Equal(300L,(await restoredEngine.View(600,120,"codex")).OutputTokens,"Codex history survives restart");
        Equal(200L,(await restoredEngine.View(600,120,"cc_switch")).OutputTokens,"CC-Switch history survives restart");
    }
    // Dispose flushes against today's clock. Keep the fixture in retention
    // and start at UTC midnight so the test always writes a single daily file.
    var epoch=new DateTimeOffset(DateTime.UtcNow.Date.AddDays(-1),TimeSpan.Zero);
    var clock=epoch;
    using(var history=new History(root,epoch))
    {
        for(int i=0;i<900;i++)
        {
            clock=epoch.AddSeconds(i);
            var codex=new CodexReading(1,i+1,clock.ToUnixTimeSeconds(),120,40,3,1,300,false,"complete",[],0,[],[new(clock.ToUnixTimeSeconds(),i==601?300:0,true,false)]);
            history.Add(new(clock,codex,HardwareReading.Empty,[]));
        }
        Equal(0L,history.BytesWritten,"No per-second journal writes");
        var snapshot=history.View(600,clock,120);
        Equal(120d,snapshot.Bins[^1].TotalTps!.Value,"Live total aggregation");
        Equal(40d,snapshot.Bins[^1].AverageTps!.Value,"Average session aggregation");
        history.Add(new(epoch.AddSeconds(900),CodexReading.Unavailable("test gap"),HardwareReading.Empty,[]));
        Equal(true,history.BytesWritten>0,"15 minute flush writes completed minutes");
        Equal(1,history.FlushCount,"Single flush cycle");
        foreach(int range in History.Ranges)Equal(120,history.View(range,clock).Bins.Length,$"Range {range}");
        var correction=new CodexReading(1,901,epoch.AddSeconds(901).ToUnixTimeSeconds(),0,null,0,0,0,false,"complete",[],0,[],[new(epoch.AddSeconds(601).ToUnixTimeSeconds(),100,true,false)]);
        history.Add(new(epoch.AddSeconds(901),correction,HardwareReading.Empty,[]));
        history.Flush(epoch.AddSeconds(902),true);
        Equal(100L,history.View(3600,epoch.AddSeconds(902),60).OutputTokens,"Authority corrections update original minute");
    }
    string file=Directory.GetFiles(root,"*.jsonl").Single();
    File.AppendAllText(file,"{\"version\":1,\"minute\":",Encoding.UTF8);
    using(var restored=new History(root,epoch.AddMinutes(16)))
    {
        Equal(100L,restored.View(3600,epoch.AddMinutes(16),60).OutputTokens,"Restart restores latest record revision");
        Equal("Recovered an interrupted journal record",restored.Issue,"Incomplete final record recovery");
        Equal(0L,restored.BytesWritten,"Startup has no exports");
    }
    Equal("—",Display.Bytes(null,true),"Missing traffic is distinct from idle");
    Equal("0 B/s",Display.Bytes(0),"Idle link");
    Equal("1 KB/s",Display.Bytes(1000),"Decimal network units");
    Equal("1MB",Display.Bytes(999_600,true),"Compact traffic promotes a rounded 1000K");
    Equal("1 MB/s",Display.Bytes(1_000_000),"Full rate in popup");
    Equal("12MB",Display.Bytes(12_300_000,true),"Narrow network values stay legible");
    Equal("2GB",Display.Bytes(2_000_000_000,true),"Gigabytes per second");
    Equal("↑14KB ↓3MB",Display.Network(14000,3000000),"Uppercase B marks byte rates");
    Equal("↑14KB↓3MB",Display.Network(14000,3000000,true),"Mixed units remain explicit");
    Equal("↑140 ↓320 KB",Display.Network(140000,320000,true),"Tight layout shares matching units");
    Equal("↑—↓0B",Display.Network(null,0,true),"No observation stays distinct from zero");
    Equal("— W",Display.Power(HardwareReading.Empty),"Missing power remains explicit");
    var componentReading=HardwareReading.Empty with{ComponentWatts=28,ComponentPowerBasis="APU+dGPU"};
    Equal("28 W",Display.Power(componentReading),"Taskbar power omits the source label");
    Equal("29 W",Display.Power(componentReading with{ComponentWatts=28.7,ComponentPowerBasis="APU"}),"Round only the taskbar wattage");
    var stripRows=OWY.Taskbar.TaskbarHost.Rows("↑12KB ↓1.3MB","42 t/s","28 W",false);
    Equal(2,stripRows.Length,"At most two taskbar lines");
    Equal("↑12KB ↓1.3MB",stripRows[0],"Both rates go on top");
    Equal("42 t/s  28 W",stripRows[1],"Token rate and power share the bottom line");
    Equal("42t/s  28W",OWY.Taskbar.TaskbarHost.Rows("↑12KB ↓1.3MB","42 t/s","28 W",true)[1],"Compact units");
    Equal("42 t/s  28 W",OWY.Taskbar.TaskbarHost.Rows("","42 t/s","28 W",false)[0],"No split when network is disabled");
    Equal("42 t/s",OWY.Taskbar.TaskbarHost.Rows("↑12KB ↓1.3MB","42 t/s","",false)[1],"Power can be hidden");
    // Measured compact widths in pixels at 200% scaling, padding included.
    string[] selected=[];
    int FitStrip(int width,string rate="20 t/s",string power="25 W")
    {
        selected=[];
        return OWY.Taskbar.TaskbarHost.FitRows("↑12KB ↓1.3MB","↑12KB↓1.3MB",rate,power,rows=>
        {
            int Pixels(string row)=>row switch
            {
                ""=>0,"20t/s"=>65,"—t/s"=>63,"25W"=>60,"20t/s  25W"=>127,
                "20 t/s" or "— t/s" or "25 W" or "— W"=>75,_=>180
            };
            if(rows.Any(row=>Pixels(row)>width))return false;
            selected=rows;return true;
        });
    }
    Equal(1,FitStrip(110),"Keep watts in a narrow gap");
    Equal("20 t/s|25 W",string.Join("|",selected),"Stack rate above power");
    Equal(1,FitStrip(110,"— t/s","— W"),"Keep the waiting layout stable");
    Equal("— t/s|— W",string.Join("|",selected),"Preserve unavailable readings");
    Equal(1,FitStrip(65),"Compact stacked rows fit at the exact boundary");
    Equal("20t/s|25W",string.Join("|",selected),"Tighten spacing before dropping watts");
    Equal(0,FitStrip(110,power:""),"Respect hidden watts");
    Equal("20t/s|",string.Join("|",selected),"Do not restore disabled power");
    Equal(0,FitStrip(65,power:"125 W"),"Retain rate alone if power is too wide");
    Equal(-1,FitStrip(64),"Never overlap a taskbar button");
    Equal(2,FitStrip(180),"Restore network when space returns");
    Equal("↑12KB ↓1.3MB|20 t/s  25 W",string.Join("|",selected),"Full layout returns automatically");
    Equal<double?>(null,componentReading.SystemWatts,"Component subtotal never becomes whole-system power");
    Equal("25 W",Display.Power(componentReading with{SystemWatts=25,PowerBasis="Battery discharge"}),"Whole-system battery reading takes precedence");
    Equal("Battery discharge  25 W",Display.PowerSummary(componentReading with{SystemWatts=25,PowerBasis="Battery discharge"}),"Battery source supersedes component subtotal");
    var measured=componentReading with{SystemWatts=WindowsSensors.SystemRailWatts(14420),PowerBasis="System (SYS)"};
    Equal(14.42d,measured.SystemWatts!.Value,"System rail milliwatts convert to watts");
    Equal("14 W",Display.Power(measured),"Never add overlapping component power");
    Equal("System (SYS)  "+Display.Watts(14.42),Display.PowerSummary(measured),"Identify the AC system meter in the popup");
    foreach(double? bad in new double?[]{null,0,-1,double.NaN,double.PositiveInfinity,2_000_001})
        Equal<double?>(null,WindowsSensors.SystemRailWatts(bad),"Invalid meter readings stay unavailable");
    Equal("AMD + NVIDIA subtotal  28 W",Display.PowerSummary(componentReading),"Popup labels component totals");
    Equal("NVIDIA board  28 W",Display.PowerSummary(componentReading with{ComponentPowerBasis="GPU"}),"GPU-only power is not system power");
    Equal("Power unavailable",Display.PowerSummary(HardwareReading.Empty),"No guessed watts");
    var bin=new ChartBin(0,30,null,null,900,0,1,1);
    Equal(true,Display.ReceiptInterval(bin).EndsWith("900 tokens  ·  30 t/s"),"One chart shows count and received output per second");
    Equal(true,Display.ReceiptInterval(bin with{OutputTokens=0}).EndsWith("0 tokens  ·  0 t/s"),"Observed idle");
    Equal(true,Display.ReceiptInterval(bin with{OutputTokens=0,ReceiptObservedCoverage=0,ReceiptCoverage=0}).EndsWith("No observations"),"Missing interval");
    Equal(true,Display.ReceiptInterval(bin with{ReceiptCoverage=0.5}).EndsWith("partial"),"Partial interval");
    Equal(25d,WindowsSensors.DischargeWatts(false,false,true,-25000)!.Value,"Battery discharge in signed milliwatts");
    Equal<double?>(null,WindowsSensors.DischargeWatts(true,false,true,-25000),"AC excludes battery discharge substitute");
    Equal<double?>(null,WindowsSensors.DischargeWatts(false,true,false,25000),"Charging rate never becomes system power");
    Equal<double?>(null,WindowsSensors.DischargeWatts(false,false,true,-1),"Unknown battery rate");
    using(var line=new StreamReader(new MemoryStream("123456\n"u8.ToArray())))
    {
        bool rejected=false;try{await new BoundedLineReader(line,4).Read(CancellationToken.None);}catch(InvalidDataException){rejected=true;}
        Equal(true,rejected,"IPC input is bounded");
    }
    using(var line=new StreamReader(new MemoryStream("first\nsecond\n"u8.ToArray())))
    {
        var frames=new BoundedLineReader(line);
        Equal("first",await frames.Read(CancellationToken.None),"First buffered frame");
        Equal("second",await frames.Read(CancellationToken.None),"Remaining buffered frame is retained");
    }
    using(var output=new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.Out))
    using(var input=new System.IO.Pipes.AnonymousPipeClientStream(System.IO.Pipes.PipeDirection.In,output.ClientSafePipeHandle))
    using(var reader=new StreamReader(input,leaveOpen:true))
    {
        string expected=new('x',1023);await output.WriteAsync(Encoding.UTF8.GetBytes(expected+"\n"));
        using var deadline=new CancellationTokenSource(1000);
        Equal(expected,await new BoundedLineReader(reader,2048).Read(deadline.Token),"A full pipe block is delivered without waiting for another frame");
    }
    var shortRoot=Path.Combine(root,"restart-minute");
    using(var h=new History(shortRoot,epoch.AddSeconds(100)))
    {
        var c=new CodexReading(1,1,epoch.AddSeconds(100).ToUnixTimeSeconds(),20,10,2,0,0,false,"complete",[],0,[],[new(epoch.AddSeconds(100).ToUnixTimeSeconds(),100,true,false)]);
        h.Add(new(epoch.AddSeconds(100),c,HardwareReading.Empty,[]));h.Flush(epoch.AddSeconds(101),true);
    }
    using(var h=new History(shortRoot,epoch.AddSeconds(110)))
    {
        var c=new CodexReading(1,1,epoch.AddSeconds(110).ToUnixTimeSeconds(),0,null,0,0,0,false,"complete",[],0,[],[]);
        h.Add(new(epoch.AddSeconds(110),c,HardwareReading.Empty,[]));
        Equal(100L,h.View(600,epoch.AddSeconds(111),120).OutputTokens,"Restart preserves earlier output within the same minute");
    }
    using(var h=new History(Path.Combine(root,"receipt-rates"),epoch))
    {
        var c=new CodexReading(1,1,epoch.AddSeconds(2).ToUnixTimeSeconds(),15,5,3,7496/300d,7496,true,"partial",[],1,[],
            [new(epoch.ToUnixTimeSeconds(),0,true,true),new(epoch.AddSeconds(1).ToUnixTimeSeconds(),7496,true,true)]);
        h.Add(new(epoch.AddSeconds(2),c,HardwareReading.Empty,[]));
        var view=h.View(600,epoch.AddSeconds(3),600);
        Equal(7496L,view.OutputTokens,"Reported output is counted even with partial generation timing");
        Equal(7496d,view.Bins.Single(x=>x.OutputTokens==7496).ReceivedTps!.Value,"A one second bar represents received output");
        Equal(0d,view.Bins.Single(x=>x.Start==epoch.ToUnixTimeSeconds()).ReceivedTps!.Value,"Observed waiting is a receipt zero");
        Equal<double?>(null,view.Bins[^1].ReceivedTps,"Generation samples never invent missing receipt observations");
        Equal(15d,view.Bins[^1].TotalTps!.Value,"Generation history retains its separate basis");
        foreach(int range in History.Ranges)
        {
            var aggregated=h.View(range,epoch.AddSeconds(60),120);
            Equal(7496L,aggregated.OutputTokens,$"Receipt tokens are preserved in range {range}");
            double integrated=aggregated.Bins.Sum(x=>(x.ReceivedTps??0)*(x.End-x.Start));
            Equal(true,Math.Abs(integrated-7496)<1e-6,$"Receipt rates integrate to the same output in range {range}");
        }
        var correction=c with{Sequence=2,SampledAt=epoch.AddSeconds(4).ToUnixTimeSeconds(),ReceiptChanges=[new(epoch.AddSeconds(1).ToUnixTimeSeconds(),0,true,true)]};
        h.Add(new(epoch.AddSeconds(4),correction,HardwareReading.Empty,[]));
        Equal(0L,h.View(600,epoch.AddSeconds(5),600).OutputTokens,"Receipt authority correction updates both chart units");
        Equal(0L,h.BytesWritten,"Receipt chart queries do not add SSD writes");
    }
    HardwareReading? sensorSample=null;
    await using(var sensors=new WindowsSensors(value=>{sensorSample=value;return ValueTask.CompletedTask;}))
    {sensors.Start();await Task.Delay(3500);}
    Equal(true,sensorSample?.MemoryTotalBytes>0,"Windows memory API returns local RAM");
    Equal(true,sensorSample?.CpuPercent is >=0 and <=100,"Windows CPU delta is valid");
    if(sensorSample?.OnBattery==false)Equal<double?>(null,sensorSample.SystemWatts,"No AC meter poll when both popup and taskbar watts are off");
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{hardware_sample=sensorSample},Protocol.Json));
    Equal<double?>(null,sensorSample?.DiskBytesPerSecond,"Disk activity is only read for the open popup");
    Equal<double?>(null,sensorSample?.GpuPercent,"No GPU query when both popup and taskbar watts are off");
    Equal(false,sensorSample!.Details.Any(s=>s.Id.StartsWith("storage:")),"No capacity scan when collapsed");
    Console.WriteLine("OWY history regression checks passed");
}
finally {Directory.Delete(root,true);}
