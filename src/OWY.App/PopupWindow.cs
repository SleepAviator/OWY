using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using OWY.Core;
using OWY.Taskbar;

namespace OWY.App;

public sealed class PopupWindow : Window
{
    readonly MonitorEngine engine;
    readonly string data;
    readonly Func<Task> quit;
    readonly Action<bool> configurePower,configureDetails,configureAuxiliary;
    readonly StackPanel root=new() { Spacing=8, Padding=new(14) };
    readonly TextBlock issue=new() { FontSize=12, TextWrapping=TextWrapping.Wrap, Visibility=Visibility.Collapsed };
    readonly TextBlock sessions=new() { FontSize=13, TextWrapping=TextWrapping.Wrap };
    readonly TextBlock placement=WorkloadPanel.Caption();
    readonly TextBlock power=new() { FontSize=14, FontWeight=FontWeights.SemiBold, TextWrapping=TextWrapping.Wrap };
    readonly TextBlock saver=WorkloadPanel.Caption();
    readonly WorkloadPanel combined;
    readonly WorkloadPanel codexPanel=new("Codex"),ccSwitchPanel=new("CC-Switch");
    readonly Flyout workloadsFlyout;
    readonly ComboBox range=new() { HorizontalAlignment=HorizontalAlignment.Right, MinWidth=126 };
    readonly StackPanel detailRows=new() { Spacing=7 };
    readonly List<(TextBlock Label,TextBlock Value)> sensors=[];
    readonly Dictionary<string,TextBlock> hardwareLabels=[];
    readonly Expander sensorDetails,sessionGroup;
    readonly nint hwnd;
    readonly bool isPreview;
    Settings settings;
    TaskbarHost? strip;
    bool visible,closing,queryPending,workloadsOpen,workloadsQueryPending;
    long nextChart,nextWorkloadChart;
    string? actionIssue;
    HardwareReading? displayedHardware;
    CodexReading? displayedTokens;
    bool displayedFresh;
    public bool IsVisible=>visible;
    public object Diagnostics=>new
    {
        visible,range_seconds=settings.RangeSeconds,total_text=combined.TotalText,average_text=combined.AverageText,
        pace_text=combined.PaceText,power_text=power.Text,gpu_text=hardwareLabels["GPU"].Text,theme=root.ActualTheme.ToString(),
        speed_chart_updates=combined.Chart.UpdateCount,hover_index=combined.Chart.HoverIndex,
        sensor_details_expanded=sensorDetails.IsExpanded,sensor_row_count=sensorDetails.IsExpanded?detailRows.Children.Count:0,
        workloads_open=workloadsOpen,workload_panels=2,codex_tps=engine.Latest.Codex.Groups.GetValueOrDefault("codex")?.TotalTps,
        cc_switch_tps=engine.Latest.Codex.Groups.GetValueOrDefault("cc_switch")?.TotalTps
    };
    static readonly string[] rangeNames=["10 Minutes","1 Hour","3 Hours","6 Hours","12 Hours","1 Day","3 Days","7 Days","14 Days","28 Days"];

