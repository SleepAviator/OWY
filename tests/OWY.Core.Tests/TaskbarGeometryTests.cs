using System.Diagnostics;
using System.Runtime.InteropServices;
using OWY.Taskbar;

static class TaskbarGeometryTests
{
    static void Check(bool value,string message){if(!value)throw new InvalidOperationException(message);}
    static void Wait(Func<bool> done,string message){Check(SpinWait.SpinUntil(done,5000),message);}
    static GeometryRequest Request(long sequence,string key="current") => new(sequence,(nint)1,new Native.Rect{Right=1920,Bottom=48},key);

    public static void Run()
    {
        uint[] white=[0,0xffffff,0x808080];TextAlpha.Apply(white,0xffffff);
        Check(white.SequenceEqual(new uint[]{0x01000000,0xffffffff,0x80808080}),"Background remains hit-testable and white glyphs use premultiplied alpha");
        uint[] black=[0xffffff,0x808080];TextAlpha.Apply(black,0);
        Check(black.SequenceEqual(new uint[]{0xff000000,0x80000000}),"Light-theme black glyphs retain alpha");
        uint[] red=[0xffffff];TextAlpha.Apply(red,0xff);Check(red[0]==0xffff0000,"System COLORREF channels become correct DIB colours");
        using var entered=new ManualResetEventSlim();
        using var release=new ManualResetEventSlim();
        var queries=new List<long>();
        var caller=Environment.CurrentManagedThreadId;
        using(var worker=new TaskbarGeometry(()=>{},request=>
        {
            Check(Thread.CurrentThread.GetApartmentState()==ApartmentState.MTA,"UIA worker must use MTA");
            Check(Environment.CurrentManagedThreadId!=caller,"UIA must not execute on its caller thread");
            lock(queries)queries.Add(request.Sequence);
            if(request.Sequence==1){entered.Set();Check(release.Wait(5000),"Test scanner release");}
            return [new Native.Rect{Left=(int)request.Sequence,Right=(int)request.Sequence+10,Bottom=20}];
        }))
        {
            worker.Request(Request(1,"old Explorer"));Check(entered.Wait(5000),"First geometry scan started");
            var clock=Stopwatch.StartNew();
            for(int i=2;i<=200;i++)worker.Request(Request(i,"new Explorer"));
            Check(clock.ElapsedMilliseconds<500,"UI submissions remain responsive while the provider is blocked");
            release.Set();GeometryResult? result=null;
            Wait(()=>{result=worker.TakeResult()??result;return result?.Request.Sequence==200;},"Latest geometry completes");
            lock(queries)Check(queries.SequenceEqual(new long[]{1,200}),"Geometry queue coalesces to one latest request");
            Check(result!.Request.Key=="new Explorer" && result.Occupied[0].Left==200,"Results retain Explorer identity and numeric bounds");
            Check(worker.Scans==2 && worker.Milliseconds>=0,"Geometry costs remain observable");
            worker.Dispose();Wait(()=>worker.Exited,"Idle geometry worker terminates");
        }
        using(var worker=new TaskbarGeometry(()=>{},_=>throw new COMException("Unavailable provider")))
        {
            worker.Request(Request(1));GeometryResult? result=null;
            Wait(()=>{result=worker.TakeResult();return result is not null;},"Provider failure is returned");
            Check(result!.Issue?.Contains("COMException")==true && result.Occupied.Length==0,"Failures are explicit and never invent free taskbar space");
            worker.Dispose();Wait(()=>worker.Exited,"Failed geometry worker terminates");
        }
        entered.Reset();release.Reset();int callbacks=0;
        using(var worker=new TaskbarGeometry(()=>Interlocked.Increment(ref callbacks),_=>
        {
            entered.Set();Check(release.Wait(5000),"Blocked shutdown scanner release");return [];
        }))
        {
            worker.Request(Request(1));Check(entered.Wait(5000),"Blocked shutdown scan starts");
            worker.Request(Request(2));var clock=Stopwatch.StartNew();worker.Dispose();
            Check(clock.ElapsedMilliseconds<500,"Shutdown must not join a blocked provider RPC");
            release.Set();Wait(()=>worker.Exited,"Blocked worker exits after RPC returns");
            Check(callbacks==0 && worker.Scans==1 && worker.TakeResult() is null,"Shutdown discards queued work and late callbacks");
        }
        Console.WriteLine("Taskbar geometry regressions passed: MTA isolation, bounded coalescing, identity, explicit failure, blocked shutdown");
    }
}
