using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace CrdlGui.Converters;

/// <summary>
/// Maps a boolean verdict onto a colour: green when true, red when false.
/// Verification lines bind their text colour through this so a failed check
/// reads at a glance.
/// </summary>
public sealed class OkFailBrushConverter : IValueConverter
{
    private static readonly Brush OkBrush = CreateFrozen(Color.FromRgb(0x52, 0xC9, 0x7E));
    private static readonly Brush FailBrush = CreateFrozen(Color.FromRgb(0xF0, 0x6A, 0x6A));

    private static Brush CreateFrozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? OkBrush : FailBrush;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
