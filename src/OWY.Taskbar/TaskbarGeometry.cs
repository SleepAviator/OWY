using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace OWY.Taskbar;

internal sealed record GeometryRequest(long Sequence, nint Taskbar, Native.Rect Bounds, string Key);
internal sealed record GeometryResult(GeometryRequest Request, Native.Rect[] Occupied, string? Issue);

// UIA can call back into our own child window while traversing Explorer. Keep
// every automation object on this windowless MTA; only numeric bounds leave it.
// One running request and one replaceable pending request bound the work even
// if Explorer's provider stops responding. The UI never waits for this thread.
internal sealed class TaskbarGeometry : IDisposable
{
    readonly object gate = new();
    readonly Thread thread;
    readonly Func<GeometryRequest, Native.Rect[]> read;
    readonly Action completed;
    GeometryRequest? pending;
    GeometryResult? result;
    bool disposed;
    long scans;
    double milliseconds;
    public long Scans { get { lock (gate) return scans; } }
    public double Milliseconds { get { lock (gate) return milliseconds; } }
    internal bool Exited => !thread.IsAlive;

    public TaskbarGeometry(Action completed, Func<GeometryRequest, Native.Rect[]>? read = null)
    {
        this.completed = completed;
        this.read = read ?? Read;
        thread = new Thread(Run) { IsBackground = true, Name = "OWY taskbar geometry" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    public void Request(GeometryRequest request)
    {
        lock (gate)
        {
            if (disposed) return;
            pending = request;
            Monitor.Pulse(gate);
        }
    }

    public GeometryResult? TakeResult()
    {
        lock (gate) { var value = result; result = null; return value; }
    }

    void Run()
    {
        while (true)
        {
            GeometryRequest request;
            lock (gate)
            {
                while (!disposed && pending is null) Monitor.Wait(gate);
                if (disposed) return;
                request = pending!; pending = null; scans++;
            }
            var clock = Stopwatch.StartNew();
            GeometryResult value;
            try { value = new(request, read(request), null); }
            catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException)
            { value = new(request, [], "Cannot verify free taskbar space (" + ex.GetType().Name + ")"); }
            lock (gate)
            {
                milliseconds += clock.Elapsed.TotalMilliseconds;
                if (disposed) return;
                result = value;
            }
            completed(); // PostMessage only: never synchronously dispatch to the UI.
        }
    }

    internal static Native.Rect[] Read(GeometryRequest request)
    {
        var root = AutomationElement.FromHandle(request.Taskbar);
        var cache = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.None };
        cache.Add(AutomationElement.BoundingRectangleProperty);
        // Filter our own process before fetching bounds; cached properties avoid
        // a separate cross-process call for each button's Current properties.
        var condition = new AndCondition(
            new NotCondition(new PropertyCondition(AutomationElement.ProcessIdProperty, Environment.ProcessId)),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
            new OrCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem)));
        using (cache.Activate())
        {
            return root.FindAll(TreeScope.Descendants, condition).Cast<AutomationElement>()
                .Select(e => e.Cached.BoundingRectangle)
                .Where(r => !r.IsEmpty && double.IsFinite(r.Left) && double.IsFinite(r.Top) && double.IsFinite(r.Right) && double.IsFinite(r.Bottom))
                .Select(r => new Native.Rect { Left = (int)r.Left, Top = (int)r.Top, Right = (int)r.Right, Bottom = (int)r.Bottom })
                .Where(r => r.Width > 0 && r.Height > 0 && r.Width < request.Bounds.Width / 2 && r.Intersects(request.Bounds)).ToArray();
        }
    }

    public void Dispose()
    {
        // A provider RPC cannot be safely aborted. Do not join it on a window
        // thread: discard pending/results and let the background thread exit
        // when the RPC returns (or with the app). No replacement worker is made.
        lock (gate) { disposed = true; pending = null; result = null; Monitor.Pulse(gate); }
    }
}
