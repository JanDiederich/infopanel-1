using SkiaSharp;

namespace InfoPanel.Extras
{
    /// <summary>
    /// Holds the paint objects used to draw the analog clock, including the face, ticks, hands, and numbers.
    /// </summary>
    internal sealed class ClockPaint
    {
        internal readonly SKPaint _faceStroke = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
        };
        internal readonly SKPaint _minorTickPaint = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeCap = SKStrokeCap.Round,
        };
        internal readonly SKPaint _majorTickPaint = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeCap = SKStrokeCap.Round,
        };

        internal readonly SKPaint _numberPaint = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };

        internal readonly SKPaint _hourHandPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeCap = SKStrokeCap.Round,
        };
        internal readonly SKPaint _minuteHandPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeCap = SKStrokeCap.Round,
        };
        internal readonly SKPaint _secondHandPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeCap = SKStrokeCap.Round,
        };

        internal readonly SKPaint _centerDotPaint = new()
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };

        internal readonly SKFont _numberFont = new(SKTypeface.Default);

        internal void UpdatePaint(float radius, float lineThickness, AnalogClockColors colors)
        {
            _numberPaint.Color = SKColor.Parse(colors.MajorForeground);
            _centerDotPaint.Color = SKColor.Parse(colors.SecondHand);

            _faceStroke.Color = SKColor.Parse(colors.MajorForeground);
            _faceStroke.StrokeWidth = radius * 0.045f * lineThickness;

            _minorTickPaint.Color = SKColor.Parse(colors.MinorForeground);
            _minorTickPaint.StrokeWidth = radius * 0.035f * lineThickness;

            _majorTickPaint.Color = SKColor.Parse(colors.MajorForeground);
            _majorTickPaint.StrokeWidth = radius * 0.035f * lineThickness;

            _minorTickPaint.Color = SKColor.Parse(colors.MinorForeground);
            _minorTickPaint.StrokeWidth = radius * 0.015f * lineThickness;

            _numberPaint.Color = SKColor.Parse(colors.MajorForeground);

            _numberFont.Size = radius * 0.18f;

            _hourHandPaint.Color = SKColor.Parse(colors.HourHand);
            _hourHandPaint.StrokeWidth = radius * 0.06f * lineThickness;

            _minuteHandPaint.Color = SKColor.Parse(colors.MinuteHand);
            _minuteHandPaint.StrokeWidth = radius * 0.04f * lineThickness;

            _secondHandPaint.Color = SKColor.Parse(colors.SecondHand);
            _secondHandPaint.StrokeWidth = radius * 0.02f * lineThickness;
        }
    }
}
