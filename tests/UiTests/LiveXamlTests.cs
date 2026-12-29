using QuickTranslate;
using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml.Linq;
using Glyph = System.Windows.Shapes.Path;
using Rectangle = System.Windows.Shapes.Rectangle;

internal static partial class Program
{
    // Work exclusively on temporary copies, including when the actual desktop app is running.
    static void CheckLiveXaml()
    {
        static string Source([CallerFilePath] string file = "") =>
            Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", "..", "src", "QuickTranslate"));
        var source = Source();
        string[] views = ["App.xaml", "Home.xaml", "Overlay.xaml", "DeepSeekSettings.xaml"];
        var originals = views.ToDictionary(file => file, file => File.ReadAllText(Path.Combine(source, file)));
        var temp = Directory.CreateTempSubdirectory("BIN-LiveXaml-");
        if (!string.Equals(temp.Parent?.FullName, Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())),
                StringComparison.OrdinalIgnoreCase)) throw new IOException("Unexpected temporary directory");
        string Scratch(string file)
        {
            var path = Path.GetFullPath(Path.Combine(temp.FullName, file));
            if (Path.GetDirectoryName(path) != temp.FullName) throw new IOException("Invalid temporary file");
            return path;
        }
        void Restore(string file) => File.WriteAllText(Scratch(file), originals[file]);
        try
        {
            foreach (string file in views) Restore(file);
            var key = new ApiKeyStore(Scratch("sample.test-key"));
            key.Save("sample-key-01");
            var reply = new SplitReply();
            var api = new SampleApi { NextResponse = reply };
            using var service = new TranslationEngines(key, new DeepSeekClient(api), ModelNames.Flash);
            var home = new Home(service);
            var popup = new Overlay();
            var chip = new Overlay();
            DeepSeekSettings? settings = null;
            SelectionTranslation? active = null;
            try
            {
                home.ApplyPreferences(new TranslationPreferences(ModelNames.Flash));
                using var live = new LiveXaml(temp.FullName);
                live.Attach(home);
                live.Attach(popup);
                live.Attach(chip);

                XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
                XElement By(XDocument doc, string kind, string id) =>
                    doc.Descendants().Single(e => (string?)e.Attribute(x + kind) == id);
                void Change(string file, Action<XDocument> edit)
                {
                    var doc = XDocument.Parse(originals[file], LoadOptions.PreserveWhitespace);
                    edit(doc);
                    File.WriteAllText(Scratch(file), doc.ToString(SaveOptions.DisableFormatting));
                }

                const string text = "The editor is inviting reviewers.";
                var entry = home.Entry;
                var frame = (Rectangle)((Canvas)home.FloatingButton.Content).Children[0];
                var originalSize = entry.FontSize;
                double translationSize = home.Result.FontSize;
                bool MatchesAcrossViews(double size) => home.Result.FontSize == size && popup.Output.FontSize == size &&
                    popup.MiniOutput.FontSize == size && chip.Output.FontSize == size && chip.MiniOutput.FontSize == size;
                var originalStroke = frame.StrokeThickness;
                var originalColor = ((SolidColorBrush)home.Background).Color;
                var originalMargin = home.Placeholder.Margin;
                entry.Text = text;
                entry.Select(4, 6);
                Until(() => Click(home.TranslateButton), () => home.Result.Text == "编辑正在");

                Until(() =>
                {
                    Change("DeepSeekSettings.xaml", doc => By(doc, "Name", "KeyState").SetAttributeValue("FontSize", 19));
                    Change("App.xaml", doc =>
                    {
                        By(doc, "Key", "CloudWhite").SetAttributeValue("Color", "#ACDCEF");
                        By(doc, "Key", "TranslationFontSize").SetValue(translationSize - 3);
                    });
                    Change("Home.xaml", doc =>
                    {
                        By(doc, "Name", "Entry").SetAttributeValue("FontSize", originalSize + 3);
                        By(doc, "Name", "Placeholder").SetAttributeValue("Margin", "7,2,3,4");
                        By(doc, "Name", "FloatingButton").Descendants().First(e => e.Name.LocalName == "Rectangle")
                            .SetAttributeValue("StrokeThickness", 2.5);
                    });
                }, () => entry.FontSize == originalSize + 3 && MatchesAcrossViews(translationSize - 3) &&
                    ((SolidColorBrush)home.Background).Color == Color.FromRgb(0xAC, 0xDC, 0xEF));
                Check(home.Entry == entry && entry.Text == text && entry.SelectedText == "editor" &&
                    home.Result.Text == "编辑正在" && !home.HasResult && api.Visits == 1,
                    "hot reload interrupted the stream or replaced the editor");
                Check(home.Placeholder.Margin == new Thickness(7, 2, 3, 4) && frame.StrokeThickness == 2.5,
                    "hot reload missed a hidden control or an unnamed icon child");

                settings = new DeepSeekSettings(service, null);
                Until(() => live.Attach(settings), () => settings.KeyState.FontSize == 19);
                Check(((SolidColorBrush)settings.FindResource("CloudWhite")).Color == ((SolidColorBrush)home.Background).Color,
                    "new settings dialog missed the application theme");

                active = home.MoveTo(popup);
                var logo = (Glyph)popup.LogoButton.Content;
                var logoPadding = popup.LogoButton.Padding;
                var miniButton = popup.MiniButton;
                var icon = (Glyph)miniButton.Content;
                var oldGeometry = icon.Data.Bounds;
                var oldStroke = icon.StrokeThickness;
                Click(miniButton);
                Check(MatchesAcrossViews(translationSize - 3), "switching modes changed the shared translation size");
                Until(() => Restore("App.xaml"), () => MatchesAcrossViews(translationSize));
                var oldSize = popup.Output.FontSize;
                Until(() => Change("Overlay.xaml", doc =>
                {
                    var button = By(doc, "Name", "LogoButton");
                    button.SetAttributeValue("Padding", "5,4");
                    button.Elements().Single().SetAttributeValue("Width", 42);
                    button.Elements().Single().SetAttributeValue("Height", 19);
                    By(doc, "Key", "MiniGlyph").Value = "M1,1 L10,1 10,12";
                    By(doc, "Key", "ViewGlyph").Elements().Single(e => (string?)e.Attribute("Property") == "StrokeThickness")
                        .SetAttributeValue("Value", 2.25);
                    By(doc, "Name", "Output").SetAttributeValue("FontSize", oldSize + 2);
                }), () => popup.Output.FontSize == oldSize + 2 && chip.Output.FontSize == oldSize + 2);
                Check(logo.Width == 42 && logo.Height == 19 && popup.LogoButton.Padding == new Thickness(5, 4, 5, 4),
                    "hot reload missed the logo size or padding in the hidden floating toolbar");
                Check(icon.Data.Bounds == new Rect(1, 1, 9, 11) && ((Glyph)chip.MiniButton.Content).Data.Bounds == icon.Data.Bounds &&
                    icon.StrokeThickness == 2.25 && ((Glyph)popup.MaximizeButton.Content).StrokeThickness == 2.25,
                    "geometry or shared style failed to update both overlay instances");
                Check(popup.IsMini && popup.MiniButton == miniButton && popup.MiniOutput.Text == "编辑正在" &&
                    !popup.MiniCopyButton.IsEnabled && active.Busy, "reload lost mini mode or a live binding");
                Until(reply.Resume, () => !active.Busy && popup.MiniCopyButton.IsEnabled);
                Click(popup.ExpandButton);
                Check(!popup.IsMini && popup.MiniOutput.Text == "编辑正在邀请审稿人。" &&
                    popup.Output.Text == popup.MiniOutput.Text && popup.Original.Text == text && api.Visits == 1,
                    "hot reload lost a translated fragment, duplicated a request or broke the expand action");

                // Allow the watcher to observe an editor's incomplete write before fixing the document.
                long started = Environment.TickCount64;
                Until(() => File.WriteAllText(Scratch("Overlay.xaml"), "<Window"), () => Environment.TickCount64 - started > 500);
                Check(icon.StrokeThickness == 2.25 && popup.Output.FontSize == oldSize + 2,
                    "invalid XML should retain the last good visuals");
                started = Environment.TickCount64;
                Until(() => Change("Overlay.xaml", doc =>
                {
                    By(doc, "Key", "MiniGlyph").Value = "M0,0 L4,4";
                    By(doc, "Name", "Output").SetAttributeValue("FontSize", "-1");
                }), () => Environment.TickCount64 - started > 450);
                Check(popup.Output.FontSize == oldSize + 2 && icon.Data.Bounds == new Rect(1,1,9,11),
                    "a bad font size partially applied another change");
                started = Environment.TickCount64;
                Until(() => Change("Overlay.xaml", doc =>
                {
                    By(doc, "Name", "MiniButton").Remove();
                }), () => Environment.TickCount64 - started > 450);
                Check(popup.MiniButton == miniButton && icon.StrokeThickness == 2.25 && popup.Output.FontSize == oldSize + 2,
                    "a structural edit must not be applied to a different control");
                // Some editors save by renaming a new file into place.
                Until(() =>
                {
                    var replacement = Scratch("new.tmp");
                    File.WriteAllText(replacement, originals["Overlay.xaml"]);
                    File.Move(replacement, Scratch("Overlay.xaml"), overwrite: true);
                }, () => icon.Data.Bounds == oldGeometry && icon.StrokeThickness == oldStroke);
                Until(() => { foreach (string file in views) Restore(file); },
                    () => icon.Data.Bounds == oldGeometry && icon.StrokeThickness == oldStroke &&
                        MatchesAcrossViews(oldSize) &&
                        entry.FontSize == originalSize && frame.StrokeThickness == originalStroke &&
                        home.Placeholder.Margin == originalMargin && ((SolidColorBrush)home.Background).Color == originalColor);
                var homeLogo = (Glyph)home.CaptionIcon.Child;
                Check(logo.Width == homeLogo.Width && logo.Height == homeLogo.Height && popup.LogoButton.Padding == logoPadding,
                    "hot reload should restore the floating logo to the same size as the home logo");
                Check(api.Visits == 1 && popup.Output.Text == "编辑正在邀请审稿人。" && popup.CopyButton.IsEnabled,
                    "undoing a visual edit disturbed the completed translation");
            }
            finally
            {
                active?.Cancel();
                settings?.Close();
                home.ClosingApp = true;
                home.Close();
                popup.Close();
                chip.Close();
            }
        }
        finally
        {
            if (Environment.GetEnvironmentVariable("BIN_KEEP_TEST_FIXTURES") != "1")
            {
                foreach (string file in views) File.Delete(Scratch(file));
                File.Delete(Scratch("new.tmp"));
                File.Delete(Scratch("sample.test-key"));
                temp.Delete(recursive: false);
            }
        }
    }
}
