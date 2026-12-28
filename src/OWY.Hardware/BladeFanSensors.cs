using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using OWY.Core;

namespace OWY.Hardware;

// Independent getter-only implementation of the Blade HID wire protocol.
// 0x0d88 returns actual RPM; 0x0d81 is a setpoint and is never used as RPM.
public sealed class BladeFanSensors : IDisposable
{
    SafeFileHandle? handle;long retryAt,nextRange;
    int? maximumRpm;
    string? rangeIssue;
    public DeviceReading Latest {get;private set;}=DeviceReading.Empty;
    public long Exchanges {get;private set;}
    public bool Connected=>handle is {IsClosed:false,IsInvalid:false};
    public DeviceReading Sample(Func<bool> permitted)
    {
        if(!permitted()){Clear();return Latest;}
        if(Environment.TickCount64<retryAt)return Latest;
        try
        {
            handle??=Connect();
            // Both zones share the current profile's firmware range. This is
            // independent of the measured speeds and can fail separately.
            if(Environment.TickCount64>=nextRange)
            {
                try
                {
                    var info=Query(RangeRequest(),permitted);
                    if(info is null){Clear();return Latest;}
                    maximumRpm=ParseMaximum(info);
                    rangeIssue=null;
                }
                catch(Exception ex) when(ex is Win32Exception or InvalidDataException)
                {
                    maximumRpm=null;
                    rangeIssue="Fan maximum unavailable: "+ex.Message;
                }
                nextRange=Environment.TickCount64+60000;
            }
            var sensors=new List<SensorValue>(2);
            for(byte zone=1;zone<=2;zone++)
            {
                var response=Query(Request(zone),permitted);
                if(response is null){Clear();return Latest;}
                double rpm=Parse(response,zone);
                sensors.Add(new("blade:fan:"+zone,"Chassis fan "+zone,rpm,"rpm",DateTimeOffset.UtcNow,"fresh","Blade HID actual-RPM getter")
                    {Maximum=maximumRpm});
            }
            if(!permitted()){Clear();return Latest;}
            return Latest=new(sensors.ToArray(),rangeIssue);
        }
        catch(Exception ex) when(ex is Win32Exception or InvalidDataException)
        {
            Clear();retryAt=Environment.TickCount64+60000;
            return Latest=new([],"Chassis fans unavailable: "+ex.Message);
        }
    }
    byte[]? Query(byte[] request,Func<bool> permitted)
    {
        if(!permitted())return null;
        if(!HidD_SetFeature(handle!,request,request.Length))throw new Win32Exception(Marshal.GetLastWin32Error());
        // The controller needs time to refresh the response. Wait off the UI thread.
        Thread.Sleep(100);
        if(!permitted())return null;
        byte[] response=new byte[91];
        if(!HidD_GetFeature(handle!,response,response.Length))throw new Win32Exception(Marshal.GetLastWin32Error());
        Exchanges++;
        return response;
    }
    SafeFileHandle Connect()
    {
        HidD_GetHidGuid(out var guid);string? candidate=null;var lengths=new List<int>();
        foreach(string path in DeviceIo.Paths(guid))
        {
            // Blade 14 (2025) tested physical control interface; never a virtual keyboard
            // or arbitrary unknown model/firmware.
            if(!path.StartsWith(@"\\?\hid#vid_1532&pid_02c5&",StringComparison.OrdinalIgnoreCase))continue;
            using var probe=DeviceIo.Open(path,0);
            var attributes=new Attributes{Size=Marshal.SizeOf<Attributes>()};
            if(!HidD_GetAttributes(probe,ref attributes))throw new Win32Exception(Marshal.GetLastWin32Error());
            if(attributes.Vendor!=0x1532 || attributes.Product!=0x02c5)continue;
            if(!HidD_GetPreparsedData(probe,out nint prepared))throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                byte[] caps=new byte[64];
                if(HidP_GetCaps(prepared,caps)!=0x110000)throw new InvalidDataException("Invalid Blade HID capabilities");
                lengths.Add(BitConverter.ToUInt16(caps,8));
                if(BitConverter.ToUInt16(caps,8)!=91)continue;
                if(candidate is not null)throw new InvalidDataException("Ambiguous Blade control interfaces");
                candidate=path;
            }
            finally{HidD_FreePreparsedData(prepared);}
        }
        return DeviceIo.Open(candidate??throw new InvalidDataException("Tested Blade control interface not found (feature lengths: "+string.Join(",",lengths)+")"),0);
    }
    public static byte[] Request(byte zone)
    {
        if(zone is not (1 or 2))throw new ArgumentOutOfRangeException(nameof(zone));
        return Getter(0x88,3,zone);
    }
    internal static byte[] RangeRequest()=>Getter(0x83,12,0);
    static byte[] Getter(byte command,byte length,byte zone)
    {
        byte[] result=new byte[91];result[2]=0x1f;result[6]=length;result[7]=0x0d;result[8]=command;result[10]=zone;
        for(int i=3;i<89;i++)result[89]^=result[i];return result;
    }
    static void Validate(byte[] reply,byte command)
    {
        // The PI4110 range reply repeats its 12-byte length in the packet
        // field. Actual speed replies must still carry a zero there.
        if(reply.Length!=91 || reply[0]!=0 || reply[1]!=2 || reply[2]!=0x1f || reply[3]!=0
            || (reply[4]!=0 && !(command==0x83 && reply[4]==12))
            || reply[5]!=0 || reply[6] is <3 or >80 || reply[7]!=0x0d || reply[8]!=command || reply[9]!=0)
            throw new InvalidDataException("Blade fan reply does not match the requested getter");
        byte checksum=0;for(int i=3;i<89;i++)checksum^=reply[i];
        if(checksum!=reply[89])throw new InvalidDataException("Invalid Blade fan checksum");
    }
    internal static int ParseMaximum(byte[] reply)
    {
        Validate(reply,0x83);
        int minimum=reply[15],normal=reply[17],maximum=reply[19];
        if(reply[6]!=12 || minimum==0 || minimum>=maximum || normal<minimum || normal>maximum || maximum>120)
            throw new InvalidDataException("Invalid Blade fan range");
        return maximum*100;
    }
    public static double Parse(byte[] reply,byte zone)
    {
        Validate(reply,0x88);
        if(zone is not (1 or 2) || reply[10]!=zone)throw new InvalidDataException("Unexpected Blade fan zone");
        int rpm=reply[11]*100;
        if(rpm>12000)throw new InvalidDataException("Invalid Blade fan RPM");
        return rpm;
    }
    public void Clear(){handle?.Dispose();handle=null;maximumRpm=null;rangeIssue=null;nextRange=0;Latest=DeviceReading.Empty;}
    public void Dispose()=>Clear();
    [StructLayout(LayoutKind.Sequential)]struct Attributes{public int Size;public ushort Vendor,Product,Version;}
    [DllImport("hid.dll")]static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll",SetLastError=true)]static extern bool HidD_GetAttributes(SafeFileHandle handle,ref Attributes attributes);
    [DllImport("hid.dll",SetLastError=true)]static extern bool HidD_GetPreparsedData(SafeFileHandle handle,out nint data);
    [DllImport("hid.dll")]static extern bool HidD_FreePreparsedData(nint data);
    [DllImport("hid.dll")]static extern int HidP_GetCaps(nint data,byte[] caps);
    [DllImport("hid.dll",SetLastError=true)]static extern bool HidD_SetFeature(SafeFileHandle handle,byte[] report,int length);
    [DllImport("hid.dll",SetLastError=true)]static extern bool HidD_GetFeature(SafeFileHandle handle,byte[] report,int length);
}
