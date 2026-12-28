using OWY.Core;

namespace OWY.App;

// Deterministic numeric examples only. No device, telemetry, settings or session-log access.
internal static class PreviewData
{
    static long Output(long second)=>8+(long)Math.Round(30*(1+Math.Sin(second/19.0))/2)+(second%47==0?35:0);
    public static CodexReading Codex(DateTimeOffset now)
    {
        long end=now.ToUnixTimeSeconds();
        var receipts=Enumerable.Range(1,600).Select(i=>
        {
            long second=end-i, output=Output(second), codex=output*2/3;
            return new ReceiptChange(second,output,true,false)
                {CodexTokens=codex,CcSwitchTokens=output-codex,ObservedGroups=3};
        }).ToArray();
        long tokens=receipts.Take(300).Sum(r=>r.OutputTokens);
        long native=receipts.Take(300).Sum(r=>r.CodexTokens!.Value);
        return new(1,1,end,48,16,3,tokens/300.0,tokens,false,"complete",[],0,
            [new(20,"Example provider","Example model"),new(16,"Example provider","Example model"),new(12,"Example provider","Example model"){Workload="cc_switch"}],
            receipts)
        {
            Groups=new()
            {
                ["codex"]=new(36,18,2,native/300d,native,false,"complete",0),
                ["cc_switch"]=new(12,12,1,(tokens-native)/300d,tokens-native,false,"complete",0)
            }
        };
    }
    public static HardwareReading Hardware(DateTimeOffset now)
    {
        SensorValue Sensor(string id,string name,double value,string unit)=>new(id,name,value,unit,now,"fresh","fictional preview");
        return new(now,5.4,42,14_431_091_712,34_359_738_368,14_000,3_200_000,12_300,3.2,78,false,false,null,"unavailable",
            [Sensor("amd:cpu:temperature","CPU temperature",52,"°C"),Sensor("apu_power","APU package power",11,"W"),
             Sensor("igpu_clock","iGPU clock",800,"MHz"),Sensor("gpu_temp","NVIDIA temperature",45,"°C"),
             Sensor("gpu_power","NVIDIA board power",15,"W"),Sensor("gpu_memory_temp","GPU memory temperature",55,"°C"),
             Sensor("blade:fan:1","Chassis fan 1",2400,"rpm") with {Maximum=5700},
             Sensor("blade:fan:2","Chassis fan 2",2200,"rpm") with {Maximum=5700},
             Sensor("nvme_temp","NVMe temperature",38,"°C"),Sensor("battery_voltage","Battery voltage",16.7,"V"),
             Sensor("battery_cycles","Battery cycles",18,"cycles"),Sensor("npu_clock","NPU clock",800,"MHz")],[])
            {ComponentWatts=26,ComponentPowerBasis="APU+dGPU",ActiveGpu="NVIDIA GeForce RTX 5070 Laptop",ActiveGpuKind="discrete",ActiveGpuWatts=15};
    }
}
