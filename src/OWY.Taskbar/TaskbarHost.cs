using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace OWY.Taskbar;

public sealed record PlacementReport(bool Attached, string Diagnostic, string Taskbar, string Tray, string Strip, uint Dpi, int ItemCount, string[] Buttons);

// Owns only OWY windows. Explorer is observed, never resized, patched or injected.
public sealed class TaskbarHost : IDisposable
{
    readonly Native.WindowProc proc;
    readonly Native.WinEventProc events;
    readonly TaskbarGeometry geometry;
    readonly uint taskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");
    nint owner, strip, parent, font, hook, ownIcon;
    nint paintDC,paintBitmap,paintOriginalBitmap;
    nint paintPixels;
    int paintWidth,paintHeight;
    bool buttonPressed;
    Native.NotifyIcon icon;
    Native.Rect stripRect;
    string[] rows = ["↑— ↓—", "— t/s  — W"];
    string networkPair="↑— ↓—",narrowPair="↑— ↓—",codex="— t/s",watts="— W";
    bool showNetwork=true,showWatts=true,geometryDirty=true;
    Native.Rect[] occupied=[];
    string[] buttonBounds=[];
    uint? textColour;
    string geometryKey="";
    string requestedKey="",geometryIssue="";
    long geometrySequence,geometryRequestedAt;
    bool geometryPending;
    uint fontDpi;
    long nextGeometry;
    volatile bool disposed;
    bool enabled,locked,sleeping;
    long nextLayout;
    PlacementReport report = new(false,"Starting", "", "", "",96,0,[]);
    public PlacementReport Report => report;
    public string[] RenderedRows=>report.Attached?rows.ToArray():[];
    public event Action<PlacementReport>? PlacementChanged;
    public event Action? Clicked;
    public event Action? QuitRequested;
    public event Action<bool>? SamplingSuspended;
    public bool IsSamplingSuspended=>locked||sleeping;
    public string? SessionStateIssue {get;private set;}
    public long PaintCount {get;private set;}
    public long LayoutCount {get;private set;}
    public long GeometryScans => geometry.Scans;
    public double GeometryMilliseconds => geometry.Milliseconds;
    public bool GeometryWorkerStopped => geometry.Exited;
    public TaskbarHost(string? iconPath=null) : this(iconPath,TaskbarGeometry.Read) { }
    internal TaskbarHost(string? iconPath,Func<GeometryRequest,Native.Rect[]> readGeometry)
    {
        proc = Handle;
        events = (_, _, hwnd, _, _, _, _) =>
        {
            // Explorer also hosts desktop and folder windows. Their movement
            // cannot change this taskbar's available space.
            if(parent!=0 && (hwnd==parent || Native.IsChild(parent,hwnd)))
            {geometryDirty=true;Native.PostMessage(owner,0x8002,0,0);}
        };
        var cls=new Native.WindowClass { Size=(uint)Marshal.SizeOf<Native.WindowClass>(),Proc=proc,Instance=Native.GetModuleHandle(null),Name="OWY.OwnedStrip",Cursor=Native.LoadCursor(0,32512) };
        if(Native.RegisterClassEx(ref cls)==0) throw new Win32Exception(Marshal.GetLastWin32Error(),"Register OWY window class failed");
        owner=Native.CreateWindowEx(0x80,cls.Name,"OWY",0x80000000,0,0,0,0,0,0,cls.Instance,0);
        if(owner==0) throw new Win32Exception(Marshal.GetLastWin32Error(),"Create OWY owner window failed");
        geometry=new(()=>{if(!disposed)Native.PostMessage(owner,0x8003,0,0);},readGeometry);
        if(iconPath is not null){ownIcon=Native.LoadImage(0,iconPath,1,32,32,0x10);if(ownIcon==0)throw new Win32Exception(Marshal.GetLastWin32Error(),"Load OWY owl icon failed");}
        icon=new Native.NotifyIcon { Size=(uint)Marshal.SizeOf<Native.NotifyIcon>(),Hwnd=owner,Id=1,Flags=7,Callback=0x8001,Icon=ownIcon!=0?ownIcon:Native.LoadIcon(0,32516),Tip="OWY · Owl’s Watching You",Info="",Title="" };
        AddTray();
        if(Native.WTSRegisterSessionNotification(owner,0))ReadSessionState();
        else {locked=true;SessionStateIssue="Windows session notifications unavailable (error "+Marshal.GetLastWin32Error()+")";}
        Native.SetTimer(owner,1,IsSamplingSuspended?30000u:2000u,0);
        // Configure applies the saved visibility before any Explorer scan or
        // cross-process parenting. Hidden startup owns only a tray window.
    }
    void ReadSessionState()
    {
        // Registration does not replay a lock that happened before startup.
        // WTSINFOEX on Windows 11 has Level at 0 and its aligned Level1
        // prefix at 8: SessionId, ConnectState, SessionFlags.
        if(Native.WTSQuerySessionInformation(0,uint.MaxValue,25,out var state,out uint bytes))
        {
            try
            {
                if(bytes>=20 && Marshal.ReadInt32(state)==1)
                {locked=Marshal.ReadInt32(state,12)!=0 || Marshal.ReadInt32(state,16)!=1;SessionStateIssue=null;}
                else {locked=true;SessionStateIssue="Windows session state is unavailable";}
            }
            finally {Native.WTSFreeMemory(state);}
        }
        else {locked=true;SessionStateIssue="Windows session state unavailable (error "+Marshal.GetLastWin32Error()+")";}
    }
    public void SetVisible(bool value) { enabled=value; Place(); }
    public void Update(string networkPair,string codex,string watts,string? narrowNetwork=null)
    {
        if(this.networkPair==networkPair && this.codex==codex && this.watts==watts)return;
        this.networkPair=networkPair;narrowPair=narrowNetwork??networkPair;this.codex=codex;this.watts=watts;
        // Values can become wider without a scale change; placement re-measures them.
        if(!IsSamplingSuspended)Native.PostMessage(owner,0x8002,0,0);
    }
    public void Configure(bool visible,bool network,bool power){enabled=visible;showNetwork=network;showWatts=power;Place();}
    internal static string[] Rows(string network,string rate,string power,bool compact)
    {
        string bottom=power.Length==0?rate:rate+"  "+power;
        if(compact)bottom=bottom.Replace(" t/s","t/s").Replace(" W","W");
        return network.Length==0?[bottom,""]:[network,bottom];
    }
    internal static int FitRows(string network,string narrowNetwork,string rate,string power,Func<string[],bool> fits)
    {
        if(fits(Rows(network,rate,power,false)) || fits(Rows(narrowNetwork,rate,power,true)))
            return network.Length>0?2:power.Length>0?1:0;

        // Once the network row no longer fits, use both lines before dropping watts.
        if(power.Length>0 && fits([rate,power]))return 1;
        string shortRate=rate.Replace(" t/s","t/s");
        if(power.Length>0 && fits([shortRate,power.Replace(" W","W")]))return 1;
        return fits([shortRate,""])?0:-1;
    }
    void AddTray() { if(!Native.Shell_NotifyIcon(0,ref icon)) SetReport(new(false,"Notification tray registration failed", "", "", "",96,0,[])); }
    void SetReport(PlacementReport next) { if(report.Attached==next.Attached && report.Diagnostic==next.Diagnostic && report.Taskbar==next.Taskbar && report.Tray==next.Tray && report.Strip==next.Strip && report.Dpi==next.Dpi && report.ItemCount==next.ItemCount && report.Buttons.SequenceEqual(next.Buttons))return;bool diagnosticChanged=report.Diagnostic!=next.Diagnostic;report=next;if(diagnosticChanged){icon.Tip=("OWY · "+next.Diagnostic)[..Math.Min(127,("OWY · "+next.Diagnostic).Length)];Native.Shell_NotifyIcon(1,ref icon);}PlacementChanged?.Invoke(next); }
    public void Place()
    {
        if(disposed) return;
        if(IsSamplingSuspended){SetReport(report with{Diagnostic="Taskbar updates paused while locked or asleep"});return;}
        LayoutCount++;
        var taskbar=Native.FindWindow("Shell_TrayWnd",null);
        if(!enabled) { Hide("Taskbar readings hidden");geometryDirty=true;return; }
        if(taskbar==0 || !Native.GetWindowRect(taskbar,out var bar)) { Hide("Waiting for Explorer taskbar"); return; }
        var tray=Native.FindWindowEx(taskbar,0,"TrayNotifyWnd",null);
        if(tray==0 || !Native.GetWindowRect(tray,out var trayRect) || trayRect.Width<=0) { Hide("Unsupported taskbar: tray bounds unavailable"); return; }
        if(bar.Width<bar.Height || trayRect.Left<=bar.Left || bar.Height>160) { Hide("Only a horizontal bottom taskbar is supported");return; }
        var dpi=Native.GetDpiForWindow(taskbar);
        double scale=dpi/96.0;
        string key=bar+"/"+trayRect+"/"+taskbar;
        var result=geometry.TakeResult();
        if(result is not null && result.Request.Sequence==geometrySequence && result.Request.Key==key)
        {
            geometryPending=false;occupied=result.Occupied;geometryKey=key;
            buttonBounds=Array.ConvertAll(occupied,r=>r.ToString());
            geometryIssue=result.Issue??(occupied.Length==0?"Taskbar buttons unavailable; readings remain in the tray":"");
            nextGeometry=Environment.TickCount64+(geometryIssue.Length>0?5000:30_000);
        }
        if((geometryDirty || key!=geometryKey || Environment.TickCount64>=nextGeometry) && (!geometryPending || key!=requestedKey))
        {
            geometryPending=true;geometryDirty=false;requestedKey=key;geometryRequestedAt=Environment.TickCount64;
            geometry.Request(new(++geometrySequence,taskbar,bar,key));
        }
        bool verified=geometryKey==key && geometryIssue.Length==0 && occupied.Length>0;
        if(geometryPending && (!verified || Environment.TickCount64-geometryRequestedAt>=2000))
        {
            Hide(Environment.TickCount64-geometryRequestedAt>=2000?"Taskbar scan is slow; readings remain in the tray":"Checking free taskbar space");return;
        }
        // A routine refresh must not hide/recreate an already verified strip.
        // Keep rendering from those bounds while the same taskbar/tray awaits
        // fresh data. Changed geometry, failures or a stalled query still hide.
        if(geometryKey!=key || geometryIssue.Length>0){Hide(geometryIssue.Length>0?geometryIssue:"Waiting for taskbar bounds");return;}
        var context=Native.GetWindowDpiAwarenessContext(taskbar);
        if(parent!=taskbar || !Native.IsWindow(strip))
        {
            if(strip!=0 && Native.IsWindow(strip)) Native.DestroyWindow(strip);
            var old=Native.SetThreadDpiAwarenessContext(context);
            try
            {
                // A hidden top-level window avoids inheriting our PMv2 owner's
                // different DPI context during creation. Convert it to a child
                // before parenting, following SetParent's style requirements.
                strip=Native.CreateWindowEx(0x80000|0x80,"OWY.OwnedStrip","OWY readings",0x80000000,0,0,1,1,0,0,Native.GetModuleHandle(null),0);
                if(strip==0) throw new Win32Exception(Marshal.GetLastWin32Error(),"Create OWY taskbar child failed");
                if(!Native.AreDpiAwarenessContextsEqual(context,Native.GetWindowDpiAwarenessContext(strip))) { Hide("DPI contexts differ; safe parenting refused"); return; }
                Native.SetWindowLongPtr(strip,-16,0x40000000);
                Native.SetLastError(0); Native.SetParent(strip,taskbar);
                if(Native.GetParent(strip)!=taskbar) { Hide("Taskbar parenting failed: "+Marshal.GetLastWin32Error());return; }
                parent=taskbar;
                if(hook!=0) Native.UnhookWinEvent(hook);
                Native.GetWindowThreadProcessId(taskbar,out var pid);
                hook=Native.SetWinEventHook(0x800B,0x800B,0,events,pid,0,0);
            }
            finally { Native.SetThreadDpiAwarenessContext(old); }
        }
        if(fontDpi!=dpi){if(font!=0)Native.DeleteObject(font);font=Native.CreateFont(-(int)Math.Round(12*scale),0,0,0,400,0,0,0,1,0,0,4,0,"Segoe UI");fontDpi=dpi;}
        int pad=Math.Max(2,(int)Math.Round(3*scale));
        var dc=Native.GetDC(strip);
        if(dc==0){Hide("Taskbar text measurement unavailable");return;}
        var prev=Native.SelectObject(dc,font);
        Native.Rect candidate=default;
        string[] nextRows=[];
        bool Fits(string[] text)
        {
            int width=0;
            foreach(var row in text)
            {
                if(row.Length==0)continue;
                var r=new Native.Rect();
                Native.DrawText(dc,row,row.Length,ref r,0x400|0x20|0x800);
                if(r.Width<=0)return false;
                width=Math.Max(width,r.Width+pad*2);
            }
            candidate=new Native.Rect { Left=trayRect.Left-width-pad,Top=bar.Top+1,Right=trayRect.Left-pad,Bottom=bar.Bottom-1 };
            if(candidate.Left<=bar.Left+pad || occupied.Any(r=>r.Intersects(candidate)))return false;
            nextRows=text;
            return true;
        }
        int count;
        try
        {
            count=FitRows(showNetwork?networkPair:"",showNetwork?narrowPair:"",codex,showWatts?watts:"",Fits);
        }
        finally{Native.SelectObject(dc,prev);Native.ReleaseDC(strip,dc);}
        if(count<0) { Hide("Taskbar crowded; readings available from tray");return; }
        bool boundsChanged=!stripRect.Equals(candidate)||!Native.IsWindowVisible(strip);
        bool changed=!rows.SequenceEqual(nextRows)||boundsChanged;
        rows=nextRows;stripRect=candidate;
        var pt=new Native.Point{X=candidate.Left,Y=candidate.Top};Native.ScreenToClient(taskbar,ref pt);
        if(boundsChanged && !Native.SetWindowPos(strip,0,pt.X,pt.Y,candidate.Width,candidate.Height,0x10|0x40)) { Hide("Cannot position taskbar window");return; }
        SetReport(new(true,"Attached beside system tray",bar.ToString(),trayRect.ToString(),candidate.ToString(),dpi,count,buttonBounds));
        if(changed)Render(strip);
    }
    void Hide(string message) { if(strip!=0) Native.ShowWindow(strip,0);SetReport(report with{Attached=false,Diagnostic=message}); }
    void SamplingChanged()
    {
        Native.SetTimer(owner,1,IsSamplingSuspended?30000u:2000u,0);
        SamplingSuspended?.Invoke(IsSamplingSuspended);
        if(!IsSamplingSuspended){geometryDirty=true;nextLayout=0;Place();}
    }
    void Paint(nint hwnd)
    {
        Native.BeginPaint(hwnd,out var paint);
        try{Render(hwnd);}
        finally{Native.EndPaint(hwnd,ref paint);}
    }
    static uint TaskbarTextColour()
    {
        var contrast=new Native.HighContrast{Size=(uint)Marshal.SizeOf<Native.HighContrast>()};
        Native.SystemParametersInfo(0x42,contrast.Size,ref contrast,0);
        if((contrast.Flags&1)!=0)return Native.GetSysColor(18);
        bool light=(int?)Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","SystemUsesLightTheme",0)==1;
        return light?0u:0xffffffu;
    }
    unsafe void Render(nint hwnd)
    {
            PaintCount++;
            Native.GetClientRect(hwnd,out var rect);
            if(rect.Width<=0 || rect.Height<=0)return;
            if(paintDC==0 || paintWidth!=rect.Width || paintHeight!=rect.Height)
            {
                ReleasePaintBuffer();paintDC=Native.CreateCompatibleDC(0);
                var info=new Native.BitmapInfo{Header=new(){Size=(uint)Marshal.SizeOf<Native.BitmapHeader>(),Width=rect.Width,Height=-rect.Height,Planes=1,BitCount=32}};
                paintBitmap=Native.CreateDIBSection(paintDC,ref info,0,out paintPixels,0,0);
                if(paintDC==0 || paintBitmap==0){ReleasePaintBuffer();Hide("Cannot create taskbar drawing buffer");return;}
                paintOriginalBitmap=Native.SelectObject(paintDC,paintBitmap);paintWidth=rect.Width;paintHeight=rect.Height;
            }
            // Render antialiased white coverage on black, then apply the system
            // text colour and premultiplied alpha to one reusable 32-bit frame.
            var brush=Native.CreateSolidBrush(0);Native.FillRect(paintDC,ref rect,brush);Native.DeleteObject(brush);
            var old=Native.SelectObject(paintDC,font);
            uint colour;
            try
            {
                Native.SetBkMode(paintDC,1);
                colour=textColour??=TaskbarTextColour();
                Native.SetTextColor(paintDC,0xffffff);
                int lines=string.IsNullOrEmpty(rows[1])?1:2,line=(int)Math.Round(14*report.Dpi/96.0),top=(rect.Height-line*lines)/2;
                for(int i=0;i<lines;i++) { var r=new Native.Rect{Left=3,Top=top+i*line,Right=rect.Right-3,Bottom=top+(i+1)*line}; Native.DrawText(paintDC,rows[i],rows[i].Length,ref r,0x20|0x4|0x800|0x1); }
            }
            finally{Native.SelectObject(paintDC,old);}
            if(!Native.GdiFlush()){Hide("Cannot finish taskbar drawing");return;}
            TextAlpha.Apply(new Span<uint>((void*)paintPixels,checked(paintWidth*paintHeight)),colour);
            var size=new Native.Size{Width=paintWidth,Height=paintHeight};var origin=new Native.Point();
            var blend=new Native.Blend{SourceConstantAlpha=255,AlphaFormat=1};
            if(!Native.UpdateLayeredWindow(hwnd,0,0,ref size,paintDC,ref origin,0,ref blend,2))Hide("Cannot draw taskbar readings");
    }
    void ReleasePaintBuffer()
    {
        if(paintDC!=0){if(paintOriginalBitmap!=0)Native.SelectObject(paintDC,paintOriginalBitmap);Native.DeleteDC(paintDC);}
        if(paintBitmap!=0)Native.DeleteObject(paintBitmap);
        paintDC=paintBitmap=paintOriginalBitmap=paintPixels=0;paintWidth=paintHeight=0;
    }
    nint Handle(nint hwnd,uint msg,nuint wp,nint lp)
    {
        if(msg==taskbarCreated && hwnd==owner) { parent=0;textColour=null;geometryDirty=true;AddTray();Place();return 0; }
        switch(msg)
        {
            case 0xF: if(hwnd==strip) { Paint(hwnd);return 0; }break;
            case 0x14: return 1;
            case 0x21: if(hwnd==strip)return 3;break; // MA_NOACTIVATE: deliver the click without focusing Explorer.
            case 0x201: if(hwnd==strip){buttonPressed=true;Native.SetCapture(strip);return 0;}break;
            case 0x202:
                if(hwnd==strip)
                {
                    bool pressed=buttonPressed;buttonPressed=false;
                    if(Native.GetCapture()==strip)Native.ReleaseCapture();
                    Native.GetClientRect(strip,out var client);
                    int x=(short)((long)lp&0xffff),y=(short)(((long)lp>>16)&0xffff);
                    if(pressed && x>=0 && y>=0 && x<client.Width && y<client.Height)Clicked?.Invoke();return 0;
                }break;
            case 0x1F: case 0x215: if(hwnd==strip){buttonPressed=false;if(Native.GetCapture()==strip)Native.ReleaseCapture();return 0;}break;
            case 0x8001: if((uint)lp==0x202 || (uint)lp==0x205) Clicked?.Invoke();return 0;
            case 0x8002: if(!IsSamplingSuspended && Environment.TickCount64>=nextLayout) { nextLayout=Environment.TickCount64+250;Place(); }return 0;
            case 0x8003: Place();return 0;
            case 0x113: if(hwnd==owner && wp==1 && !IsSamplingSuspended) Place();return 0;
            case 0x15: case 0x1A: case 0x7E: case 0x31A:
                textColour=null;geometryDirty=true;Place();if(strip!=0 && Native.IsWindow(strip))Render(strip);return 0;
            case 0x2B1:
                if(wp is 1 or 2 or 3 or 4 or 7 or 8){ReadSessionState();SamplingChanged();}return 0;
            case 0x218: if(wp is 4 or 6 or 7 or 18){sleeping=wp==4;if(!sleeping)ReadSessionState();SamplingChanged();}return 1;
            case 0x10: QuitRequested?.Invoke();return 0;
        }
        return Native.DefWindowProc(hwnd,msg,wp,lp);
    }
    public static void RunLoop() { while(Native.GetMessage(out var msg,0,0,0)>0) { Native.TranslateMessage(ref msg);Native.DispatchMessage(ref msg); } }
    public static void EndLoop() => Native.PostQuitMessage(0);
    public void RequestQuit() => Native.PostMessage(owner,0x10,0,0);
    public void Dispose()
    {
        if(disposed)return;disposed=true;geometry.Dispose();Native.KillTimer(owner,1);Native.WTSUnRegisterSessionNotification(owner);Native.Shell_NotifyIcon(2,ref icon);
        if(hook!=0)Native.UnhookWinEvent(hook);if(Native.IsWindow(strip))Native.DestroyWindow(strip);Native.DestroyWindow(owner);ReleasePaintBuffer();if(font!=0)Native.DeleteObject(font);if(ownIcon!=0)Native.DestroyIcon(ownIcon);
    }
}
