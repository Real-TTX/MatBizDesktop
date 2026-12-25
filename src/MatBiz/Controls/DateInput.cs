using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MatBiz.Core.Models;
using MatDesktop;

namespace MatBiz.Controls;

/// <summary>A day in a form: a text field with a calendar beside it. What is typed and is no day is an error at the field and not silently none.</summary>
internal static class DateInput
{
    /// <summary>What a person typed that is no day. The picker takes such a text back as soon as the focus leaves it, so the field would look as if nobody had typed anything.</summary>
    private static readonly AttachedProperty<string?> RejectedProperty = AvaloniaProperty.RegisterAttached<CalendarDatePicker, string?>("Rejected", typeof(DateInput));

    public static CalendarDatePicker New(DateOnly? value = null)
    {
        var pattern = CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern;
        var picker = new CalendarDatePicker
        {
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            SelectedDateFormat = CalendarDatePickerFormat.Short,
            Watermark = T(pattern.Replace('d', 'T').Replace('y', 'J'), pattern.ToUpperInvariant()), // TT.MM.JJJJ
        }.Use(Avalonia.Controls.Primitives.TemplatedControl.BorderBrushProperty, "TextControlBorderBrush"); // the line of the other fields
        picker.DateValidationError += (_, e) => picker.SetValue(RejectedProperty, e.Text);
        picker.PropertyChanged += (_, e) =>
        {
            if (e.Property == CalendarDatePicker.SelectedDateProperty)
            {
                Forget();
            }
        };
        // before the picker reads the text, and never when the text changes: it does that itself after the error
        picker.AddHandler(InputElement.TextInputEvent, (_, _) => Forget(), RoutingStrategies.Tunnel, handledEventsToo: true);
        picker.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Back or Key.Delete || (e.Key is Key.V or Key.X && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta))
            {
                Forget();
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        Set(picker, value);
        return picker;

        void Forget() => picker.ClearValue(RejectedProperty);
    }

    public static void Set(CalendarDatePicker picker, DateOnly? value)
    {
        picker.ClearValue(RejectedProperty);
        picker.SelectedDate = value?.ToDateTime(TimeOnly.MinValue);
    }

    /// <summary>What stands in it, to compare.</summary>
    public static string ShownIn(CalendarDatePicker picker) => picker.GetValue(RejectedProperty) is { } rejected ? rejected : picker.SelectedDate is { } day ? Formats.Date(DateOnly.FromDateTime(day)) : picker.Text ?? "";

    /// <summary>The day; null for an empty field.</summary>
    /// <exception cref="BusinessException">What stands there is none.</exception>
    public static DateOnly? Read(CalendarDatePicker picker, string field) => picker.GetValue(RejectedProperty) is { } rejected
        ? throw new BusinessException(F("„{0}“ ist kein Datum.", "“{0}” is not a date.", rejected), field)
        : picker.SelectedDate is { } day ? DateOnly.FromDateTime(day)
        : string.IsNullOrWhiteSpace(picker.Text) ? null : throw new BusinessException(T("Das ist kein Datum.", "This is not a date."), field);
}
