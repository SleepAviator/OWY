using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OWY.Core;

namespace OWY.App;

// Keep labels, units and coverage identical in the summary and source flyout.
public sealed class WorkloadPanel : StackPanel
{
    readonly TextBlock total = Metric(), average = Metric(), pace = Metric();
    readonly TextBlock status = Caption(), tokens = new() { FontSize=14, FontWeight=FontWeights.SemiBold };
    public BarChart Chart { get; } = new();
    public string TotalText => total.Text;
    public string AverageText => average.Text;
    public string PaceText => pace.Text;

    public static TextBlock Caption(string text="") => new()
    {
        Text=text, FontSize=13, TextWrapping=TextWrapping.Wrap,
        Style=(Style)Application.Current.Resources["OWYCaption"]
    };
    static TextBlock Metric() => new() { FontSize=22, FontWeight=FontWeights.SemiBold, TextWrapping=TextWrapping.Wrap };

    public WorkloadPanel(string title, FrameworkElement? range=null, Button? sources=null)
    {
        Spacing=8;
        var heading=new Grid { ColumnSpacing=8 };
        heading.ColumnDefinitions.Add(new() { Width=GridLength.Auto });
        heading.ColumnDefinitions.Add(new() { Width=new(1,GridUnitType.Star) });
        heading.ColumnDefinitions.Add(new() { Width=GridLength.Auto });
        heading.Children.Add(new TextBlock { Text=title, FontSize=16, FontWeight=FontWeights.SemiBold, VerticalAlignment=VerticalAlignment.Center });
        if(sources!=null){Grid.SetColumn(sources,1);heading.Children.Add(sources);}
        if(range!=null){Grid.SetColumn(range,2);heading.Children.Add(range);}
        Children.Add(heading);
        var grid=new Grid { ColumnSpacing=8 };
        void Add(string name, TextBlock value, string hint)
        {
            var cell=new StackPanel { Spacing=1 };
            cell.Children.Add(Caption(name));
            cell.Children.Add(value);
            ToolTipService.SetToolTip(cell,hint);
            Grid.SetColumn(cell,grid.ColumnDefinitions.Count);
            grid.ColumnDefinitions.Add(new() { Width=new(1,GridUnitType.Star) });
            grid.Children.Add(cell);
        }
        Add("Generation · 5 s", total, "Estimated output over the last five seconds");
        Add("Per session · 5 s", average, "Generation divided by the number of contributing sessions");
        Add("Received · 5 min", pace, "Reported output over the last 300 seconds divided by 300, including idle time");
        Children.Add(grid);
        Children.Add(status);
        var history=new Grid { Margin=new(0,4,0,0) };
        history.ColumnDefinitions.Add(new() { Width=new(1,GridUnitType.Star) });
        history.ColumnDefinitions.Add(new() { Width=GridLength.Auto });
        history.Children.Add(new TextBlock { Text="Received output", FontSize=14, VerticalAlignment=VerticalAlignment.Center });
        Grid.SetColumn(tokens,1);
        history.Children.Add(tokens);
        Children.Add(history);
        Children.Add(Chart);
    }

    public void Refresh(WorkloadReading? value, bool fresh)
    {
        total.Text=Display.Rate(fresh?value?.TotalTps:null);
        average.Text=Display.Rate(fresh?value?.AverageTps:null);
        pace.Text=Display.Rate(fresh?value?.Pace300Tps:null);
        if(!fresh || value is null)
        {
            status.Text=fresh?"Waiting for source coverage":"Waiting for fresh readings";
            return;
        }
        int count=value.ContributingSessions;
        string coverage=value.Coverage switch
        {
            "complete"=>"complete coverage", "partial"=>"partial coverage",
            "initializing"=>"starting", _=>"coverage unavailable"
        };
        status.Text=$"{count} active session"+(count==1?"":"s")+
            (value.PendingCount>0?$"  ·  {value.PendingCount} pending":"")+
            "  ·  "+coverage+
            (value.PacePartial && value.Pace300Tps.HasValue?"  ·  5 min incomplete":"");
    }

    public void Update(HistoryView history)
    {
        tokens.Text=history.Bins.Any(b=>b.ReceivedTps.HasValue)
            ? Display.Tokens(history.OutputTokens)+" tokens" : "— tokens";
        Chart.Update(history);
    }
}
