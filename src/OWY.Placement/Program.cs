using System.Text.Json;
using System.Runtime.InteropServices;
using System.Diagnostics;
using OWY.Taskbar;

static class Program
{
    [STAThread] static void Main(string[] args)
    {
        string? Option(string name){int at=Array.IndexOf(args,name);return at>=0?args.ElementAtOrDefault(at+1):null;}
        var path=Option("--output")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"OWY","placement.json");
        int seconds=int.TryParse(Option("--seconds"),out int duration)?Math.Clamp(duration,3,600):20;
        bool blocked=args.Contains("--blocked-scan"),stress=args.Contains("--stress"),hidden=args.Contains("--hidden"),refresh=args.Contains("--refresh-check"),click=args.Contains("--click-check");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var release=new ManualResetEventSlim();
        using var scanning=new ManualResetEventSlim();
        TaskbarHost? host=null;System.Threading.Timer? timer=null;nint probe=0,ownerWindow=0;
        int heartbeats=0,refreshDetachments=0,hiddenRefreshSamples=0,reads=0,refreshRequests=0;bool attachedOnce=false;var clock=Stopwatch.StartNew();
        int clicks=0,hitPoints=0,ownedHitPoints=0;bool clickChecked=false;
        Native.WindowProc proc=(hwnd,message,wp,lp)=>
        {
            if(message==0x8004)
            {
                heartbeats++;
                if(stress)
                {
                    host!.SetVisible(heartbeats%32!=0);
                    host.Update(heartbeats%2==0?"↑900MB ↓12KB":"↑0B ↓12KB",(heartbeats%2==0?"1234":"0")+" t/s","39 W");
                }
                if(refresh && attachedOnce)
                {
                    var taskbar=Native.FindWindow("Shell_TrayWnd",null);
                    var strip=Native.FindWindowEx(taskbar,0,"OWY.OwnedStrip","OWY readings");
                    if(!Native.IsWindowVisible(strip))hiddenRefreshSamples++;
                    host!.Update("↑12KB ↓12KB",heartbeats%2==0?"24 t/s":"60 t/s","15 W");
                    if(heartbeats%4==0)
                    {
                        // WM_SETTINGCHANGE is a pointer-bearing system message
                        // and cannot be posted. Send only to our own window on
                        // this same UI thread; this never waits for Explorer.
                        Native.SendMessage(ownerWindow,0x1A,0,0);
                        refreshRequests++;
                    }
                }
                if(click && attachedOnce && !clickChecked)
                {
                    var bar=Native.FindWindow("Shell_TrayWnd",null);var target=Native.FindWindowEx(bar,0,"OWY.OwnedStrip","OWY readings");
                    Native.GetWindowRect(target,out var bounds);
                    for(int y=bounds.Top+1;y<bounds.Bottom-1;y+=2)for(int x=bounds.Left+1;x<bounds.Right-1;x+=2)
                    {hitPoints++;if(Native.WindowFromPoint(new(){X=x,Y=y})==target)ownedHitPoints++;}
                    if(hitPoints==0 || ownedHitPoints!=hitPoints)throw new InvalidOperationException("Every reading pixel must receive input");
                    if(Native.SendMessage(target,0x21,(nuint)bar,(nint)((0x201<<16)|1))!=3)throw new InvalidOperationException("The strip must not activate/eat the first click");
                    Native.SendMessage(target,0x201,1,(nint)((5<<16)|5));
                    if(clicks!=0 || Native.GetCapture()!=target)throw new InvalidOperationException("Mouse-down must capture without opening");
                    Native.SendMessage(target,0x202,0,(nint)((5<<16)|5));
                    if(clicks!=1 || Native.GetCapture()==target)throw new InvalidOperationException("One release must dispatch exactly one click");
                    Native.SendMessage(target,0x201,1,(nint)((5<<16)|5));Native.SendMessage(target,0x202,0,(nint)((5<<16)|5));
                    if(clicks!=2)throw new InvalidOperationException("Repeat click must dispatch once");
                    Native.SendMessage(target,0x201,1,(nint)((5<<16)|5));Native.SendMessage(target,0x202,0,(nint)((5<<16)|0xffff));
                    if(clicks!=2)throw new InvalidOperationException("Release outside must not dispatch a click");
                    Native.SendMessage(target,0x201,1,(nint)((5<<16)|5));Native.SendMessage(target,0x1F,0,0);Native.SendMessage(target,0x202,0,(nint)((5<<16)|5));
                    if(clicks!=2 || Native.GetCapture()==target)throw new InvalidOperationException("Cancelled click must release capture without opening");
                    clickChecked=true;
                }
                return 0;
            }
            return Native.DefWindowProc(hwnd,message,wp,lp);
        };
        try
        {
            host=blocked?new TaskbarHost(null,_=>{scanning.Set();release.Wait();return [];}):refresh?new TaskbarHost(null,request=>
            {
                var bounds=TaskbarGeometry.Read(request);
                if(Interlocked.Increment(ref reads)>1)Thread.Sleep(300); // Make background refreshes visibly overlap UI ticks.
                return bounds;
            }):new TaskbarHost();
            ownerWindow=Native.FindWindow("OWY.OwnedStrip","OWY");
            Native.GetWindowThreadProcessId(ownerWindow,out var ownerPid);
            if(ownerWindow==0 || ownerPid!=Environment.ProcessId)throw new InvalidOperationException("Refresh target must belong to this probe");
            host.PlacementChanged+=report=>{if(report.Attached)attachedOnce=true;else if(refresh && attachedOnce)refreshDetachments++;};
            host.Configure(!hidden,true,true);
            host.QuitRequested+=TaskbarHost.EndLoop;
            if(click)host.Clicked+=()=>clicks++;else host.Clicked+=TaskbarHost.EndLoop;
            var cls=new Native.WindowClass{Size=(uint)Marshal.SizeOf<Native.WindowClass>(),Proc=proc,Instance=Native.GetModuleHandle(null),Name="OWY.PlacementHeartbeat"};
            if(Native.RegisterClassEx(ref cls)==0)throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            probe=Native.CreateWindowEx(0,cls.Name,"OWY placement heartbeat",0x80000000,0,0,0,0,0,0,cls.Instance,0);
            if(probe==0)throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            timer=new System.Threading.Timer(_=>
            {
                if(clock.Elapsed.TotalSeconds>=seconds)host.RequestQuit();
                else Native.PostMessage(probe,0x8004,0,0);
            },null,250,250);
            TaskbarHost.RunLoop();timer.Dispose();timer=null;
            var report=host.Report;host.Dispose();release.Set();
            bool workerStopped=SpinWait.SpinUntil(()=>host.GeometryWorkerStopped,1000);
            File.WriteAllText(path,JsonSerializer.Serialize(new{report,seconds=clock.Elapsed.TotalSeconds,heartbeats,blocked_scan=blocked,
                scan_started=scanning.IsSet,hidden,stress,geometry_scans=host.GeometryScans,geometry_milliseconds=host.GeometryMilliseconds,
                layouts=host.LayoutCount,paints=host.PaintCount,worker_stopped=workerStopped,sampling_suspended=host.IsSamplingSuspended,
                refresh_check=refresh,refresh_requests=refreshRequests,attached_once=attachedOnce,refresh_detachments=refreshDetachments,hidden_refresh_samples=hiddenRefreshSamples,
                click_check=click,click_checked=clickChecked,clicks,hit_points=hitPoints,owned_hit_points=ownedHitPoints}));
            if(!workerStopped || heartbeats<seconds*2 || (blocked && (!scanning.IsSet || report.Attached)) || (hidden && host.GeometryScans!=0)
                || (refresh && (!attachedOnce || refreshDetachments>0 || hiddenRefreshSamples>0 || host.GeometryScans<3)) || (click && !clickChecked))
                throw new InvalidOperationException("Placement responsiveness/shutdown check failed; inspect its numeric result");
        }
        catch(Exception ex) { File.WriteAllText(path+".error.json",JsonSerializer.Serialize(new{Error=ex.GetType().Name,Detail=ex.Message,Stack=ex.StackTrace})); Environment.ExitCode=1; }
        finally{timer?.Dispose();host?.Dispose();release.Set();if(probe!=0)Native.DestroyWindow(probe);GC.KeepAlive(proc);}
    }
}
