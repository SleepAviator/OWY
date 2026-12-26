using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using OWY.Core;

namespace OWY.App;

public sealed class BarChart : Grid
{
    readonly Canvas plot=new() { Height=86, Background=new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    readonly TextBlock readout=WorkloadPanel.Caption();
    readonly TextBlock empty=WorkloadPanel.Caption("Waiting for history");
    readonly List<Rectangle> bars=[];
    readonly Rectangle cursor=new() { Width=2, IsHitTestVisible=false, Visibility=Visibility.Collapsed };
    ChartBin[] bins=[];
    double pointerX, peak;
    string summary=" ";
    public int DesiredCount => Math.Clamp((int)Math.Round(plot.ActualWidth>0?plot.ActualWidth/3:144),1,600);
    public int HoverIndex { get; private set; }=-1;
    public long UpdateCount { get; private set; }

    public BarChart()
    {
        RowDefinitions.Add(new() { Height=GridLength.Auto });
        RowDefinitions.Add(new() { Height=GridLength.Auto });
        Children.Add(plot);
        empty.HorizontalAlignment=HorizontalAlignment.Center;
        empty.VerticalAlignment=VerticalAlignment.Center;
        empty.IsHitTestVisible=false;
        Children.Add(empty);
        readout.Margin=new(0,5,0,0);
        SetRow(readout,1);
        Children.Add(readout);
        cursor.Style=(Style)Application.Current.Resources["OWYCursor"];
        cursor.Height=plot.Height;
        Canvas.SetZIndex(cursor,2);
        plot.Children.Add(cursor);
        plot.PointerMoved+=(_,e)=>Hover(e.GetCurrentPoint(plot).Position.X);
        plot.PointerExited+=(_,_)=>{HoverIndex=-1;readout.Text=summary;cursor.Visibility=Visibility.Collapsed;};
        plot.SizeChanged+=(_,_)=>Draw();
    }

    public void Update(HistoryView history)
    {
        UpdateCount++;
        bins=history.Bins;
        peak=bins.Max(b=>b.ReceivedTps??0);
        bool observed=bins.Any(b=>b.ReceivedTps.HasValue);
        empty.Text=observed?"No output received":"No observations";
        empty.Visibility=peak>0?Visibility.Collapsed:Visibility.Visible;
        string format=history.RangeSeconds>=86400?"MMM d HH:mm":"HH:mm";
        string Time(long t)=>DateTimeOffset.FromUnixTimeSeconds(t).ToLocalTime().ToString(format);
        summary=$"{Time(bins[0].Start)} – {Time(bins[^1].End)}"+
            (observed?$"   ·   Peak {Display.Rate(peak)}":"")+$"   ·   {history.Coverage:P0} covered";
        if(HoverIndex<0)readout.Text=summary;
        Draw();
    }

    void Hover(double x, bool force=false)
    {
        if(bins.Length==0 || plot.ActualWidth<=0)return;
        pointerX=x;
        int index=Math.Clamp((int)(x/plot.ActualWidth*bins.Length),0,bins.Length-1);
        if(!force && index==HoverIndex)return;
        HoverIndex=index;
        readout.Text=Display.ReceiptInterval(bins[index]);
        cursor.Visibility=Visibility.Visible;
        Canvas.SetLeft(cursor,Math.Max(0,(index+.5)*plot.ActualWidth/bins.Length-1));
    }

    void Draw()
    {
        if(bins.Length==0 || plot.ActualWidth<=0)return;
        double width=plot.ActualWidth/bins.Length;
        while(bars.Count<bins.Length)
        {
            var bar=new Rectangle { IsHitTestVisible=false, Style=(Style)Application.Current.Resources["OWYBar"] };
            plot.Children.Add(bar);
            bars.Add(bar);
        }
        for(int i=0;i<bars.Count;i++)
        {
            var bar=bars[i];
            double rate=i<bins.Length?bins[i].ReceivedTps??0:0;
            if(rate<=0)
            {
                if(bar.Visibility!=Visibility.Collapsed)bar.Visibility=Visibility.Collapsed;
                continue;
            }
            double height=Math.Max(1,rate/peak*(plot.Height-2));
            if(bar.Visibility!=Visibility.Visible)bar.Visibility=Visibility.Visible;
            if(bar.Width!=width)bar.Width=width;
            if(Canvas.GetLeft(bar)!=i*width)Canvas.SetLeft(bar,i*width);
            if(bar.Height!=height){bar.Height=height;Canvas.SetTop(bar,plot.Height-height);}
        }
        if(HoverIndex>=0)Hover(pointerX,true);
    }
}
