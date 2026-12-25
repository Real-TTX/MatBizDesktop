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

    /// <summary>The field inside the picker: the picker itself says nothing of what is typed until the focus leaves it or Enter is pressed.</summary>
    private static readonly AttachedProperty<TextBox?> BoxProperty = AvaloniaProperty.RegisterAttached<CalendarDatePicker, TextBox?>("Box", typeof(DateInput));

    public static CalendarDatePicker New(DateOnly? value = null)
    {
        var pattern = CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern;
        var picker = new CalendarDatePicker
        {
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            SelectedDateFormat = CalendarDatePickerFormat.Short,
            Watermark = T(pattern.Replace('d', 'T').Replace('y', 'J'), pattern.ToUpperInvariant()), // TT.MM.JJJJ
        }.Use(Avalonia.Controls.Primitives.TemplatedControl.BorderBrushProperty, "TextControlBorderBrush"); // the line of the other fields
        picker.TemplateApplied += (_, e) => picker.SetValue(BoxProperty, e.NameScope.Find<TextBox>("PART_TextBox"));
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
        picker.SelectedDate = value?.ToDateTime(TimeOnly.MinValue);
        return picker;

        void Forget() => picker.ClearValue(RejectedProperty);
    }

    /// <summary>What stands in it, to compare; also a day that is still being typed.</summary>
    public static string ShownIn(CalendarDatePicker picker) => picker.GetValue(RejectedProperty) is { } rejected ? rejected
        : TypedIn(picker) is { } typed ? DayOf(typed) is { } day ? Formats.Date(day) : typed.Trim()
        : picker.SelectedDate is { } chosen ? Formats.Date(DateOnly.FromDateTime(chosen)) : "";

    /// <summary>The day that stands in it now, for what a page works out while somebody types; null: none, or none yet.</summary>
    public static DateOnly? Peek(CalendarDatePicker picker) => DayOf(ShownIn(picker));

    /// <summary>The day for saving; null for an empty field. What the picker took back is told once: from then on counts what stands in the field.</summary>
    /// <exception cref="BusinessException">What stands there is none.</exception>
    public static DateOnly? Read(CalendarDatePicker picker, string field)
    {
        var rejected = picker.GetValue(RejectedProperty);
        picker.ClearValue(RejectedProperty);
        if (rejected is not null)
        {
            throw NoDay(rejected);
        }

        return TypedIn(picker) is { } typed ? typed.Trim().Length == 0 ? null : DayOf(typed) ?? throw NoDay(typed.Trim())
            : picker.SelectedDate is { } day ? DateOnly.FromDateTime(day) : null;

        BusinessException NoDay(string text) => new(F("„{0}“ ist kein Datum.", "“{0}” is not a date.", text), field);
    }

    /// <summary>The text of the field where it counts more than the day of the picker: somebody is in it, or the picker has no day. Else null: the field follows a chosen day a moment later.</summary>
    private static string? TypedIn(CalendarDatePicker picker) => picker.GetValue(BoxProperty) is { } box && (box.IsFocused || picker.SelectedDate is null) ? box.Text ?? "" : null;

    private static DateOnly? DayOf(string text) => DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.None, out var day) ? DateOnly.FromDateTime(day) : null;
}