    public PopupWindow(MonitorEngine engine,Settings settings,string data,Func<Task> quit,Action<bool> configurePower,Action<bool> configureDetails,Action<bool> configureAuxiliary,bool isPreview=false)
    {
        this.engine=engine;this.settings=settings;this.data=data;this.quit=quit;
        this.configurePower=configurePower;this.configureDetails=configureDetails;this.configureAuxiliary=configureAuxiliary;
        this.isPreview=isPreview;
        if(isPreview){root.RequestedTheme=ElementTheme.Light;root.Background=new SolidColorBrush(Windows.UI.Color.FromArgb(255,249,249,249));}
        Title="OWY · Owl’s Watching You";
        var scroll=new ScrollViewer { Content=root, VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
        scroll.Background=(Brush)Application.Current.Resources["ApplicationPageBackgroundThemeBrush"];
        Content=scroll;

        var close=new Button { Content=new FontIcon { Glyph="\uE8BB", FontSize=12 }, MinWidth=32, Padding=new(7) };
        AutomationProperties.SetName(close,"Close OWY popup");
        close.Click+=async(_,_)=>{if(isPreview)await quit();else Hide();};
        var name=new StackPanel { Orientation=Orientation.Horizontal, Spacing=12 };
        name.Children.Add(new TextBlock { Text="OWY", FontSize=19, FontWeight=FontWeights.SemiBold });
        saver.VerticalAlignment=VerticalAlignment.Center;
        name.Children.Add(saver);
        if(isPreview)name.Children.Add(WorkloadPanel.Caption("Preview · fictional readings"));
        root.Children.Add(Pair(name,close));

        AutomationProperties.SetName(range,"Output history range for all sources");
        foreach(var nameOfRange in rangeNames)range.Items.Add(nameOfRange);
        range.SelectedIndex=Array.IndexOf(History.Ranges,settings.RangeSeconds);
        range.SelectionChanged+=(_,_)=>
        {
            if(range.SelectedIndex<0 || range.SelectedIndex>=History.Ranges.Length || History.Ranges[range.SelectedIndex]==this.settings.RangeSeconds)return;
            this.settings=this.settings with{RangeSeconds=History.Ranges[range.SelectedIndex]};
            if(!isPreview)Save();
            nextChart=nextWorkloadChart=0;
            Refresh();
        };
        var sources=new Button { Content="By source", FontSize=12, Padding=new(9,3,9,3), VerticalAlignment=VerticalAlignment.Center };
        combined=new("Combined",range,sources);
        root.Children.Add(Card(combined));
        var workloadStack=new StackPanel { Spacing=20, Width=410 };
        workloadStack.Children.Add(codexPanel);
        workloadStack.Children.Add(ccSwitchPanel);
        workloadsFlyout=new Flyout
        {
            Content=new ScrollViewer { Content=workloadStack, MaxHeight=620, VerticalScrollBarVisibility=ScrollBarVisibility.Auto },
            Placement=FlyoutPlacementMode.Left, ShowMode=FlyoutShowMode.TransientWithDismissOnPointerMoveAway,
            AreOpenCloseAnimationsEnabled=false
        };
        workloadsFlyout.Opened+=(_,_)=>{workloadsOpen=true;nextWorkloadChart=0;displayedTokens=null;Refresh();};
        workloadsFlyout.Closed+=(_,_)=>workloadsOpen=false;
        void ShowSources(){if(visible && !workloadsOpen && !range.IsDropDownOpen)workloadsFlyout.ShowAt(combined);}
        sources.Click+=(_,_)=>ShowSources();
        combined.PointerEntered+=(_,_)=>ShowSources();
        range.DropDownOpened+=(_,_)=>workloadsFlyout.Hide();

        sessionGroup=new() { Header="Sessions", Content=sessions, HorizontalAlignment=HorizontalAlignment.Stretch, HorizontalContentAlignment=HorizontalAlignment.Stretch };
        sessionGroup.RegisterPropertyChangedCallback(Expander.IsExpandedProperty,(_,_)=>{if(sessionGroup.IsExpanded){displayedTokens=null;Refresh();}});
        root.Children.Add(sessionGroup);
        root.Children.Add(Card(HardwarePanel()));
        sensorDetails=new() { Header="Sensor details", Content=detailRows, HorizontalAlignment=HorizontalAlignment.Stretch, HorizontalContentAlignment=HorizontalAlignment.Stretch };
        sensorDetails.RegisterPropertyChangedCallback(Expander.IsExpandedProperty,(_,_)=>
        {
            configureAuxiliary(visible && sensorDetails.IsExpanded);
            if(sensorDetails.IsExpanded){displayedHardware=null;Refresh();}
        });
        root.Children.Add(sensorDetails);
        var options=SettingsPanel();
        if(isPreview && options is Control settingsControl)settingsControl.IsEnabled=false;
        root.Children.Add(options);
        root.Children.Add(issue);
        var stop=new Button { Content="Stop and quit", HorizontalAlignment=HorizontalAlignment.Right };
        stop.Click+=async(_,_)=>await quit();
        root.Children.Add(stop);
        hwnd=WinRT.Interop.WindowNative.GetWindowHandle(this);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory,"assets","OWY.ico"));
        long extended=Native.GetWindowLongPtr(hwnd,-20).ToInt64();Native.SetWindowLongPtr(hwnd,-20,(nint)((extended|0x80)&~0x40000));
        AppWindow.IsShownInSwitchers=false;
        var presenter=OverlappedPresenter.Create();presenter.IsResizable=false;presenter.IsMaximizable=false;presenter.IsMinimizable=false;presenter.IsAlwaysOnTop=true;presenter.SetBorderAndTitleBar(true,false);AppWindow.SetPresenter(presenter);
        AppWindow.Resize(new(520,748));AppWindow.Closing+=async(_,e)=>{if(!closing){e.Cancel=true;if(isPreview)await quit();else Hide();}};
        Activated+=(_,e)=>{if(!isPreview && e.WindowActivationState==WindowActivationState.Deactivated && visible)Hide();};
        var ui=new Windows.UI.ViewManagement.UISettings();if(ui.AdvancedEffectsEnabled)SystemBackdrop=new MicaBackdrop();
        // XAML resources and app theme adapt independently of taskbar SystemUsesLightTheme.
        root.ActualThemeChanged+=(_,_)=>Refresh();
    }
    static Border Card(UIElement child)=>new() { Child=child, Style=(Style)Application.Current.Resources["OWYCard"] };

    static Grid Pair(FrameworkElement left, FrameworkElement right)
    {
        var row=new Grid { ColumnSpacing=8 };
        row.ColumnDefinitions.Add(new() { Width=new(1,GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width=GridLength.Auto });
        left.VerticalAlignment=right.VerticalAlignment=VerticalAlignment.Center;
        row.Children.Add(left);
        Grid.SetColumn(right,1);
        row.Children.Add(right);
        return row;
    }

    StackPanel HardwarePanel()
    {
        var panel=new StackPanel { Spacing=9 };
        panel.Children.Add(Pair(new TextBlock { Text="Hardware", FontWeight=FontWeights.SemiBold, FontSize=16 },power));
        var grid=new Grid { RowSpacing=7, ColumnSpacing=24 };
        for(int i=0;i<2;i++)grid.ColumnDefinitions.Add(new() { Width=new(1,GridUnitType.Star) });
        string[] labels=RuntimeInformation.ProcessArchitecture==Architecture.Arm64
            ? ["CPU","Memory","Upload","Download","Storage","Battery","Fan speed","GPU"]
            : ["CPU","Memory","Upload","Download","Storage","Battery","Fan 1","Fan 2","GPU"];
        int cell=0;
        for(int i=0;i<labels.Length;i++)
        {
            if(cell%2==0)grid.RowDefinitions.Add(new() { Height=GridLength.Auto });
            var value=new TextBlock { FontSize=14, Text="—", TextWrapping=TextWrapping.Wrap };
            hardwareLabels.Add(labels[i],value);
            var label=WorkloadPanel.Caption(labels[i]);
            var row=Pair(label,value);
            // Long adapter names and large accessibility text must wrap inside their cell.
            row.ColumnDefinitions[0].Width=GridLength.Auto;
            row.ColumnDefinitions[1].Width=new(1,GridUnitType.Star);
            value.TextAlignment=TextAlignment.Right;
            if(labels[i] is "Fan 1" or "Fan 2")
            {
                const string meaning="Current speed / maximum for the active fan profile";
                ToolTipService.SetToolTip(row,meaning);
                AutomationProperties.SetHelpText(value,meaning);
            }
            if(labels[i]=="Fan speed")value.Text="Unavailable";
            int span=labels[i] is "GPU" or "Fan speed"?2:1;
            Grid.SetColumnSpan(row,span);
            Grid.SetColumn(row,cell%2);
            Grid.SetRow(row,cell/2);
            cell+=span;
            grid.Children.Add(row);
        }
        panel.Children.Add(grid);
        return panel;
    }

    UIElement SettingsPanel()
    {
        var panel=new StackPanel{Spacing=9};panel.Children.Add(placement);
        CheckBox Toggle(string text,bool initial,Action<bool> apply)
        {
            var control=new CheckBox{Content=text,IsChecked=initial};control.Click+=(_,_)=>{apply(control.IsChecked==true);Save();};panel.Children.Add(control);return control;
        }
        Toggle("Show taskbar readings",settings.ShowTaskbar,v=>{settings=settings with{ShowTaskbar=v};ConfigureStrip();});
        Toggle("Show network",settings.ShowNetwork,v=>{settings=settings with{ShowNetwork=v};ConfigureStrip();});
        Toggle("Show watts",settings.ShowWatts,v=>{settings=settings with{ShowWatts=v};ConfigureStrip();});
        Toggle("Launch at sign-in",settings.LaunchAtSignIn,v=>{settings=settings with{LaunchAtSignIn=v};settings.ApplySignIn(Environment.ProcessPath!);});
        panel.Children.Add(new TextBlock{Text="Fans show current / profile maximum RPM while the popup is open. Watts show battery discharge, the system power meter or a measured component subtotal, depending on the device.",FontSize=12,TextWrapping=TextWrapping.Wrap});
        var config=new Button{Content="Enable Codex side-chat telemetry"};config.Click+=async(_,_)=>
        {
            var process=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"python","python.exe")){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
            process.ArgumentList.Add("-B");process.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory,"worker","configure_telemetry.py"));
            using var p=Process.Start(process)!;string output=await p.StandardOutput.ReadToEndAsync();string error=await p.StandardError.ReadToEndAsync();await p.WaitForExitAsync();
            ShowIssue(p.ExitCode==0?"Telemetry configured. Restart Codex yourself when your current work is saved.":"Telemetry configuration failed: "+error[..Math.Min(error.Length,240)]);
        };panel.Children.Add(config);
        panel.Children.Add(new TextBlock{Text="Restart Codex yourself after enabling telemetry. OWY does not close your chats.",FontSize=12,TextWrapping=TextWrapping.Wrap});
        return new Expander{Header="Settings",Content=panel,HorizontalAlignment=HorizontalAlignment.Stretch};
    }
    void ConfigureStrip(){strip?.Configure(settings.ShowTaskbar,settings.ShowNetwork,settings.ShowWatts);configurePower(settings.ShowTaskbar && settings.ShowWatts);}
    void Save(){try{settings.Save(Path.Combine(data,"settings.json"));}catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){ShowIssue("Settings save failed: "+ex.Message);}}
    public void SetStrip(TaskbarHost host){strip=host;host.PlacementChanged+=r=>placement.Text=r.Diagnostic;placement.Text=host.Report.Diagnostic;}
    public void Toggle(){if(visible)Hide();else Show();}
    public void Show()
    {
        visible=true;
        configureDetails(true);
        configureAuxiliary(sensorDetails.IsExpanded);
        var display=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Nearest);
        var work=display.WorkArea;
        int scale=(int)Math.Max(96,Native.GetDpiForWindow(hwnd));
        int width=Math.Min(520*scale/96,work.Width-16),height=Math.Min(748*scale/96,work.Height-16);
        AppWindow.MoveAndResize(new(work.X+work.Width-width-8,work.Y+work.Height-height-8,width,height));
        AppWindow.Show();
        Activate();
        nextChart=0;
        Refresh();
    }
    void Hide()
    {
        visible=false;
        workloadsFlyout.Hide();
        workloadsOpen=false;
        displayedHardware=null;
        displayedTokens=null;
        configureAuxiliary(false);
        configureDetails(false);
        AppWindow.Hide();
    }
    public void ShowIssue(string text){actionIssue=text;issue.Text=text;issue.Visibility=Visibility.Visible;}
    public void CloseForQuit(){workloadsFlyout.Hide();closing=true;Close();}

    public void Refresh()
    {
        if(!visible)return;
        var value=engine.Latest;
        var c=value.Codex;
        var h=value.Hardware;
        bool fresh=isPreview || DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()/1000.0-c.SampledAt<3;
        if(!ReferenceEquals(c,displayedTokens) || fresh!=displayedFresh)
        {
            displayedTokens=c;
            displayedFresh=fresh;
            combined.Refresh(new(c.TotalTps,c.AverageTps,c.ContributingSessions,c.Pace300Tps,c.Pace300Tokens,c.PacePartial,c.Coverage,c.PendingCount),fresh);
            if(workloadsOpen)
            {
                codexPanel.Refresh(c.Groups.GetValueOrDefault("codex"),fresh);
                ccSwitchPanel.Refresh(c.Groups.GetValueOrDefault("cc_switch"),fresh);
            }
            if(sessionGroup.IsExpanded)
                sessions.Text=!fresh?"Waiting for fresh readings":c.Sessions.Length==0?"No contributing sessions":
                    string.Join("\n",c.Sessions.Select(s=>$"{Display.Rate(s.Tps)}   {(s.Workload=="codex"?"Codex":"CC-Switch")}  ·  {s.Provider}  ·  {s.Model}"));
        }
        if(!ReferenceEquals(h,displayedHardware))
        {
            displayedHardware=h;
            RefreshHardware(h);
        }
        var gaps=h.Issues.Concat(c.Issues).Concat(value.Issues);
        if(actionIssue!=null)gaps=gaps.Prepend(actionIssue);
        issue.Text=string.Join(" · ",gaps);
        issue.Visibility=issue.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
        long now=Environment.TickCount64;
        if(workloadsOpen && !workloadsQueryPending && now>=nextWorkloadChart){nextWorkloadChart=now+5000;_ = RefreshWorkloadCharts();}
        if(!queryPending && now>=nextChart){nextChart=now+5000;_ = RefreshCharts();}
    }
    void RefreshHardware(HardwareReading h)
    {
        static string Percent(double? value)=>value is {} n?n.ToString("0.#")+"%":"—";
        saver.Text=h.BatterySaver?"Battery Saver":"";
        power.Text=Display.PowerSummary(h);
        var temp=h.Details.FirstOrDefault(s=>s.Id=="amd:cpu:temperature" && s.Status=="fresh")?.Value;
        hardwareLabels["CPU"].Text=Percent(h.CpuPercent)+(temp.HasValue?$"  ·  {temp:0} °C":"");
        hardwareLabels["Memory"].Text=Percent(h.MemoryPercent)+(h.MemoryUsedBytes is {} used?"  ·  "+Display.Size(used):"");
        hardwareLabels["GPU"].Text=h.ActiveGpuKind=="unavailable"?"Unavailable":
            (h.ActiveGpuKind=="integrated"?"iGPU  ":"dGPU  ")+h.ActiveGpu+"  ·  "+Display.Watts(h.ActiveGpuWatts);
        hardwareLabels["Upload"].Text=Display.Bytes(h.UploadBytesPerSecond);
        hardwareLabels["Download"].Text=Display.Bytes(h.DownloadBytesPerSecond);
        hardwareLabels["Storage"].Text=Display.Bytes(h.DiskBytesPerSecond);
        if(hardwareLabels.TryGetValue("Fan 1",out var fan1))
        {
            fan1.Text=Display.FanSpeed(h.Details.FirstOrDefault(s=>s.Id=="blade:fan:1"));
            hardwareLabels["Fan 2"].Text=Display.FanSpeed(h.Details.FirstOrDefault(s=>s.Id=="blade:fan:2"));
        }
        hardwareLabels["Battery"].Text=h.BatteryPercent.HasValue?Percent(h.BatteryPercent)+(h.OnBattery?"  ·  Battery":"  ·  AC"):"—";
        if(!sensorDetails.IsExpanded)return;
        for(int i=0;i<h.Details.Length;i++)
        {
            if(i==sensors.Count)
            {
                var label=WorkloadPanel.Caption();
                var number=new TextBlock { FontSize=14, FontWeight=FontWeights.SemiBold };
                sensors.Add((label,number));
                detailRows.Children.Add(Pair(label,number));
            }
            var sensor=h.Details[i];
            var row=sensors[i];
            row.Label.Text=sensor.Name;
            row.Value.Text=sensor.Status=="stale"?"Stale":sensor.Value is not {} n?"Unavailable":
                sensor.Unit=="bytes"?Display.Size(n):n.ToString("0.#")+" "+sensor.Unit;
        }
        while(sensors.Count>h.Details.Length)
        {
            sensors.RemoveAt(sensors.Count-1);
            detailRows.Children.RemoveAt(sensors.Count);
        }
    }

    public async Task ExportPreviewAsync(string path,bool expanded)
    {
        if(!isPreview)throw new InvalidOperationException("Screenshot export is only available for fictional previews");
        sensorDetails.IsExpanded=expanded;Refresh();
        while(queryPending)await Task.Delay(10);
        await RefreshCharts();root.UpdateLayout();
        await Task.Delay(650); // Let native chart and Expander layout complete.
        await CapturePreviewAsync(root,path);
    }
    public async Task ExportSourcesAsync(string path)
    {
        if(!isPreview)throw new InvalidOperationException("Source export requires fictional readings");
        var content=(ScrollViewer)workloadsFlyout.Content;
        content.RequestedTheme=ElementTheme.Light;
        content.Background=root.Background;
        content.Padding=new(14);
        workloadsFlyout.ShowMode=FlyoutShowMode.Standard;
        if(!workloadsOpen)workloadsFlyout.ShowAt(combined);
        try
        {
            for(int i=0;i<100 && (!workloadsOpen || workloadsQueryPending);i++)await Task.Delay(20);
            if(!workloadsOpen || workloadsQueryPending)throw new InvalidOperationException("Source panel did not open");
            await RefreshWorkloadCharts();
            content.UpdateLayout();
            await Task.Delay(350);
            await CapturePreviewAsync(content,path);
        }
        finally{workloadsFlyout.Hide();}
    }
    static async Task CapturePreviewAsync(UIElement target,string path)
    {
        var bitmap=new RenderTargetBitmap();await bitmap.RenderAsync(target);
        if(bitmap.PixelWidth==0 || bitmap.PixelHeight==0)throw new InvalidOperationException("Native preview did not render");
        var pixels=await bitmap.GetPixelsAsync();
        var folder=await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var file=await folder.CreateFileAsync(Path.GetFileName(path),CreationCollisionOption.ReplaceExisting);
        using var stream=await file.OpenAsync(FileAccessMode.ReadWrite);
        var encoder=await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId,stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied,(uint)bitmap.PixelWidth,(uint)bitmap.PixelHeight,96,96,pixels.ToArray());
        await encoder.FlushAsync();
    }
    async Task RefreshCharts()
    {
        queryPending=true;
        int selectedRange=settings.RangeSeconds;
        try
        {
            var history=await engine.View(selectedRange,combined.Chart.DesiredCount);
            if(!visible || selectedRange!=settings.RangeSeconds){nextChart=0;return;}
            combined.Update(history);
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException){ShowIssue("History unavailable: "+ex.Message);}
        finally{queryPending=false;}
    }
    async Task RefreshWorkloadCharts()
    {
        if(!visible || !workloadsOpen || workloadsQueryPending)return;workloadsQueryPending=true;
        int selectedRange=settings.RangeSeconds;
        try
        {
            var histories=await Task.WhenAll(engine.View(selectedRange,codexPanel.Chart.DesiredCount,"codex"),
                                             engine.View(selectedRange,ccSwitchPanel.Chart.DesiredCount,"cc_switch"));
            if(!visible || !workloadsOpen || selectedRange!=settings.RangeSeconds){nextWorkloadChart=0;return;}
            codexPanel.Update(histories[0]);ccSwitchPanel.Update(histories[1]);
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException){ShowIssue("Workload history unavailable: "+ex.Message);}
        finally{workloadsQueryPending=false;}
    }
    static class Native
    {
        [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")]internal static extern nint GetWindowLongPtr(nint hwnd,int index);
        [DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")]internal static extern nint SetWindowLongPtr(nint hwnd,int index,nint value);
        [DllImport("user32.dll")]internal static extern uint GetDpiForWindow(nint hwnd);
    }
}
