using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using SarjTray.Devices;

namespace SarjTray;

public partial class App : Application
{
    Mutex? _mutex;
    TrayController? _controller;

    [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, ex) => { Log(ex.Exception); ex.Handled = true; };
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, ex) => { Log(ex.Exception); ex.SetObserved(); };

        // SarjTray.exe --list : pencere açmadan cihazları konsola yazar (test için)
        if (e.Args.Contains("--list"))
        {
            AttachConsole(-1);
            var devices = System.Threading.Tasks.Task.Run(() => new DeviceManager().RefreshAsync()).GetAwaiter().GetResult();
            Console.WriteLine();
            foreach (var d in devices)
                Console.WriteLine($"{d.Name,-36} {d.Kind,-8} {(d.Level is int l ? $"%{l}" : "—"),-5} {d.State,-12} [{d.Source}]");
            Shutdown();
            return;
        }

        // SarjTray.exe --icon-preview <dosya.png> : tray ikonu örneklerini büyütülmüş çizer (tasarım kontrolü için)
        int pi = Array.IndexOf(e.Args, "--icon-preview");
        if (pi >= 0 && pi + 1 < e.Args.Length)
        {
            UI.IconPreview.Save(e.Args[pi + 1]);
            Shutdown();
            return;
        }

        // SarjTray.exe --probe <dosya> <saniye> : Razer alıcısının ham yanıtlarını her saniye dosyaya yazar (tanı için)
        int pr = Array.IndexOf(e.Args, "--probe");
        if (pr >= 0 && pr + 2 < e.Args.Length)
        {
            var file = e.Args[pr + 1];
            var until = DateTime.Now.AddSeconds(int.Parse(e.Args[pr + 2]));
            System.Threading.Tasks.Task.Run(() =>
            {
                string last = "";
                while (DateTime.Now < until)
                {
                    string line;
                    try { line = RazerReader.Probe(); } catch (Exception ex) { line = "hata: " + ex.Message; }
                    // Yalnızca değişince yaz; ayrıca her 15 sn'de bir canlılık satırı
                    if (line != last || DateTime.Now.Second % 15 == 0)
                        System.IO.File.AppendAllText(file, $"{DateTime.Now:HH:mm:ss} {line}\n");
                    last = line;
                    Thread.Sleep(1000);
                }
            }).ContinueWith(_ => Dispatcher.Invoke(Shutdown));
            return;
        }

        // SarjTray.exe --export-ico <dosya.ico> : uygulama/setup simgesini üretir (build/setup için)
        int ei = Array.IndexOf(e.Args, "--export-ico");
        if (ei >= 0 && ei + 1 < e.Args.Length)
        {
            UI.AppIconExporter.Save(e.Args[ei + 1]);
            Shutdown();
            return;
        }

        // SarjTray.exe --toast-preview <dosya.png> : bağlanma bildirimi örneklerini çizer (tasarım kontrolü için)
        int ti = Array.IndexOf(e.Args, "--toast-preview");
        if (ti >= 0 && ti + 1 < e.Args.Length)
        {
            UI.ToastWindow.SavePreview(e.Args[ti + 1]);
            Shutdown();
            return;
        }

        // SarjTray.exe --alerts-preview <dosya.png> : pil/şarj olay bildirimi örneklerini çizer
        int ai = Array.IndexOf(e.Args, "--alerts-preview");
        if (ai >= 0 && ai + 1 < e.Args.Length)
        {
            UI.ToastWindow.SaveAlertsPreview(e.Args[ai + 1]);
            Shutdown();
            return;
        }

        // SarjTray.exe --update-preview <dosya.png> : güncelleme bildirimi örneğini çizer
        int ui = Array.IndexOf(e.Args, "--update-preview");
        if (ui >= 0 && ui + 1 < e.Args.Length)
        {
            UI.ToastWindow.SaveUpdatePreview(e.Args[ui + 1]);
            Shutdown();
            return;
        }

        // SarjTray.exe --fake-update 9.9.9 : GitHub yerine bu sürüm "yayınlanmış" sayılır (güncelleme bildirimini denemek için)
        int fu = Array.IndexOf(e.Args, "--fake-update");
        if (fu >= 0 && fu + 1 < e.Args.Length && Version.TryParse(e.Args[fu + 1], out var fake))
            UpdateChecker.FakeVersion = fake;

        // SarjTray.exe --simulate : bildirim senaryolarını sahte okumalarla çalıştırıp konsola yazar (test için)
        if (e.Args.Contains("--simulate"))
        {
            AttachConsole(-1);
            Console.WriteLine();
            NotificationSimulator.Run(Console.Out);
            Shutdown();
            return;
        }

        _mutex = new Mutex(true, "SarjTray_SingleInstance", out bool created);
        if (!created) { Shutdown(); return; }

        _controller = new TrayController(showOnStart: e.Args.Contains("--show"), menuOnStart: e.Args.Contains("--menu"));
    }

    public static void Log(Exception ex)
    {
        try
        {
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SarjTray.log");
            System.IO.File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n\n");
        }
        catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _controller?.Dispose();
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
