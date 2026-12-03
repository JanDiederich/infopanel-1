using System.Globalization;
using InfoPanel.Plugins;
using InfoPanel.Plugins.Graphics;
using SkiaSharp;

namespace InfoPanel.Extras
{
    public class ClockPlugin() : BasePlugin("clock-plugin", "Clock",
        "Returns clock sensors and an analog clock image for custom styling with gauges and image overlays."),
        IPluginImageProvider,
        IPluginConfigurable
    {
        private const double LineThicknessMin = 0.2;
        private const double LineThicknessMax = 3.0;

        private static SKPaint _faceStroke;
        private static SKPaint _minorTickPaint;
        private static SKPaint _majorTickPaint;
        private static readonly SKPaint _numberPaint = new()
        {
            Color = new SKColor(250, 250, 250, 255),
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };
        private static SKFont _numberFont;
        private static SKPaint _hourHandPaint;
        private static SKPaint _minuteHandPaint;
        private static SKPaint _secondHandPaint;
        private static readonly SKPaint _centerDotPaint = new()
        {
            Color = new SKColor(255, 87, 87, 255),
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };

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
        private double _lineThickness = 1.0;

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
                Key = "LineThickness",
                DisplayName = "Line Thickness",
                Description = "Scales the thickness of the analog clock ring, ticks, and hands.",
                Type = PluginConfigType.Double,
                Value = _lineThickness,
                MinValue = LineThicknessMin,
                MaxValue = LineThicknessMax,
                Step = 0.1
            }
        ];

        public void ApplyConfig(string key, object? value)
        {
            if (key != "LineThickness")
            {
                return;
            }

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

        public override void Initialize()
        {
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
        }

        public override void Update()
        {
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
            _analogClockImageWriter = writer;
        }

        private void DrawAnalogClock(DateTime now)
        {
            var writer = _analogClockImageWriter;
            if (writer == null)
            {
                return;
            }

            var bitmap = writer.Bitmap;
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.Transparent);

            var width = bitmap.Width;
            var height = bitmap.Height;
            var cx = width / 2f;
            var cy = height / 2f;
            var radius = MathF.Min(width, height) * 0.46f;

            InitPaint(radius, (float)_lineThickness);

            canvas.DrawCircle(cx, cy, radius, _faceStroke);

            Draw60Ticks(canvas, cx, cy, radius);
            Draw12HourMarks(canvas, cx, cy, radius);

            var second = now.Second; // + (now.Millisecond / 1000f);
            var minute = now.Minute + (second / 60f);
            var hour = (now.Hour % 12) + (minute / 60f);

            DrawHand(canvas, cx, cy, radius * 0.55f, (hour * 30f) - 90f, _hourHandPaint);
            DrawHand(canvas, cx, cy, radius * 0.75f, (minute * 6f) - 90f, _minuteHandPaint);
            DrawHand(canvas, cx, cy, radius * 0.82f, (second * 6f) - 90f, _secondHandPaint);

            canvas.DrawCircle(cx, cy, radius * 0.045f, _centerDotPaint);
            writer.Invalidate();
        }

        private static void Draw60Ticks(SKCanvas canvas, float cx, float cy, float radius)
        {
            for (var i = 0; i < 60; i++)
            {
                var angleDegrees = (i * 6f) - 90f;
                var angleRadians = angleDegrees * (MathF.PI / 180f);
                var tickPaint = i % 5 == 0 ? _majorTickPaint : _minorTickPaint;
                var outer = radius * 0.97f;
                var inner = i % 5 == 0 ? radius * 0.84f : radius * 0.9f;

                var x1 = cx + MathF.Cos(angleRadians) * inner;
                var y1 = cy + MathF.Sin(angleRadians) * inner;
                var x2 = cx + MathF.Cos(angleRadians) * outer;
                var y2 = cy + MathF.Sin(angleRadians) * outer;
                canvas.DrawLine(x1, y1, x2, y2, tickPaint);
            }
        }

        private static void Draw12HourMarks(SKCanvas canvas, float cx, float cy, float radius)
        {
            var numberMetrics = _numberFont.Metrics;
            var textCenterOffsetY = (numberMetrics.Ascent + numberMetrics.Descent) / 2f;
            for (var hourMark = 1; hourMark <= 12; hourMark++)
            {
                var angleDegrees = (hourMark * 30f) - 90f;
                var angleRadians = angleDegrees * (MathF.PI / 180f);
                var textRadius = radius * 0.7f;
                var tx = cx + MathF.Cos(angleRadians) * textRadius;
                var ty = cy + MathF.Sin(angleRadians) * textRadius - textCenterOffsetY;

                canvas.DrawText(hourMark.ToString(), tx, ty, SKTextAlign.Center, _numberFont, _numberPaint);
            }
        }

        private static void InitPaint(float radius, float lineThickness)
        {
            _faceStroke = new SKPaint
            {
                Color = new SKColor(240, 240, 240, 255),
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = radius * 0.045f * lineThickness
            };

            _majorTickPaint = new SKPaint
            {
                Color = new SKColor(240, 240, 240, 255),
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeCap = SKStrokeCap.Round,
                StrokeWidth = radius * 0.035f * lineThickness
            };
            _minorTickPaint = new SKPaint
            {
                Color = new SKColor(210, 210, 210, 220),
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeCap = SKStrokeCap.Round,
                StrokeWidth = radius * 0.015f * lineThickness
            };

            _numberFont = new SKFont(SKTypeface.Default, radius * 0.18f);
            _hourHandPaint = new SKPaint
            {
                Color = new SKColor(245, 245, 245, 255),
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeCap = SKStrokeCap.Round,
                StrokeWidth = radius * 0.06f * lineThickness
            };
            _minuteHandPaint = new SKPaint
            {
                Color = new SKColor(235, 235, 235, 255),
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeCap = SKStrokeCap.Round,
                StrokeWidth = radius * 0.04f * lineThickness
            };
            _secondHandPaint = new SKPaint
            {
                Color = new SKColor(255, 87, 87, 255),
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeCap = SKStrokeCap.Round,
                StrokeWidth = radius * 0.02f * lineThickness
            };
        }

        private static void DrawHand(SKCanvas canvas, float cx, float cy, float length, float angleDegrees, SKPaint paint)
        {
            var angleRadians = angleDegrees * (MathF.PI / 180f);
            var x = cx + MathF.Cos(angleRadians) * length;
            var y = cy + MathF.Sin(angleRadians) * length;
            canvas.DrawLine(cx, cy, x, y, paint);
        }
    }
}
