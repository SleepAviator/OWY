// OWY's web installer uses Windows' built-in .NET Framework, before .NET 10 is present.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal sealed class Download
{
    public string url { get; set; }
    public string hash { get; set; }
    public Dictionary<string,string> entries { get; set; }
}

internal sealed class Setup
{
    public string arch { get; set; }
    public string version { get; set; }
    public Dictionary<string,string> files { get; set; }
    public Download[] downloads { get; set; }
    internal string Label => "OWY " + version + "  ·  Windows " + arch;
    internal string Folder => version + "-" + arch;
    internal static readonly string[] Terms = {
        "THIRD_PARTY_TERMS.md", "licenses/microsoft.windowsappsdk-2.5.1-license.txt",
        "licenses/microsoft.windows.ai.machinelearning-2.1.74-license.txt",
        "licenses/microsoft.windowsappsdk.ml-2.1.94-license.txt", "python/LICENSE.txt"
    };

    [DllImport("kernel32.dll", SetLastError=true)]
    static extern bool IsWow64Process2(IntPtr process, out ushort guest, out ushort native);

    internal static ZipArchive OpenPayload()
    {
        return new ZipArchive(typeof(Setup).Assembly.GetManifestResourceStream("payload"), ZipArchiveMode.Read);
    }

    internal static string Text(ZipArchive zip, string path)
    {
        using (var reader = new StreamReader(zip.GetEntry(path).Open())) return reader.ReadToEnd();
    }

    internal static Setup Load()
    {
        using (var zip = OpenPayload())
        {
            var plan = new JavaScriptSerializer().Deserialize<Setup>(Text(zip, "setup.json"));
            using (var process = Process.GetCurrentProcess())
            {
                if (!IsWow64Process2(process.Handle, out ushort guest, out ushort native) ||
                    guest != 0 || !((native == 0x8664 && plan.arch == "x64") ||
                                    (native == 0xaa64 && plan.arch == "arm64")))
                    throw new PlatformNotSupportedException("Download the OWY installer for this PC's native architecture.");
            }
            return plan;
        }
    }

