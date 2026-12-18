using System.Globalization;
using System.ComponentModel;
using System.Diagnostics;
using InfoPanel.Plugins;
using InfoPanel.Plugins.Graphics;
using Serilog;
using SkiaSharp;
using Svg.Skia;

namespace InfoPanel.Extras
{
    /// <summary>
    /// Represents a plugin that provides clock sensors and an analog clock image for custom styling with gauges
    /// and image overlays.
    /// </summary>
    public class ClockPlugin() : BasePlugin("clock-plugin", "Clock",
            "Returns clock sensors and an analog clock image for custom styling with gauges and image overlays."),
        IPluginImageProvider,
        IPluginConfigurable
    {
        /// <summary>
        /// Result of clock synchronization command execution.
        /// </summary>
        private struct RunResult
        {
            public SyncRunResult Result;
            public string? Output;
        }

        private static readonly ILogger Logger = Log.ForContext<ClockPlugin>();

        /// <summary>
        /// Minimum analog clock line thickness range.
        /// </summary>
        private const double LineThicknessMin = 0.2;
        /// <summary>
        /// Maximum analog clock line thickness range.
        /// </summary>
        private const double LineThicknessMax = 3.0;

        private const string LineThicknessKey = "LineThickness";
        private const string SyncClockOnStartupKey = "SyncClockOnStartup";

        /// <summary>
        /// Time in milliseconds to wait for the clock synchronization command to finish before timing out.
        /// If the command does not finish within this time, it will be killed and considered a timeout failure.
        /// </summary>
        private const int SyncClockWaitForFinishMilliseconds = 20_000;

        /// <summary>
        /// The retry delays for synchronizing the clock on startup, in seconds.
        /// The plugin will attempt to synchronize the clock up to 4 times with increasing delays between attempts.
        /// </summary>
        private static readonly TimeSpan[] SyncClockRetryDelays =
        [
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(10),
            TimeSpan.FromSeconds(30),
            TimeSpan.FromMinutes(1),
            TimeSpan.FromMinutes(5),
            TimeSpan.FromMinutes(10)
        ];

        private const string MajorForegroundColorKey = "MajorForegroundColor";
        private const string MinorForegroundColorKey = "MinorForegroundColor";
        private const string HourHandColorKey = "HourHandColor";
        private const string MinuteHandColorKey = "MinuteHandColor";
        private const string SecondHandColorKey = "SecondHandColor";

        private const string SyncCommand = "w32tm";
        private const string SyncParameter = "/resync";

        private readonly object _renderLock = new();
        private readonly ClockPaint _clockPaint = new();
        private readonly AnalogClockColors _analogClockColors = new();

        private readonly PluginSensor _daySensor = new("Day", 0, "");
        private readonly PluginSensor _monthSensor = new("Month", 0, "");
        private readonly PluginSensor _yearSensor = new("Year", 0, "");

        private readonly PluginSensor _12hourSensor = new("12 Hour", 0, "");
        private readonly PluginSensor _24hourSensor = new("24 Hour", 0, "");
        private readonly PluginSensor _minuteSensor = new("Minute", 0, "");
        private readonly PluginSensor _secondSensor = new("Second", 0, "");

        private readonly PluginText _analogClockSensor =
            new("analog-clock", "Analog Clock", "plugin-image://clock-plugin/analog-clock");

        private readonly PluginSensor _pmSensor = new("PM", 0, "");

        private const string AnalogClockImageId = "analog-clock";
        private IPluginImageWriter? _analogClockImageWriter;
        private SKBitmap? _cachedClockFace;
        private ClockFaceCacheKey? _cachedClockFaceKey;
        private double _lineThickness = 1.0;
        private bool _syncClockOnStartup;
        private bool _startupSyncAttempted;
        private bool _startupWindowOpen = true;

        private enum StartupSyncState
        {
            FinishedWithSuccess,
            FinishedWithFailure,
        }
        private StartupSyncState? _startupSyncState;

        private readonly record struct ClockFaceCacheKey(
            int Width,
            int Height,
            float LineThickness,
            string MajorForeground,
            string MinorForeground,
            string HourHand,
            string MinuteHand,
            string SecondHand);

        public IReadOnlyList<PluginImageDescriptor> ImageDescriptors { get; } =
        [
            new PluginImageDescriptor(AnalogClockImageId, "Analog Clock", 512, 512)
        ];

        public override string? ConfigFilePath => null;
        public override TimeSpan UpdateInterval => TimeSpan.FromSeconds(0);

        public IReadOnlyList<PluginConfigProperty> ConfigProperties =>
        [
            new()
            {
                Key = LineThicknessKey,
                DisplayName = "Line Thickness",
                Description = "Scales the thickness of the analog clock ring, ticks, and hands.",
                Type = PluginConfigType.Double,
                Value = _lineThickness,
                MinValue = LineThicknessMin,
                MaxValue = LineThicknessMax,
                Step = 0.1
            },
            new()
            {
                Key = SyncClockOnStartupKey,
                DisplayName = "Sync Clock On Startup",
                Description =
                    "Synchronizes system time once when the plugin starts using the operating system method."
                    + " Requires administrator rights.",
                Type = PluginConfigType.Boolean,
                Value = _syncClockOnStartup
            },
            new()
            {
                Key = MajorForegroundColorKey,
                DisplayName = "Major Foreground Color",
                Description = "Color of the analog clock ring and major tick marks.",
                Type = PluginConfigType.String,
                Value = _analogClockColors.MajorForeground
            },
            new()
            {
                Key = MinorForegroundColorKey,
                DisplayName = "Minor Foreground Color",
                Description = "Color of the analog clock minor tick marks.",
                Type = PluginConfigType.String,
                Value = _analogClockColors.MinorForeground
            },
            new()
            {
                Key = HourHandColorKey,
                DisplayName = "Hour Hand Color",
                Description = "Color of the analog clock hour hand.",
                Type = PluginConfigType.String,
                Value = _analogClockColors.HourHand
            },
            new()
            {
                Key = MinuteHandColorKey,
                DisplayName = "Minute Hand Color",
                Description = "Color of the analog clock minute hand.",
                Type = PluginConfigType.String,
                Value = _analogClockColors.MinuteHand
            },
            new()
            {
                Key = SecondHandColorKey,
                DisplayName = "Second Hand Color",
                Description = "Color of the analog clock second hand.",
                Type = PluginConfigType.String,
                Value = _analogClockColors.SecondHand
            }
        ];

        public void ApplyConfig(string key, object? value)
        {
            var startSync = false;
            lock (_renderLock)
            {
                switch (key)
                {
                    case LineThicknessKey:
                    {
                        var parsed = value switch
                        {
                            double d => d,
                            float f => f,
                            decimal m => (double)m,
                            int i => i,
                            long l => l,
                            _ => double.TryParse(value?.ToString(), CultureInfo.InvariantCulture, out var fallback)
                                ? fallback
                                : _lineThickness
                        };
                        _lineThickness = Math.Clamp(parsed, LineThicknessMin, LineThicknessMax);
                    }
                        break;
                    case SyncClockOnStartupKey:
                    {
                        _syncClockOnStartup = value switch
                        {
                            bool b => b,
                            _ => bool.TryParse(value?.ToString(), out var parsed) && parsed
                        };
                        startSync = true;
                    }
                        break;
                    default:
                        ApplyAnalogClockColor(key, value);
                        break;
                }
            }

            if (startSync)
            {
                _ = TrySyncClockOnStartup();
            }
        }

        private void ApplyAnalogClockColor(string key, object? value)
        {
            var color = value?.ToString();
            if (!SKColor.TryParse(color, out _))
            {
                Logger.Warning("Clock config '{ConfigKey}' has invalid color value '{RawValue}'.", key, value);
                return;
            }

            switch (key)
            {
                case MajorForegroundColorKey:
                    _analogClockColors.MajorForeground = color!;
                    break;
                case MinorForegroundColorKey:
                    _analogClockColors.MinorForeground = color!;
                    break;
                case HourHandColorKey:
                    _analogClockColors.HourHand = color!;
                    break;
                case MinuteHandColorKey:
                    _analogClockColors.MinuteHand = color!;
                    break;
                case SecondHandColorKey:
                    _analogClockColors.SecondHand = color!;
                    break;
            }
        }

        public override void Initialize()
        {
            lock (_renderLock)
            {
                _startupSyncAttempted = false;
                _startupWindowOpen = true;
            }

            _ = TrySyncClockOnStartup();
        }

        public override void Load(List<IPluginContainer> containers)
        {
            PluginContainer container = new("Clock");
            container.Entries.Add(_daySensor);
            container.Entries.Add(_monthSensor);
            container.Entries.Add(_yearSensor);
            container.Entries.Add(_12hourSensor);
            container.Entries.Add(_24hourSensor);
            container.Entries.Add(_minuteSensor);
            container.Entries.Add(_secondSensor);
            container.Entries.Add(_pmSensor);
            containers.Add(container);
        }

        public override void Close()
        {
            lock (_renderLock)
            {
                _analogClockImageWriter = null;
                DisposeCachedClockFace();
            }
        }

        private async Task TrySyncClockOnStartup()
        {
            lock (_renderLock)
            {
                if (_startupSyncAttempted || !_syncClockOnStartup || !_startupWindowOpen)
                {
                    return;
                }

                _startupSyncAttempted = true;
            }

            try
            {
                for (var retry = 0; retry < SyncClockRetryDelays.Length; retry++)
                {
                    var run = await Task.Run(TryRunSyncCommand);

                    if (run.Result == SyncRunResult.Success)
                    {
                        Logger.Information("Clock startup sync completed successfully via {FileName} {Arguments}. Message={Message}",
                            SyncCommand, SyncParameter, run.Output?.Trim());
                        lock (_renderLock)
                        {
                            _startupSyncState = StartupSyncState.FinishedWithSuccess;
                        }
                        return;
                    }

                    if (run.Result == SyncRunResult.CommandMissing)
                    {
                        Logger.Debug("Clock startup sync command not available: {FileName} {Arguments}",
                            SyncCommand, SyncParameter);
                        break;
                    }

                    if (retry == SyncClockRetryDelays.Length - 1)
                    {
                        LogSyncFailure(run);
                        break;
                    }

                    TimeSpan backoffTime = SyncClockRetryDelays[retry];
                    Logger.Warning(
                        "Clock startup sync attempt {Attempt}/{MaxAttempts} failed for {FileName} {Arguments}. Retrying in {BackoffTime}.",
                        retry + 1,
                        SyncClockRetryDelays.Length,
                        SyncCommand,
                        SyncParameter,
                        backoffTime);

                    await Task.Delay(backoffTime);
                }
            }
            catch (Exception ex)
            {
                Logger.Warning(ex, "Clock startup sync failed unexpectedly.");
            }
            lock (_renderLock)
            {
                _startupSyncState = StartupSyncState.FinishedWithFailure;
            }
        }

        private static void LogSyncFailure(RunResult result)
        {
            switch (result.Result)
            {
                case SyncRunResult.Timeout:
                    Logger.Warning("Clock startup sync timed out for {FileName} {Arguments}.",
                        SyncCommand, SyncParameter);
                    break;
                case SyncRunResult.Failed:
                    Logger.Warning(
                        "Clock startup sync failed after all retry attempts for {FileName} {Arguments} (likely missing elevated rights). Message={Message}.",
                        SyncCommand, SyncParameter, result.Output?.Trim());
                    break;
                default:
                    Logger.Error("Clock startup sync failed for {FileName} {Arguments} with unknown result: {Result}.",
                        SyncCommand, SyncParameter, result);
                        break;
            }
        }

        private enum SyncRunResult
        {
            Success,
            Failed,
            CommandMissing,
            Timeout
        }

        private static RunResult TryRunSyncCommand()
        {
            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = SyncCommand,
                    Arguments = SyncParameter,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                };

                using var process = Process.Start(startInfo);
                if (process == null)
                {
                    return new RunResult { Result = SyncRunResult.Failed, Output = null };
                }

                process.WaitForExit(SyncClockWaitForFinishMilliseconds);
                if (!process.HasExited)
                {
                    try
                    {
                        process.Kill(true);
                    }
                    catch { /* Ignored. */ }

                    return new RunResult { Result = SyncRunResult.Timeout, Output = null };
                }

                var stderr = process.StandardError.ReadToEnd();
                var stdout = process.StandardOutput.ReadToEnd();
                var output = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
                return process.ExitCode == 0
                    ? new RunResult { Result = SyncRunResult.Success, Output = output }
                    : new RunResult { Result = SyncRunResult.Failed, Output = output };
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode is 2 or 3)
            {
                var output = ex.Message;
                return new RunResult { Result = SyncRunResult.CommandMissing, Output = output };
            }
            catch (Exception ex)
            {
                var output = ex.Message;
                return new RunResult { Result = SyncRunResult.Failed, Output = output };
            }
        }

        public override void Update()
        {
            lock (_renderLock)
            {
                _startupWindowOpen = false;
            }

            var now = DateTime.Now;

            _daySensor.Value = now.Day;
            _monthSensor.Value = now.Month;
            _yearSensor.Value = now.Year;

            _12hourSensor.Value = now.Hour % 12 == 0 ? 12 : now.Hour % 12; // Convert to 12-hour format
            _24hourSensor.Value = now.Hour;
            _minuteSensor.Value = now.Minute;
            _secondSensor.Value = now.Second;

            _pmSensor.Value = now.Hour >= 12 ? 1 : 0; // 1 for PM, 0 for AM
            _analogClockSensor.Value = $"plugin-image://{Id}/{AnalogClockImageId}";

            DrawAnalogClock(now);
        }

        public override Task UpdateAsync(CancellationToken cancellationToken)
        {
            throw new NotImplementedException();
        }

        public void OnImageBuffersReady(IReadOnlyDictionary<string, IPluginImageWriter> writers)
        {
            writers.TryGetValue(AnalogClockImageId, out var writer);
            lock (_renderLock)
            {
                if (!ReferenceEquals(_analogClockImageWriter, writer))
                {
                    DisposeCachedClockFace();
                    _analogClockImageWriter = writer;
                }
            }
        }

        private const string ClockDesyncResourceName =
            "InfoPanel.Extras.resources.ClockDesync.svg";

        private static readonly Lazy<SKPicture?> ClockDesyncPicture =
            new(LoadClockDesyncPicture, LazyThreadSafetyMode.ExecutionAndPublication);

        private static SKPicture? LoadClockDesyncPicture()
        {
            var assembly = typeof(ClockPlugin).Assembly;
            var resourceNames = assembly.GetManifestResourceNames();
            Logger.Debug("Loading clock resource from {AssemblyPath}; manifest resources: {@ResourceNames}",
                assembly.Location, resourceNames);
            using var stream = assembly.GetManifestResourceStream(ClockDesyncResourceName);
            if (stream == null)
            {
                Logger.Error("{ResourceName} embedded resource not found in assembly {AssemblyName}.",
                    ClockDesyncResourceName, assembly.FullName);
                return null;
            }

            try
            {
                using var svg = new SKSvg();
                using var reader = new StreamReader(stream);
                svg.FromSvg(reader.ReadToEnd());
                if (svg.Picture is not { } picture)
                {
                    return null;
                }

                /* Serialize and deserialize the SKPicture to ensure it is fully loaded and independent of the
                 SKSvg instance. Throw away the SKSvg, it's not needed later. */
                using var serializedPicture = picture.Serialize();
                return SKPicture.Deserialize(serializedPicture);
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Failed to load {LogicName} SVG from embedded resource.",
                    ClockDesyncResourceName);
            }

            return null;
        }

        private void DrawAnalogClock(DateTime now)
        {
            IPluginImageWriter? writer;
            int width;
            int height;
            bool showSyncIndicator;
            lock (_renderLock)
            {
                writer = _analogClockImageWriter;
                if (writer == null)
                {
                    return;
                }

                width = writer.Bitmap.Width;
                height = writer.Bitmap.Height;
                showSyncIndicator = _syncClockOnStartup
                                    && _startupSyncState != StartupSyncState.FinishedWithSuccess
                                    && (_startupSyncState == StartupSyncState.FinishedWithFailure
                                        || now.Second % 2 == 0);
            }

            var syncPicture = showSyncIndicator ? ClockDesyncPicture.Value : null;
            var syncOverlayLeft = 0;
            var syncOverlayTop = 0;
            var syncOverlay = syncPicture == null
                ? null
                : CreateSyncIndicatorOverlay(syncPicture, width, height, out syncOverlayLeft, out syncOverlayTop);

            try
            {
                lock (_renderLock)
                {
                    if (!ReferenceEquals(_analogClockImageWriter, writer))
                    {
                        return;
                    }

                    var bitmap = writer.Bitmap;
                    if (bitmap.Width != width || bitmap.Height != height)
                    {
                        return;
                    }

                    using var canvas = new SKCanvas(bitmap);
                    canvas.Clear(SKColors.Transparent);

                    var cx = width / 2f;
                    var cy = height / 2f;
                    var radius = MathF.Min(width, height) * 0.46f;

                    var cacheKey = new ClockFaceCacheKey(width, height, (float)_lineThickness,
                        _analogClockColors.MajorForeground, _analogClockColors.MinorForeground,
                        _analogClockColors.HourHand, _analogClockColors.MinuteHand, _analogClockColors.SecondHand);
                    EnsureClockFaceCache(bitmap, cacheKey, cx, cy, radius);
                    canvas.DrawBitmap(_cachedClockFace!, 0, 0);

                    if (syncOverlay != null)
                    {
                        canvas.DrawBitmap(syncOverlay, syncOverlayLeft, syncOverlayTop);
                    }

                    var center = new SKPoint(cx, cy);

                    var second = now.Second; // + (now.Millisecond / 1000f);
                    var minute = now.Minute + (second / 60f);
                    var hour = (now.Hour % 12) + (minute / 60f);

                    DrawHand(canvas, center, GetHandEndpoint(center, radius * 0.55f, (hour * 30f) - 90f),
                        _clockPaint._hourHandPaint);
                    DrawHand(canvas, center, GetHandEndpoint(center, radius * 0.75f, (minute * 6f) - 90f),
                        _clockPaint._minuteHandPaint);
                    DrawHand(canvas, center, GetHandEndpoint(center, radius * 0.82f, (second * 6f) - 90f),
                        _clockPaint._secondHandPaint);

                    writer.Invalidate();
                }
            }
            finally
            {
                syncOverlay?.Dispose();
            }
        }

        private static SKBitmap? CreateSyncIndicatorOverlay(SKPicture picture, int width, int height,
            out int left, out int top)
        {
            var svgBounds = picture.CullRect;
            var minImageSize = Math.Min(width, height);
            // Scale the SVG to fit within 1 / 6th of the minimum image size.
            var targetSvgSize = minImageSize / 6f;
            var maxSvgSize = Math.Max(svgBounds.Width, svgBounds.Height);

            var scale = targetSvgSize / maxSvgSize;
            var matrix = SKMatrix.CreateScale(scale, scale);
            var center = new SKPoint(width / 2f, height / 2f);
            var radius = minImageSize * 0.46f;
            var syncMissingEndpoint = GetHandEndpoint(center, radius * 0.5f, 0f);
            matrix = SKMatrix.Concat(matrix,
                SKMatrix.CreateTranslation(syncMissingEndpoint.X - minImageSize / 24f,
                    syncMissingEndpoint.Y
                ));

            var mappedBounds = matrix.MapRect(svgBounds);
            left = Math.Max(0, (int)MathF.Floor(mappedBounds.Left));
            top = Math.Max(0, (int)MathF.Floor(mappedBounds.Top));
            var right = Math.Min(width, (int)MathF.Ceiling(mappedBounds.Right));
            var bottom = Math.Min(height, (int)MathF.Ceiling(mappedBounds.Bottom));
            if (right <= left || bottom <= top)
            {
                return null;
            }

            var overlay = new SKBitmap(right - left, bottom - top, SKColorType.Rgba8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(overlay))
            {
                canvas.Clear(SKColors.Transparent);
                canvas.Translate(-left, -top);
                canvas.DrawPicture(picture, in matrix);
            }

            return overlay;
        }

        private void EnsureClockFaceCache(SKBitmap targetBitmap, ClockFaceCacheKey cacheKey,
            float cx, float cy, float radius)
        {
            if (_cachedClockFace != null && _cachedClockFaceKey == cacheKey)
            {
                return;
            }

            _clockPaint.UpdatePaint(radius, cacheKey.LineThickness, _analogClockColors);

            var newClockFace = new SKBitmap(targetBitmap.Info);
            using (var canvas = new SKCanvas(newClockFace))
            {
                canvas.Clear(SKColors.Transparent);
                canvas.DrawCircle(cx, cy, radius, _clockPaint._faceStroke);
                Draw60Ticks(canvas, cx, cy, radius);
                Draw12HourMarks(canvas, cx, cy, radius);

                canvas.DrawCircle(cx, cy, radius * 0.045f, _clockPaint._centerDotPaint);
            }

            DisposeCachedClockFace();
            _cachedClockFace = newClockFace;
            _cachedClockFaceKey = cacheKey;
        }

        private void DisposeCachedClockFace()
        {
            _cachedClockFace?.Dispose();
            _cachedClockFace = null;
            _cachedClockFaceKey = null;
        }

        private void Draw60Ticks(SKCanvas canvas, float cx, float cy, float radius)
        {
            for (var i = 0; i < 60; i++)
            {
                var angleDegrees = (i * 6f) - 90f;
                var angleRadians = angleDegrees * (MathF.PI / 180f);
                var tickPaint = i % 5 == 0 ? _clockPaint._majorTickPaint : _clockPaint._minorTickPaint;
                var outer = radius * 0.97f;
                var inner = i % 5 == 0 ? radius * 0.84f : radius * 0.9f;

                var x1 = cx + MathF.Cos(angleRadians) * inner;
                var y1 = cy + MathF.Sin(angleRadians) * inner;
                var x2 = cx + MathF.Cos(angleRadians) * outer;
                var y2 = cy + MathF.Sin(angleRadians) * outer;
                canvas.DrawLine(x1, y1, x2, y2, tickPaint);
            }
        }

        private void Draw12HourMarks(SKCanvas canvas, float cx, float cy, float radius)
        {
            var numberMetrics = _clockPaint._numberFont.Metrics;
            var textCenterOffsetY = (numberMetrics.Ascent + numberMetrics.Descent) / 2f;
            for (var hourMark = 1; hourMark <= 12; hourMark++)
            {
                var angleDegrees = (hourMark * 30f) - 90f;
                var angleRadians = angleDegrees * (MathF.PI / 180f);
                var textRadius = radius * 0.7f;
                var tx = cx + MathF.Cos(angleRadians) * textRadius;
                var ty = cy + MathF.Sin(angleRadians) * textRadius - textCenterOffsetY;

                canvas.DrawText(hourMark.ToString(), tx, ty, SKTextAlign.Center, _clockPaint._numberFont,
                    _clockPaint._numberPaint);
            }
        }

        private static SKPoint GetHandEndpoint(SKPoint center, float length, float angleDegrees)
        {
            var angleRadians = angleDegrees * (MathF.PI / 180f);
            return new SKPoint(
                center.X + MathF.Cos(angleRadians) * length,
                center.Y + MathF.Sin(angleRadians) * length);
        }

        private static void DrawHand(SKCanvas canvas, SKPoint center, SKPoint endpoint, SKPaint paint)
        {
            canvas.DrawLine(center, endpoint, paint);
        }
    }
}