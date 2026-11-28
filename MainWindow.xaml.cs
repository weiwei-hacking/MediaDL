using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace MediaDL
{
    public sealed partial class MainWindow : Window
    {
        private static bool _notificationHandlerRegistered;

        private Process? _activeDownloadProcess;
        private CancellationTokenSource? _downloadCts;
        private string? _currentTempDir;
        private string _analyzedTitle = "media";
        private bool _isAnalyzed;

        public MainWindow()
        {
            this.InitializeComponent();
            ConfigureWindowSizeAndCenter();
            RegisterNotificationInvoked();
        }

        private void RegisterNotificationInvoked()
        {
            if (_notificationHandlerRegistered)
            {
                return;
            }

            try
            {
                AppNotificationManager.Default.NotificationInvoked += OnNotificationInvoked;
                AppNotificationManager.Default.Register();
                _notificationHandlerRegistered = true;
            }
            catch
            {
                // Ignore if notification registration is unavailable in unpackaged environment
            }
        }

        private void OnNotificationInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args)
        {
            if (args.Arguments.TryGetValue("action", out string? action) &&
                action == "select_file" &&
                args.Arguments.TryGetValue("path", out string? encodedPath) &&
                !string.IsNullOrWhiteSpace(encodedPath))
            {
                string filePath = Uri.UnescapeDataString(encodedPath);
                DispatcherQueue.TryEnqueue(() =>
                {
                    SelectFileInExplorer(filePath);
                });
            }
        }

        private void ConfigureWindowSizeAndCenter()
        {
            IntPtr hwnd = WindowNative.GetWindowHandle(this);
            Microsoft.UI.WindowId windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);
            AppWindow appWindow = AppWindow.GetFromWindowId(windowId);

            const int width = 660;
            const int height = 700;
            appWindow.Resize(new SizeInt32(width, height));

            DisplayArea displayArea = DisplayArea.GetFromWindowId(windowId, DisplayAreaFallback.Primary);
            RectInt32 workArea = displayArea.WorkArea;
            int centerX = workArea.X + (workArea.Width - width) / 2;
            int centerY = workArea.Y + (workArea.Height - height) / 2;
            appWindow.Move(new PointInt32(centerX, centerY));
        }

        private void RootViewportGrid_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateResponsiveLayout(e.NewSize.Width, e.NewSize.Height);
        }

        private void UpdateResponsiveLayout(double viewportWidth, double viewportHeight)
        {
            if (viewportWidth <= 0 || viewportHeight <= 0)
            {
                return;
            }

            double padX = Math.Clamp(viewportWidth * 0.05, 20, 80);
            double padY = Math.Clamp(viewportHeight * 0.04, 16, 64);
            AnalyzerView.Margin = new Thickness(padX, padY, padX, padY);

            double innerW = Math.Max(260, viewportWidth - padX * 2);
            double innerH = Math.Max(220, viewportHeight - padY * 2);

            double fontFactor = Math.Clamp(innerW / 580.0, 0.85, 1.35);
            TitleTextBlock.FontSize = 17 * fontFactor;
            UploaderTextBlock.FontSize = 13 * fontFactor;
            UploadDateTextBlock.FontSize = 13 * fontFactor;
            UrlTextBox.FontSize = 14 * fontFactor;
            AnalyzeButton.FontSize = 14 * fontFactor;
            VideoButton.FontSize = 14 * fontFactor;
            AudioButton.FontSize = 14 * fontFactor;

            if (ThumbnailBorder.Visibility == Visibility.Visible)
            {
                double controlsReservedH = 170 * fontFactor;
                double maxThumbH = Math.Max(90, (innerH - controlsReservedH) * 0.62);
                double maxThumbW = Math.Min(innerW * 0.85, maxThumbH * (16.0 / 9.0));
                double finalW = Math.Max(160, maxThumbW);
                double finalH = finalW * (9.0 / 16.0);

                ThumbnailBorder.Width = finalW;
                ThumbnailBorder.Height = finalH;
            }

            TitleTextBlock.MaxWidth = innerW;

            DownloadStatusTextBlock.FontSize = Math.Clamp(17 * fontFactor, 14, 28);
            LogsTextBlock.FontSize = Math.Clamp(13 * fontFactor, 11, 22);
            ForceStopButton.FontSize = Math.Clamp(14 * fontFactor, 12, 24);
        }

        private async void AnalyzeButton_Click(object sender, RoutedEventArgs e)
        {
            // When already analyzed, clicking this button acts as Cancel and resets everything
            if (_isAnalyzed)
            {
                ResetToInitialState();
                return;
            }

            string url = UrlTextBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(url))
            {
                await ShowMessageAsync("Input Required", "Please enter a valid URL first.");
                return;
            }

            SetAnalyzingState(true);

            try
            {
                string jsonOutput = await RunYtDlpCaptureAsync($"--no-playlist --dump-json \"{url}\"");
                using JsonDocument doc = JsonDocument.Parse(jsonOutput);
                JsonElement root = doc.RootElement;

                string title = root.TryGetProperty("title", out var tProp) ? tProp.GetString() ?? "Unknown Title" : "Unknown Title";
                string uploader = root.TryGetProperty("uploader", out var uProp) ? uProp.GetString() ?? "Unknown Uploader" : "Unknown Uploader";
                string uploadDate = root.TryGetProperty("upload_date", out var dProp) ? FormatUploadDate(dProp.GetString()) : "Unknown Date";
                string? thumbnailUrl = root.TryGetProperty("thumbnail", out var thumbProp) ? thumbProp.GetString() : null;

                _analyzedTitle = SanitizeFileName(title);

                TitleTextBlock.Text = title;
                UploaderTextBlock.Text = $"Uploader: {uploader}";
                UploadDateTextBlock.Text = $"Uploaded: {uploadDate}";

                if (!string.IsNullOrWhiteSpace(thumbnailUrl))
                {
                    ThumbnailImage.Source = new BitmapImage(new Uri(thumbnailUrl));
                }

                ThumbnailBorder.Visibility = Visibility.Visible;
                MediaMetaPanel.Visibility = Visibility.Visible;
                UpdateResponsiveLayout(RootViewportGrid.ActualWidth, RootViewportGrid.ActualHeight);

                VideoButton.IsEnabled = true;
                AudioButton.IsEnabled = true;

                _isAnalyzed = true;
                AnalyzeButton.Content = "Cancel";
            }
            catch (Exception ex)
            {
                await ShowMessageAsync("Analyze Failed", ex.Message);
            }
            finally
            {
                SetAnalyzingState(false);
            }
        }

        private async void VideoButton_Click(object sender, RoutedEventArgs e)
        {
            string url = UrlTextBox.Text.Trim();
            string args =
                $"-f \"bv*+ba/b\" -S \"vcodec:h264,acodec:m4a\" " +
                $"--merge-output-format mp4 --recode-video mp4 " +
                $"--postprocessor-args \"VideoConvertor:-c:v libx264 -crf 18 -preset fast -c:a aac -b:a 320k\" " +
                $"--no-playlist --embed-thumbnail --embed-metadata " +
                $"-o \"%(title)s.%(ext)s\" \"{url}\"";

            await StartDownloadFlowAsync(args, ".mp4", "MP4 Video");
        }

        private async void AudioButton_Click(object sender, RoutedEventArgs e)
        {
            string url = UrlTextBox.Text.Trim();
            string args =
                $"-x --audio-format mp3 --audio-quality 0 " +
                $"--no-playlist --embed-thumbnail --embed-metadata " +
                $"-o \"%(title)s.%(ext)s\" \"{url}\"";

            await StartDownloadFlowAsync(args, ".mp3", "MP3 Audio");
        }

        private async Task StartDownloadFlowAsync(string ytDlpArgs, string extension, string fileTypeDescription)
        {
            string url = UrlTextBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(url))
            {
                return;
            }

            StorageFile? destinationFile = await PickDestinationFileAsync($"{_analyzedTitle}{extension}", extension, fileTypeDescription);
            if (destinationFile is null)
            {
                return;
            }

            SwitchToDownloadView();
            LogsTextBlock.Text = string.Empty;
            DownloadStatusTextBlock.Text = "Downloading...";

            _currentTempDir = Path.Combine(Path.GetTempPath(), $"MediaDL_{Guid.NewGuid():N}");
            Directory.CreateDirectory(_currentTempDir);

            _downloadCts = new CancellationTokenSource();

            try
            {
                int exitCode = await RunStreamingDownloadAsync(ytDlpArgs, _currentTempDir, _downloadCts.Token);

                if (_downloadCts.IsCancellationRequested)
                {
                    CleanupTempDirectory();
                    ResetToInitialState();
                    return;
                }

                if (exitCode != 0)
                {
                    throw new InvalidOperationException($"yt-dlp exited with code {exitCode}.");
                }

                string? producedFile = Directory.GetFiles(_currentTempDir)
                    .OrderByDescending(f => new FileInfo(f).Length)
                    .FirstOrDefault();

                if (producedFile is null || !File.Exists(producedFile))
                {
                    throw new FileNotFoundException("Downloaded file was not found in temporary workspace.");
                }

                string targetPath = destinationFile.Path;
                File.Copy(producedFile, targetPath, overwrite: true);
                CleanupTempDirectory();

                SendWindowsNotification("MediaDL - Download Complete", Path.GetFileName(targetPath), targetPath);

                bool openFolder = await AskOpenFolderAsync(targetPath);
                if (openFolder)
                {
                    SelectFileInExplorer(targetPath);
                }

                ResetToInitialState();
            }
            catch (OperationCanceledException)
            {
                CleanupTempDirectory();
                ResetToInitialState();
            }
            catch (Exception ex)
            {
                CleanupTempDirectory();
                await ShowMessageAsync("Download Error", ex.Message);
                ResetToInitialState();
            }
            finally
            {
                _activeDownloadProcess?.Dispose();
                _activeDownloadProcess = null;
                _downloadCts?.Dispose();
                _downloadCts = null;
            }
        }

        private async void ForceStopButton_Click(object sender, RoutedEventArgs e)
        {
            ForceStopButton.IsEnabled = false;
            DownloadStatusTextBlock.Text = "Stopping and cleaning up...";
            _downloadCts?.Cancel();

            try
            {
                if (_activeDownloadProcess is { HasExited: false })
                {
                    _activeDownloadProcess.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Ignore if process already exited
            }

            CleanupTempDirectory();
            await Task.Delay(150);
            ResetToInitialState();
            ForceStopButton.IsEnabled = true;
        }

        private Task<string> RunYtDlpCaptureAsync(string arguments)
        {
            return Task.Run(() =>
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "yt-dlp",
                    Arguments = arguments,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start yt-dlp.");
                string output = proc.StandardOutput.ReadToEnd();
                string error = proc.StandardError.ReadToEnd();
                proc.WaitForExit();

                if (proc.ExitCode != 0)
                {
                    throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? "yt-dlp returned an error." : error.Trim());
                }

                return output;
            });
        }

        private async Task<int> RunStreamingDownloadAsync(string arguments, string workingDirectory, CancellationToken token)
        {
            var psi = new ProcessStartInfo
            {
                FileName = "yt-dlp",
                Arguments = arguments,
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            _activeDownloadProcess = new Process
            {
                StartInfo = psi,
                EnableRaisingEvents = true
            };

            _activeDownloadProcess.OutputDataReceived += (_, args) =>
            {
                if (args.Data is not null && !token.IsCancellationRequested)
                {
                    DispatcherQueue.TryEnqueue(() => AppendLog(args.Data));
                }
            };

            _activeDownloadProcess.ErrorDataReceived += (_, args) =>
            {
                if (args.Data is not null && !token.IsCancellationRequested)
                {
                    DispatcherQueue.TryEnqueue(() => AppendLog($"[ERR] {args.Data}"));
                }
            };

            _activeDownloadProcess.Start();
            _activeDownloadProcess.BeginOutputReadLine();
            _activeDownloadProcess.BeginErrorReadLine();

            await _activeDownloadProcess.WaitForExitAsync(token);
            return _activeDownloadProcess.ExitCode;
        }

        private void AppendLog(string line)
        {
            LogsTextBlock.Text += line + Environment.NewLine;
            LogScrollViewer.ChangeView(null, LogScrollViewer.ScrollableHeight, null, disableAnimation: true);
        }

        private async Task<StorageFile?> PickDestinationFileAsync(string suggestedFileName, string extension, string description)
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.Downloads,
                SuggestedFileName = suggestedFileName
            };
            picker.FileTypeChoices.Add(description, new[] { extension });

            IntPtr hwnd = WindowNative.GetWindowHandle(this);
            InitializeWithWindow.Initialize(picker, hwnd);

            return await picker.PickSaveFileAsync();
        }

        private void CleanupTempDirectory()
        {
            if (!string.IsNullOrWhiteSpace(_currentTempDir) && Directory.Exists(_currentTempDir))
            {
                try
                {
                    Directory.Delete(_currentTempDir, recursive: true);
                }
                catch
                {
                    // Ignore locked temporary files if any
                }
            }

            _currentTempDir = null;
        }

        private void SendWindowsNotification(string title, string message, string targetFilePath)
        {
            try
            {
                string encodedPath = Uri.EscapeDataString(targetFilePath);

                var notification = new AppNotificationBuilder()
                    .AddArgument("action", "select_file")
                    .AddArgument("path", encodedPath)
                    .AddText(title)
                    .AddText(message)
                    .BuildNotification();

                AppNotificationManager.Default.Show(notification);
            }
            catch
            {
                // Ignore notification errors in environments without packaged toast registration
            }
        }

        private async Task<bool> AskOpenFolderAsync(string filePath)
        {
            var dialog = new ContentDialog
            {
                Title = "Download Finished",
                Content = $"Saved to:\n{filePath}\n\nOpen the containing folder and select the file?",
                PrimaryButtonText = "Yes",
                CloseButtonText = "No",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.Content.XamlRoot
            };

            ContentDialogResult result = await dialog.ShowAsync();
            return result == ContentDialogResult.Primary;
        }

        private static void SelectFileInExplorer(string filePath)
        {
            if (!File.Exists(filePath))
            {
                return;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{filePath}\"",
                UseShellExecute = true
            });
        }

        private void SwitchToDownloadView()
        {
            AnalyzerView.Visibility = Visibility.Collapsed;
            DownloadView.Visibility = Visibility.Visible;
        }

        private void ResetToInitialState()
        {
            _isAnalyzed = false;
            AnalyzeButton.Content = "Analyze";

            DownloadView.Visibility = Visibility.Collapsed;
            AnalyzerView.Visibility = Visibility.Visible;

            ThumbnailBorder.Visibility = Visibility.Collapsed;
            MediaMetaPanel.Visibility = Visibility.Collapsed;
            ThumbnailImage.Source = null;
            TitleTextBlock.Text = string.Empty;
            UploaderTextBlock.Text = string.Empty;
            UploadDateTextBlock.Text = string.Empty;

            UrlTextBox.Text = string.Empty;
            VideoButton.IsEnabled = false;
            AudioButton.IsEnabled = false;
            LogsTextBlock.Text = string.Empty;
            _analyzedTitle = "media";

            SetAnalyzingState(false);
            UpdateResponsiveLayout(RootViewportGrid.ActualWidth, RootViewportGrid.ActualHeight);
        }

        private void SetAnalyzingState(bool isAnalyzing)
        {
            AnalyzeButton.IsEnabled = !isAnalyzing;
            UrlTextBox.IsEnabled = !isAnalyzing;
            AnalyzeProgressRing.IsActive = isAnalyzing;
            AnalyzeProgressRing.Visibility = isAnalyzing ? Visibility.Visible : Visibility.Collapsed;
        }

        private static string FormatUploadDate(string? rawDate)
        {
            if (!string.IsNullOrWhiteSpace(rawDate) &&
                DateTime.TryParseExact(rawDate, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var dt))
            {
                return dt.ToString("yyyy-MM-dd");
            }

            return rawDate ?? "Unknown Date";
        }

        private static string SanitizeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(c, '_');
            }

            return string.IsNullOrWhiteSpace(name) ? "media" : name.Trim();
        }

        private async Task ShowMessageAsync(string title, string message)
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = message,
                CloseButtonText = "OK",
                XamlRoot = this.Content.XamlRoot
            };

            await dialog.ShowAsync();
        }
    }
}