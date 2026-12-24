using System.Globalization;
using Avalonia.Controls;
using MatBiz.Core.Models;
using MatDesktop;

namespace MatBiz.Controls;

/// <summary>A day in a form: a text field with a calendar beside it. What is typed and is no day is an error at the field and not silently none.</summary>
internal static class DateInput
{
    public static CalendarDatePicker New(DateOnly? value = null)
    {
        var pattern = CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern;
        var picker = new CalendarDatePicker
        {
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            SelectedDateFormat = CalendarDatePickerFormat.Short,
            Watermark = T(pattern.Replace('d', 'T').Replace('y', 'J'), pattern.ToUpperInvariant()), // TT.MM.JJJJ
        }.Use(Avalonia.Controls.Primitives.TemplatedControl.BorderBrushProperty, "TextControlBorderBrush"); // the line of the other fields
        Set(picker, value);
        return picker;
    }

    public static void Set(CalendarDatePicker picker, DateOnly? value) => picker.SelectedDate = value?.ToDateTime(TimeOnly.MinValue);

    /// <summary>What stands in it, to compare.</summary>
    public static string ShownIn(CalendarDatePicker picker) => picker.SelectedDate is { } day ? Formats.Date(DateOnly.FromDateTime(day)) : picker.Text ?? "";

    /// <summary>The day; null for an empty field.</summary>
    /// <exception cref="BusinessException">What stands there is none.</exception>
    public static DateOnly? Read(CalendarDatePicker picker, string field) => picker.SelectedDate is { } day ? DateOnly.FromDateTime(day)
        : string.IsNullOrWhiteSpace(picker.Text) ? null : throw new BusinessException(T("Das ist kein Datum.", "This is not a date."), field);
}
