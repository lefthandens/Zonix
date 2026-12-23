using System.Globalization;
using System.Windows.Data;

namespace Zonix.Controls;

/// <summary>Lets a group of radio buttons share one value: each is checked when the value equals its parameter.</summary>
public sealed class EqualsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Equals(value, parameter);

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? parameter : Binding.DoNothing;
}