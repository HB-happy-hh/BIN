using System.Windows;
using System.Windows.Markup;
using System.Xml.Linq;

// Never start the product's single-instance listener or mouse monitor in tests.
internal sealed class TestApplication : Application
{
    public TestApplication()
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        using var styles = typeof(TestApplication).Assembly.GetManifestResourceStream("AppStyles")!;
        XNamespace ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var contents = XDocument.Load(styles).Root!.Element(ns + "Application.Resources")!;
        var dictionary = new XElement(ns + "ResourceDictionary",
            new XAttribute(XNamespace.Xmlns + "x", "http://schemas.microsoft.com/winfx/2006/xaml"), contents.Elements());
        Resources = (ResourceDictionary)XamlReader.Parse(dictionary.ToString());
    }
}
