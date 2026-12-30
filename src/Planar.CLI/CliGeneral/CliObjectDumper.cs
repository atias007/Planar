using Planar.API.Common;
using Planar.Common;
using Spectre.Console;
using Spectre.Console.Rendering;
using System;
using System.Collections;
using System.Globalization;
using System.Linq;
using System.Reflection;
using static System.Net.Mime.MediaTypeNames;

namespace Planar.CLI.CliGeneral;

internal static class CliObjectDumper
{
    public static void Dump(IAnsiConsole console, CliDumpObject dumpObject)
    {
        var obj = dumpObject.Object;
        if (obj == null) { return; }

        var type = obj.GetType();
        if (type == typeof(string))
        {
            console.WriteLine(Convert.ToString(obj) ?? string.Empty);
            return;
        }

        if (obj is IEnumerable arr)
        {
            foreach (var item in arr)
            {
                var dumpItem = new CliDumpObject(item);
                Dump(console, dumpItem);
            }

            return;
        }

        var table = GetRenderedTable(obj);
        console.Write(table);
    }

    public static Renderable GetRenderedTable(object? obj)
    {
        if (obj == null) { return new Markup(string.Empty); }

        var type = obj.GetType();
        var properties = type.GetProperties().OrderBy(p => p.Name);
        var table = new Table();
        table.AddColumns("Name", "Value");
        foreach (var p in properties)
        {
            var value = p.GetValue(obj);
            var r1 = GetRenderedMarkupName(p);
            if (r1 == null) { continue; }
            var r2 = GetRenderedMarkupValue(value, p);
            table.AddRow(r1, r2);
        }

        table.HideHeaders();
        return table;
    }

    private static Markup? GetRenderedMarkupName(PropertyInfo propertyInfo)
    {
        var attr = propertyInfo.GetCustomAttribute<DisplayFormatAttribute>();
        if (attr?.Hide ?? false) { return null; }

        var display = string.IsNullOrWhiteSpace(attr?.DisplayName) ? propertyInfo.Name.SplitWords() : attr.DisplayName;

        var color = "grey74";

        if (attr?.SpecialFormat == SpecialFormat.Warning)
        {
            color = CliFormat.WarningColor;
        }
        else if (attr?.SpecialFormat == SpecialFormat.Error)
        {
            color = CliFormat.ErrorColor; 
        }

        return new Markup($"[{color}]{display}[/]");
    }

    private static IRenderable GetRenderedMarkupValue(object? value, PropertyInfo propertyInfo)
    {
        if (value == null)
        {
            return new Markup("[lightskyblue1][[null]][/]");
        }

        var vt = propertyInfo.PropertyType;

        if (typeof(IDictionary).IsAssignableFrom(vt))
        {
            var dict = (IDictionary)value;
            if (dict.Count == 0)
            {
                return new Markup("[lightskyblue1][[empty]][/]");
            }

            var table = new Table();
            table.AddColumns("key", "value");
            foreach (var item in dict.Keys)
            {
                var d_key = Convert.ToString(item) ?? string.Empty;
                var d_value = Convert.ToString(dict[item]) ?? string.Empty;
                table.AddRow(d_key, d_value);
            }

            return table;
        }

        if (vt != typeof(string) && typeof(IEnumerable).IsAssignableFrom(vt))
        {
            var list = (IEnumerable)value;
            var table = new Table();
            table.AddColumns("child item");

            var counter = 0;
            foreach (var item in list)
            {
                counter++;
                var d_value = Convert.ToString(item) ?? string.Empty;
                table.AddRow(d_value);
            }

            if (counter == 0)
            {
                table.AddRow("[lightskyblue1][[empty]][/]");
            }

            table.HideHeaders();
            return table;
        }

        var text = GetRenderedString(value, propertyInfo);
        return new Markup(text);
    }

    private readonly static Type[] simpleTypes = { typeof(byte), typeof(byte?), typeof(int), typeof(uint), typeof(ushort), typeof(ulong), typeof(int?), typeof(short), typeof(short?), typeof(byte), typeof(byte?), typeof(long), typeof(bool), typeof(bool?) };
    private readonly static Type[] dateTypes = { typeof(DateTime), typeof(DateTime?) };
    private readonly static Type[] timeSpanTypes = { typeof(TimeSpan), typeof(TimeSpan?) };

#pragma warning disable S3776 // Cognitive Complexity of methods should not be too high

    private static string GetRenderedString(object value, PropertyInfo propertyInfo)
#pragma warning restore S3776 // Cognitive Complexity of methods should not be too high
    {
        var vt = propertyInfo.PropertyType;
        var attr = propertyInfo.GetCustomAttribute<DisplayFormatAttribute>();
        var specialFormat = attr == null ? SpecialFormat.None : attr.SpecialFormat;

        if (vt.IsEnum)
        {
            var text = value.ToString();
            return $"{text.EscapeMarkup()}";
        }

        if (vt == typeof(string))
        {
            var text = value.ToString();
            if (attr?.MaximumChars > 0 && text?.Length > attr?.MaximumChars)
            {
                text = string.Concat(text.AsSpan(0, attr.MaximumChars), $"\r\n…\r\n(this property display only top {attr?.MaximumChars:N0} characters)");
            }

            if (specialFormat == SpecialFormat.Log)
            {
                return CliFormat.GetLogMarkup(text) ?? string.Empty;
            }

            return $"{text.EscapeMarkup()}";
        }

        // check for DisplayFormatAttribute
        if (attr != null && value is IFormattable formattable)
        {
            if (specialFormat == SpecialFormat.Duration)
            {
                return $"{CliTableFormat.FromatDuration((int)value)}";
            }

            return formattable.ToString(attr.Format, CultureInfo.CurrentCulture).EscapeMarkup();
        }

        if (simpleTypes.Contains(vt))
        {
            return $"{value}";
        }

        if (dateTypes.Contains(vt))
        {
            var dtValue = Convert.ToDateTime(value);
            return $"{CliTableFormat.FormatDateTime(dtValue)}";
        }

        if (timeSpanTypes.Contains(vt))
        {
            var tsValue = (TimeSpan)value;
            return $"{CliTableFormat.FormatTimeSpan(tsValue)}";
        }

        return "[red]not supported[/]";
    }
}