    internal static void Verify(string path, string expected)
    {
        using (var sha = SHA256.Create())
        using (var file = File.OpenRead(path))
        {
            var hash = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
            if (!hash.Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Checksum mismatch for " + Path.GetFileName(path));
        }
    }

    void Extract(ZipArchiveEntry entry, string root, string name)
    {
        var dest = Path.GetFullPath(Path.Combine(root, name));
        if (!files.ContainsKey(name) || !dest.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid package path");
        Directory.CreateDirectory(Path.GetDirectoryName(dest));
        using (var input = entry.Open())
        using (var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write)) input.CopyTo(output);
        Verify(dest, files[name]);
    }

    // All target names and digests come from the embedded build manifest.
    // Never extract unrelated archive entries or run a downloaded installer.
    internal async Task Assemble(string root, Action<string> progress, CancellationToken cancel)
    {
        Directory.CreateDirectory(root);
        using (var zip = OpenPayload())
            foreach (var entry in zip.Entries)
                if (entry.FullName != "setup.json") Extract(entry, root, entry.FullName);

        System.Net.ServicePointManager.SecurityProtocol = System.Net.SecurityProtocolType.SystemDefault;
        int count = 0;
        using (var client = new HttpClient { Timeout = TimeSpan.FromMinutes(6) })
        {
            foreach (var item in downloads)
            {
                cancel.ThrowIfCancellationRequested();
                var uri = new Uri(item.url);
                if (uri.Scheme != "https" || (uri.Host != "api.nuget.org" && uri.Host != "www.python.org"))
                    throw new InvalidDataException("Unexpected download origin");
                string file = Path.Combine(root, Path.GetFileName(uri.AbsolutePath));
                string label = (++count) + " of " + downloads.Length + "   " + Path.GetFileName(file);
                progress(label);
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
                {
                    timeout.CancelAfter(TimeSpan.FromMinutes(6));
                    var token = timeout.Token;
                    using (var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token))
                    {
                        response.EnsureSuccessStatusCode();
                        using (var stream = await response.Content.ReadAsStreamAsync())
                        using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write))
                        {
                            byte[] block = new byte[81920];
                            int n;
                            while ((n = await stream.ReadAsync(block, 0, block.Length, token)) != 0)
                            {
                                output.Write(block, 0, n);
                                if (output.Length > 256L * 1024 * 1024) throw new InvalidDataException("Oversized download");
                            }
                        }
                    }
                }
                Verify(file, item.hash);
                using (var zip = ZipFile.OpenRead(file))
                    foreach (var pair in item.entries) Extract(zip.GetEntry(pair.Value), root, pair.Key);
                File.Delete(file);
            }
        }
        if (Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length != files.Count)
            throw new InvalidDataException("Incomplete installation");
        cancel.ThrowIfCancellationRequested();
    }

    static void RequireClosed()
    {
        using (var self = Process.GetCurrentProcess())
            if (Process.GetProcessesByName("OWY").Any(p => p.SessionId == self.SessionId))
                throw new InvalidOperationException("Choose Stop and quit in OWY, then run Setup again.");
    }

    // Only switch the current version after every dependency has been verified.
    // Keep the user's shortcut, sign-in choice and previous app on activation failure.
    internal string Activate(string staging, string data, string menu, RegistryKey user)
    {
        string root = Path.Combine(data, "app");
        string dest = Path.Combine(root, Folder);
        string exe = Path.Combine(dest, "OWY.exe");
        string current = Path.Combine(root, "current.txt");
        string shortcut = Path.Combine(menu, "OWY.lnk");
        string settings = Path.Combine(data, "settings.json");
        bool signIn = File.Exists(settings) &&
            new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(settings))
                .TryGetValue("launch_at_sign_in", out var enabled) && true.Equals(enabled);
        var prior = File.Exists(current) ? File.ReadAllBytes(current) : null;
        var previousLink = File.Exists(shortcut) ? File.ReadAllBytes(shortcut) : null;
        using (var gpu = user.CreateSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences"))
        using (var run = signIn ? user.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run") : null)
        {
            object oldRun = run?.GetValue("OWY");
            bool setGpu = gpu.GetValue(exe) == null;
            Directory.Move(staging, dest);
            try
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
                dynamic link = shell.CreateShortcut(shortcut);
                link.TargetPath = exe;
                link.WorkingDirectory = dest;
                link.Arguments = "";
                link.IconLocation = Path.Combine(dest, @"assets\OWY.ico") + ",0";
                link.Save();
                if (!File.Exists(shortcut)) throw new IOException("Could not create the Start menu shortcut.");
                if (setGpu) gpu.SetValue(exe, "GpuPreference=1;");
                if (signIn) run.SetValue("OWY", "\"" + exe + "\" --background");
                File.WriteAllText(current, Folder);
                return exe;
            }
            catch
            {
                Directory.Move(dest, staging);
                if (setGpu) gpu.DeleteValue(exe, false);
                if (signIn)
                {
                    if (oldRun == null) run.DeleteValue("OWY", false);
                    else run.SetValue("OWY", oldRun);
                }
                if (previousLink == null) File.Delete(shortcut);
                else File.WriteAllBytes(shortcut, previousLink);
                if (prior == null) File.Delete(current);
                else File.WriteAllBytes(current, prior);
                throw;
            }
        }
    }

    internal async Task<string> Run(bool install, Action<string> report, CancellationToken cancel)
    {
        string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OWY");
        string root = install ? Path.Combine(data, "app") : Path.GetTempPath();
        string dest = Path.Combine(root, Folder);
        string staging = Path.Combine(root, ".owy-setup-" + Guid.NewGuid().ToString("N"));
        if (install)
        {
            RequireClosed();
            if (Directory.Exists(dest)) throw new IOException("This version is already installed. Open OWY from Start.");
        }
        try
        {
            await Assemble(staging, report, cancel);
            if (!install) return null;
            RequireClosed();
            var json = new JavaScriptSerializer();
            File.WriteAllText(Path.Combine(staging, "runtime-terms-acceptance.json"), json.Serialize(new {
                schema_version = 1, accepted_at_utc = DateTime.UtcNow.ToString("o"),
                documents = Terms.Select(t => new {file=t,sha256=files[t]}).ToArray()
            }));
            report("Creating your Start menu shortcut…");
            return Activate(staging, data, Environment.GetFolderPath(Environment.SpecialFolder.Programs), Registry.CurrentUser);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
        }
    }
}
