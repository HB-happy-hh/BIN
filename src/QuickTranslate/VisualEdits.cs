using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Xml.Linq;

namespace QuickTranslate;

// Never instantiate XAML from the working tree. Only apply visual values to the
// controls created by the compiled application. Events, bindings and input stay live.
internal static class VisualEdits
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    internal static void Plan(Window? window, XElement previous, XElement next, List<Action> edits)
    {
        static object Identity(XElement node) =>
            (node.Name, (string?)node.Attribute(X+"Name"), (string?)node.Attribute(X+"Key"),
                (string?)node.Attribute("Property"), node.Elements().Count());
        if (!previous.DescendantsAndSelf().Select(Identity).SequenceEqual(next.DescendantsAndSelf().Select(Identity)))
            throw new InvalidDataException("Control tree changed. Rebuild to load the new layout.");

        var resources = window?.Resources ?? Application.Current.Resources;
        foreach (var (before, after) in Resources(previous).Zip(Resources(next)))
        {
            if (XNode.DeepEquals(before, after) || after.Attribute(X+"Key")?.Value is not string key) continue;
            // Update the shared resource so hidden views also pick up the new size.
            if (window == null && key == "TranslationFontSize" && resources[key] is double)
            {
                double size = System.Xml.XmlConvert.ToDouble(after.Value.Trim());
                if (!TextBlock.FontSizeProperty.IsValidValue(size)) throw new FormatException();
                edits.Add(() => resources[key] = size);
                continue;
            }
            Freezable? value = after.Name.LocalName switch
            {
                "Geometry" => Geometry.Parse(after.Value.Trim()),
                "SolidColorBrush" => BrushFrom(after.Attribute("Color")!.Value),
                _ => null
            };
            if (value == null) continue;
            value.Freeze();
            edits.Add(() => resources[key] = value);
        }
        if (window == null) return;

        // Project simple style setters onto their existing consumers. WPF seals
        // styles on first use, so editing a Setter in the resource itself would fail.
        var oldStyles = Styles(previous);
        var newStyles = Styles(next);
        void Visit(DependencyObject target, XElement before, XElement after)
        {
            var old = Values(before, oldStyles);
            var current = Values(after, newStyles);
            foreach (var name in old.Keys.Union(current.Keys))
            {
                old.TryGetValue(name, out var last);
                current.TryGetValue(name, out var value);
                if (last != value) PlanValue(target, name, last, value, edits);
            }
            int index = 0;
            foreach (var (a,b) in before.Elements().Zip(after.Elements()))
            {
                if (a.Name.LocalName.Contains('.'))
                {
                    if (a.Name.LocalName.EndsWith(".ToolTip") && target is FrameworkElement { ToolTip: ToolTip tip })
                        Visit(tip, a.Elements().Single(), b.Elements().Single());
                    else if (target is Grid grid && a.Name.LocalName is "Grid.ColumnDefinitions" or "Grid.RowDefinitions")
                    {
                        int n = 0;
                        foreach (var (def, change) in a.Elements().Zip(b.Elements()))
                            Visit(def.Name.LocalName == "RowDefinition" ? grid.RowDefinitions[n++] : grid.ColumnDefinitions[n++], def, change);
                    }
                    continue;
                }
                DependencyObject? child = target switch
                {
                    Panel panel when index < panel.Children.Count => panel.Children[index],
                    Decorator border => border.Child,
                    Popup popup => popup.Child,
                    ContentControl control => control.Content as DependencyObject,
                    _ => null
                };
                index++;
                if (child != null && child.GetType().Name == a.Name.LocalName) Visit(child, a, b);
            }
        }
        Visit(window, previous, next);
    }

    private static IEnumerable<XElement> Resources(XElement root) =>
        root.Element(Wpf+(root.Name.LocalName+".Resources"))?.Elements() ?? [];

    private static Dictionary<string, XElement> Styles(XElement root) =>
        Resources(root).Where(e => e.Name == Wpf+"Style" && e.Attribute(X+"Key") != null)
            .ToDictionary(e => "{StaticResource " + e.Attribute(X+"Key")!.Value + "}");

    private static Dictionary<string,string> Values(XElement node, Dictionary<string,XElement> styles)
    {
        var values = new Dictionary<string,string>();
        string? key = (string?)node.Attribute("Style");
        // Higher-priority setters win over BasedOn, and local values win over both.
        for (int i=0; i<styles.Count && key != null && styles.TryGetValue(key, out var style); i++)
        {
            foreach (var setter in style.Elements(Wpf+"Setter"))
                if (setter.Attribute("Value") is { } value)
                    values.TryAdd(setter.Attribute("Property")!.Value, value.Value);
            key = (string?)style.Attribute("BasedOn");
        }
        foreach (var attribute in node.Attributes().Where(a => a.Name.Namespace == XNamespace.None))
            values[attribute.Name.LocalName] = attribute.Value;
        return values;
    }

    private static SolidColorBrush BrushFrom(string text)
    {
        if (text.Length == 0 || text.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '#')) throw new FormatException();
        return new SolidColorBrush((Color)ColorConverter.ConvertFromString(text));
    }

    private static void PlanValue(DependencyObject target, string name, string? previous, string? value, List<Action> edits)
    {
        var type = target.GetType();
        var property = name switch
        {
            "Canvas.Left" => Canvas.LeftProperty, "Canvas.Top" => Canvas.TopProperty,
            "Grid.Row" => Grid.RowProperty, "Grid.Column" => Grid.ColumnProperty,
            "Grid.ColumnSpan" => Grid.ColumnSpanProperty, "Grid.RowSpan" => Grid.RowSpanProperty,
            "DockPanel.Dock" => DockPanel.DockProperty,
            "ToolTipService.InitialShowDelay" => ToolTipService.InitialShowDelayProperty,
            "Width" or "Height" or "MaxWidth" or "MaxHeight" or "MinWidth" or "MinHeight" or
            "FontSize" or "FontWeight" or "LineHeight" or "Margin" or "Padding" or "CornerRadius" or
            "RadiusX" or "RadiusY" or "BorderThickness" or "StrokeThickness" or "StrokeLineJoin" or
            "Background" or "Foreground" or "BorderBrush" or "Stroke" or "Fill" or "Data" or "Opacity" or
            "HorizontalAlignment" or "VerticalAlignment" or "Orientation" or "Stretch" or
            "HorizontalContentAlignment" or "VerticalContentAlignment" or "HorizontalOffset" or "VerticalOffset"
                => DependencyPropertyDescriptor.FromName(name, type, type)?.DependencyProperty,
            "Text" when target is TextBlock && previous != null => TextBlock.TextProperty,
            "Content" when target is ContentControl { Content: string } && previous != null => ContentControl.ContentProperty,
            "ToolTip" when target is FrameworkElement { ToolTip: string } => FrameworkElement.ToolTipProperty,
            _ => null
        };
        if (property == null || BindingOperations.IsDataBound(target,property)) return;
        // Don't overwrite translated output, transient feedback or model labels.
        if (name is "Text" or "Content" or "ToolTip" && !Equals(target.GetValue(property),previous)) return;
        if (value == null) { edits.Add(() => target.ClearValue(property)); return; }
        if (value.StartsWith('{'))
        {
            if (target is FrameworkElement element && value.EndsWith('}') &&
                (value.StartsWith("{DynamicResource ") || value.StartsWith("{StaticResource ")))
            {
                string key = value[(value.IndexOf(' ')+1)..^1];
                if (element.TryFindResource(key) is not (SolidColorBrush or Geometry)) throw new FormatException();
                edits.Add(() => element.SetResourceReference(property, key));
                return;
            }
            throw new FormatException();
        }
        var t = property.PropertyType;
        object? converted = t == typeof(Brush) ? BrushFrom(value) :
            t == typeof(Geometry) ? Geometry.Parse(value) :
            t == typeof(object) || t == typeof(string) ? value :
            TypeDescriptor.GetConverter(t).ConvertFromInvariantString(value);
        if (converted == null || !property.IsValidValue(converted)) throw new FormatException();
        edits.Add(() => target.SetCurrentValue(property, converted));
    }
}
