using InfoPanel.Models;
using InfoPanel.Services;
using InfoPanel.ViewModels;
using Serilog;
using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Text.RegularExpressions;
using System.Windows.Documents;

namespace InfoPanel.Views.Pages
{
    /// <summary>
    /// Interaction logic for AboutPage.xaml
    /// </summary>
    public partial class UpdatesPage : Page
    {
        private static readonly ILogger Logger = Log.ForContext<UpdatesPage>();

        public UpdatesViewModel ViewModel
        {
            get;
        }

        public UpdatesPage(UpdatesViewModel viewModel)
        {
            ViewModel = viewModel;
            DataContext = viewModel;

            InitializeComponent();
            ApplyUpdateCheckResults();
        }

        private void ButtonCheckUpdates_Click(object sender, RoutedEventArgs e)
        {
            CheckUpdates();
        }

        private void ApplyUpdateCheckResults()
        {
            var checker = UpdateChecker.Instance;

            if (checker.LatestVersion != null)
            {
                ApplyVersionResult(checker);
                ApplyChangelog(checker);
            }
            else
            {
                // Startup check hasn't completed yet — listen for it
                ViewModel.UpdateCheckInProgress = true;
                checker.UpdateCheckCompleted += OnStartupCheckCompleted;
            }
        }

        private void OnStartupCheckCompleted()
        {
            UpdateChecker.Instance.UpdateCheckCompleted -= OnStartupCheckCompleted;
            Dispatcher.Invoke(() =>
            {
                var checker = UpdateChecker.Instance;
                ApplyVersionResult(checker);
                ApplyChangelog(checker);
                ViewModel.UpdateCheckInProgress = false;
            });
        }

        private void ApplyVersionResult(UpdateChecker checker)
        {
            if (checker.UpdateAvailable && checker.LatestVersion != null)
            {
                ViewModel.VersionModel = checker.LatestVersion;
                ViewModel.UpdateAvailable = true;
            }
            else
            {
                ViewModel.UpdateAvailable = false;
            }
        }

        private void ApplyChangelog(UpdateChecker checker)
        {
            ViewModel.UpdateVersions.Clear();

            if (checker.Versions == null) return;

            bool first = true;
            foreach (var v in checker.Versions)
            {
                var (summary, details) = ParseSummary(v.Changelog);

                ViewModel.UpdateVersions.Add(new UpdateVersion
                {
                    Version = v.Version,
                    Title = v.Changelog,
                    Expanded = first,
                    Changelog = details,
                    Summary = summary
                });

                first = false;
            }
        }

        private static (string? summary, string details) ParseSummary(string changelog)
        {
            const string summaryHeader = "## Summary";

            // Normalize line endings to \n for reliable parsing
            var normalized = changelog.Replace("\r\n", "\n");

            var summaryIndex = normalized.IndexOf(summaryHeader, StringComparison.Ordinal);
            if (summaryIndex < 0)
                return (null, changelog);

            var afterHeader = normalized[(summaryIndex + summaryHeader.Length)..];

            // Look for a line that is just "---"
            var separatorIndex = afterHeader.IndexOf("\n---\n", StringComparison.Ordinal);
            if (separatorIndex < 0)
                return (null, changelog);

            var summary = afterHeader[..separatorIndex].Trim();
            var details = afterHeader[(separatorIndex + 5)..].Trim(); // 5 = "\n---\n".Length

            if (string.IsNullOrEmpty(summary))
                return (null, changelog);

            return (summary, details);
        }

        private async void CheckUpdates()
        {
            ViewModel.UpdateCheckInProgress = true;

            var checker = UpdateChecker.Instance;
            await checker.CheckAsync();

            ApplyVersionResult(checker);
            ApplyChangelog(checker);

            ViewModel.UpdateCheckInProgress = false;
        }

