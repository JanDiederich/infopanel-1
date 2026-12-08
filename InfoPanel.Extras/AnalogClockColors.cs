namespace InfoPanel.Extras
{
    /// <summary>
    /// Holds the colors used for the analog clock, including the face, ticks, hands, and numbers.
    /// </summary>
    internal sealed class AnalogClockColors
    {
        internal string MajorForeground { get; set; } = "#FFF0F0F0";
        internal string MinorForeground { get; set; } = "#DCD2D2D2";
        internal string HourHand { get; set; } = "#FFF5F5F5";
        internal string MinuteHand { get; set; } = "#FFEBEBEB";
        internal string SecondHand { get; set; } = "#FFFF5757";
    }
}
