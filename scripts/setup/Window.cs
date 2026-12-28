using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class Window : Form
{
    readonly Setup plan;
    readonly CheckBox accept = new CheckBox { AutoSize=true, Text="I agree to the separate Microsoft runtime terms shown above." };
    readonly Button install = new Button { Text="Install OWY", Width=122, Height=36, Enabled=false };
    readonly Button cancel = new Button { Text="Cancel", Width=94, Height=36 };
    readonly Label status = new Label { AutoSize=true, MaximumSize=new Size(560,0) };
    readonly ProgressBar progress = new ProgressBar { Dock=DockStyle.Fill, Height=8 };
    readonly CancellationTokenSource stop = new CancellationTokenSource();
    bool busy;

    Window(Setup setup)
    {
        plan = setup;
        Text = plan.Label + " Setup";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Font = new Font("Segoe UI", 10);
        AutoScaleMode = AutoScaleMode.Font;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(640, 536);
        MinimumSize = new Size(550, 510);
        BackColor = SystemColors.Window;
        var page = new TableLayoutPanel { Dock=DockStyle.Fill, Padding=new Padding(22), ColumnCount=1, RowCount=7 };
        for (int i=0; i<7; i++) page.RowStyles.Add(i==2 ? new RowStyle(SizeType.Percent,100) : new RowStyle(SizeType.AutoSize));
        Controls.Add(page);
        page.Controls.Add(new Label { Text=plan.Label, Font=new Font(Font.FontFamily,16,FontStyle.Bold), AutoSize=true });
        page.Controls.Add(new Label { Text="Install for your Windows account. Setup downloads verified dependencies from NuGet and Python.org. Close OWY before installing.", AutoSize=true, MaximumSize=new Size(560,0), Margin=new Padding(3,8,3,12) });
        using (var zip = Setup.OpenPayload())
        {
            var terms = string.Join("\r\n\r\n",Setup.Terms.Select(path => path + "\r\n\r\n" + Setup.Text(zip,path)));
            page.Controls.Add(new TextBox { Multiline=true, ReadOnly=true, Dock=DockStyle.Fill, ScrollBars=ScrollBars.Vertical,
                Text=terms.Replace("\r\n","\n").Replace("\n","\r\n"), BackColor=SystemColors.Window });
        }
        page.Controls.Add(accept);
        page.Controls.Add(progress);
        status.Text = "OWY is licensed under AGPL-3.0 with a Windows runtime exception.";
        page.Controls.Add(status);
        var actions = new FlowLayoutPanel { AutoSize=true, FlowDirection=FlowDirection.RightToLeft, Dock=DockStyle.Fill };
        actions.Controls.Add(install);
        actions.Controls.Add(cancel);
        page.Controls.Add(actions);
        accept.CheckedChanged += (s,e) => install.Enabled=accept.Checked && !busy;
        cancel.Click += (s,e) => Close();
        FormClosing += (s,e) => { if (busy) { e.Cancel=true; stop.Cancel(); status.Text="Cancelling…"; } };
        install.Click += Install;
    }

    async void Install(object sender, EventArgs args)
    {
        if (!accept.Checked || busy) return;
        busy=true;
        accept.Enabled=install.Enabled=false;
        progress.Maximum=plan.downloads.Length+1;
        progress.Value=0;
        var update = new Progress<string>(text => { status.Text=text; progress.Increment(1); });
        string exe=null;
        try
        {
            exe=await Task.Run(() => plan.Run(true, ((IProgress<string>)update).Report, stop.Token));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) { MessageBox.Show(this,ex.GetBaseException().Message,"Setup failed",MessageBoxButtons.OK,MessageBoxIcon.Error); }
        finally { busy=false; }
        if (exe!=null)
        {
            try { Process.Start(new ProcessStartInfo(exe,"--show") { WorkingDirectory=Path.GetDirectoryName(exe) }); }
            catch (Exception ex) { MessageBox.Show(this,ex.Message,"OWY installed but could not start"); }
        }
        if (exe!=null || stop.IsCancellationRequested) Close();
        else { accept.Enabled=install.Enabled=true; progress.Value=0; status.Text="Check the error and try again."; }
    }

    [STAThread]
    static int Main(string[] args)
    {
        bool verify=args.Length==1 && args[0]=="--verify";
        try
        {
            var setup=Setup.Load();
            if (verify)
            {
                setup.Run(false, Console.WriteLine, CancellationToken.None).GetAwaiter().GetResult();
                Console.WriteLine("All downloads and installed files verified. No installation or acceptance recorded.");
                return 0;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var form=new Window(setup)) Application.Run(form);
            return 0;
        }
        catch (Exception ex)
        {
            if (verify) Console.Error.WriteLine(ex);
            else MessageBox.Show(ex.GetBaseException().Message,"OWY Setup",MessageBoxButtons.OK,MessageBoxIcon.Error);
            return 1;
        }
    }
}
