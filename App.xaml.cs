using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;

namespace MediaDL
{
    public partial class App : Application
    {
        private Window? _window;

        public App()
        {
            this.InitializeComponent();
            this.UnhandledException += (_, args) =>
            {
                WriteCrashLog($"UnhandledException: {args.Exception}");
            };
        }

        protected override async void OnLaunched(LaunchActivatedEventArgs args)
        {
            try
            {
                await RunBootstrapCmdAsync();

                _window = new MainWindow();
                _window.Activate();
            }
            catch (Exception ex)
            {
                WriteCrashLog($"OnLaunched Exception: {ex}");
            }
        }

        private static void WriteCrashLog(string text)
        {
            try
            {
                string logPath = Path.Combine(Path.GetTempPath(), "MediaDL_crash.log");
                File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {text}{Environment.NewLine}");
            }
            catch
            {
                // Ignore logging failure
            }
        }

        private static Task RunBootstrapCmdAsync()
        {
            return Task.Run(() =>
            {
                string cmdArgs =
                    "/c " +
                    "winget install --accept-source-agreements --accept-package-agreements -e --id Gyan.FFmpeg & " +
                    "winget install --accept-source-agreements --accept-package-agreements -e --id yt-dlp.yt-dlp.nightly & " +
                    "yt-dlp -U";

                var psi = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = cmdArgs,
                    UseShellExecute = true,
                    CreateNoWindow = false
                };

                using var process = Process.Start(psi);
                process?.WaitForExit();
            });
        }
    }
}