using System;
using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace FModel.Views.Resources.Converters;

public sealed class GroupDividerVisibilityConverter : IMultiValueConverter
{
    public static readonly GroupDividerVisibilityConverter Instance = new();

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        return values is [var item, IList items, int count] && count > 1 && items.Count > 0 && !ReferenceEquals(item, items[^1])
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