        private void ChangelogTextBlock_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is TextBlock tb && tb.DataContext is UpdateVersion version)
            {
                PopulateChangelogInlines(tb, version.Changelog);
            }
        }

        private void SummaryTextBlock_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is TextBlock tb && tb.DataContext is UpdateVersion version && version.Summary != null)
            {
                PopulateChangelogInlines(tb, version.Summary);
            }
        }

        private void DetailsTextBlock_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is TextBlock tb && tb.DataContext is UpdateVersion version)
            {
                PopulateChangelogInlines(tb, version.Changelog);
            }
        }

        private static void PopulateChangelogInlines(TextBlock textBlock, string markdown)
        {
            textBlock.Inlines.Clear();
            if (string.IsNullOrWhiteSpace(markdown)) return;

            var lines = markdown.Split('\n');
            bool firstLine = true;

            foreach (var line in lines)
            {
                var trimmed = line.Trim();
                if (string.IsNullOrEmpty(trimmed)) continue;

                if (trimmed.StartsWith("# ") && !trimmed.StartsWith("## "))
                {
                    // Top-level header (e.g. "# InfoPanel v1.3.1 Release Notes") — skip
                    continue;
                }

                if (!firstLine)
                    textBlock.Inlines.Add(new LineBreak());

                if (trimmed.StartsWith("## "))
                {
                    // Category header — bold, slightly larger
                    if (!firstLine)
                        textBlock.Inlines.Add(new LineBreak()); // extra spacing before header

                    var header = trimmed[3..];
                    textBlock.Inlines.Add(new Run(header) { FontWeight = FontWeights.SemiBold, FontSize = 13 });
                }
                else if (trimmed.StartsWith("- ") || trimmed.StartsWith("* "))
                {
                    // Bullet item
                    var text = trimmed[2..];
                    AddInlineText(textBlock, $"  \u2022 {text}");
                }
                else
                {
                    AddInlineText(textBlock, trimmed);
                }

                firstLine = false;
            }
        }

        private static readonly Regex BoldPattern = new(@"\*\*(.+?)\*\*", RegexOptions.Compiled);

        private static void AddInlineText(TextBlock textBlock, string text)
        {
            var matches = BoldPattern.Matches(text);
            if (matches.Count == 0)
            {
                textBlock.Inlines.Add(new Run(text));
                return;
            }

            int pos = 0;
            foreach (Match match in matches)
            {
                if (match.Index > pos)
                    textBlock.Inlines.Add(new Run(text[pos..match.Index]));

                textBlock.Inlines.Add(new Run(match.Groups[1].Value) { FontWeight = FontWeights.SemiBold });
                pos = match.Index + match.Length;
            }

            if (pos < text.Length)
                textBlock.Inlines.Add(new Run(text[pos..]));
        }

        private async void ButtonUpdate_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel.VersionModel?.DownloadUrl is string url)
            {
                ViewModel.DownloadInProgress = true;
                ViewModel.DownloadProgress = 0;

                // Log failures and restore progress state if downloading or launching the installer fails.
                try
                {
                    using var cts = new CancellationTokenSource();
                    IProgress<DownloadProgressArgs> progressReporter = new Progress<DownloadProgressArgs>(args =>
                    {
                        ViewModel.DownloadProgress = args.PercentComplete;
                        ViewModel.DownloadStatus = $"{FormatBytes(args.BytesReceived)} / {FormatBytes(args.TotalBytes)} ({args.PercentComplete:F0}%)";
                    });

                    using var stream = await DownloadStreamWithProgressAsync(url, cts.Token, progressReporter);
                    // Keep the downloaded installer in the protected installation tree to prevent user-level replacement.
                    var downloadPath = Path.Combine(AppContext.BaseDirectory, "updates");
                    Directory.CreateDirectory(downloadPath);
                    var filePath = Path.Combine(downloadPath, "InfoPanelSetup.exe");

                    SaveStreamToFile(stream, filePath);

                    // Launch this exact installer path without shell protocol or file-association resolution.
                    Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = false });
                    Environment.Exit(0);
                }
                catch (Exception ex)
                {
                    // Preserve details in the log while showing a non-technical status in the UI.
                    Logger.Warning(ex, "Failed to download or launch the update");
                    ViewModel.DownloadStatus = "Update download failed.";
                }
                finally
                {
                    // Clear the busy state after any attempt that returns control to the page.
                    ViewModel.DownloadInProgress = false;
                }
            }
        }

        public static void SaveStreamToFile(Stream stream, string filePath)
        {
            using (var fileStream = new FileStream(filePath, FileMode.Create))
            {
                stream.CopyTo(fileStream);
            }
        }

        public static async Task<Stream> DownloadStreamWithProgressAsync(string url, CancellationToken cancellationToken, IProgress<DownloadProgressArgs> progessReporter)
        {
            // Validate the API-provided URL before making any network request.
            var requestUri = ValidateDownloadUri(url);
            // Handle redirects explicitly so every destination can be checked against the host allowlist.
            using var handler = new HttpClientHandler { AllowAutoRedirect = false };
            using var httpClient = new HttpClient(handler);

            for (var redirectCount = 0; ; redirectCount++)
            {
                using var response = await httpClient.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if (IsRedirect(response.StatusCode))
                {
                    // Do not follow unbounded redirects or redirect to a non-HTTPS/untrusted host.
                    if (redirectCount >= 10 || response.Headers.Location == null
                        || !Uri.TryCreate(requestUri, response.Headers.Location, out var redirectUri)
                        || !IsAllowedDownloadUri(redirectUri))
                    {
                        throw new InvalidOperationException("The update server returned an invalid redirect.");
                    }

                    requestUri = redirectUri;
                    continue;
                }

                response.EnsureSuccessStatusCode();
                // Confirm the final response URI remains trusted before accepting the downloaded installer bytes.
                if (response.RequestMessage?.RequestUri is not Uri finalUri || !IsAllowedDownloadUri(finalUri))
                    throw new InvalidOperationException("The update download ended at an untrusted URL.");

                using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                var receivedBytes = 0;
                var buffer = new byte[4096];
                var totalBytes = Convert.ToDouble(response.Content.Headers.ContentLength);
                var memStream = new MemoryStream();

                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var bytesRead = await stream.ReadAsync(buffer, cancellationToken);
                    if (bytesRead == 0)
                        break;

                    await memStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                    receivedBytes += bytesRead;

                    var args = new DownloadProgressArgs(receivedBytes, totalBytes);
                    progessReporter.Report(args);
                }

                memStream.Position = 0;
                return memStream;
            }
        }

        /// <summary>
        /// Parses an update URL and rejects it unless it targets an allowed HTTPS endpoint.
        /// </summary>
        private static Uri ValidateDownloadUri(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !IsAllowedDownloadUri(uri))
                throw new InvalidOperationException("The update URL is not trusted.");

            return uri;
        }

        /// <summary>
        /// Checks that a URI uses HTTPS on the default port and belongs to an approved update host.
        /// </summary>
        private static bool IsAllowedDownloadUri(Uri uri)
        {
            if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort)
                return false;

            var host = uri.Host;
            return host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
                   || host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase)
                   || host.Equals("infopanel.net", StringComparison.OrdinalIgnoreCase)
                   || host.EndsWith(".infopanel.net", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Identifies HTTP response status codes that require explicit redirect validation.
        /// </summary>
        private static bool IsRedirect(HttpStatusCode statusCode)
        {
            return statusCode is HttpStatusCode.MovedPermanently
                or HttpStatusCode.Redirect
                or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect
                or HttpStatusCode.PermanentRedirect;
        }

        private static string FormatBytes(double bytes)
        {
            return bytes switch
            {
                >= 1_073_741_824 => $"{bytes / 1_073_741_824:F2} GB",
                >= 1_048_576 => $"{bytes / 1_048_576:F1} MB",
                >= 1_024 => $"{bytes / 1_024:F0} KB",
                _ => $"{bytes:F0} B"
            };
        }

        public class DownloadProgressArgs : EventArgs
        {
            public DownloadProgressArgs(int bytesReceived, double totalBytes)
            {
                BytesReceived = bytesReceived;
                TotalBytes = totalBytes;
            }

            public double TotalBytes { get; }

            public double BytesReceived { get; }

            public double PercentComplete => 100 * (BytesReceived / TotalBytes);
        }
    }
}
