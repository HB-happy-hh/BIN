using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using System.Xml;
using System.Xml.Linq;

namespace QuickTranslate;

// Local development only. A copied release has neither the checkout nor the opt-in file.
internal sealed class LiveXaml : IDisposable
{
    private readonly FileSystemWatcher watcher;
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(160) };
    private readonly Dictionary<string, List<View>> targets = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> dirty = new(StringComparer.OrdinalIgnoreCase);
    private bool disposed;
    private int retries;

    internal static string? LocalRoot()
    {
        var dist = new DirectoryInfo(AppContext.BaseDirectory).Parent;
        if (dist?.Name != "dist" || dist.Parent is not { } root ||
            !File.Exists(Path.Combine(root.FullName, ".tools", "bin-live.enabled")) ||
            !File.Exists(Path.Combine(root.FullName, "src", "QuickTranslate", "QuickTranslate.csproj"))) return null;
        return root.FullName;
    }

    internal static LiveXaml? StartLocal(params Window[] windows)
    {
        if (LocalRoot() is not { } root) return null;
        string path = Path.Combine(root, "src", "QuickTranslate");
        LiveXaml? live = null;
        try
        {
            live = new LiveXaml(path);
            foreach (var window in windows) live.Attach(window);
            return live;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            live?.Dispose();
            Trace.WriteLine($"BIN UI preview unavailable: {ex.GetType().Name}");
            return null;
        }
    }

    internal LiveXaml(string source)
    {
        debounce.Tick += Refresh;
        watcher = new FileSystemWatcher(source, "*.xaml")
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size
        };
        watcher.Changed += Changed;
        watcher.Created += Changed;
        watcher.Renamed += Changed;
        watcher.EnableRaisingEvents = true;
        Add(new View("App.xaml", null));
    }

    internal void Attach(Window window)
    {
        var view = new View(window.GetType().Name + ".xaml", window);
        Add(view);
        window.Closed += (_, _) => targets[view.FileName].Remove(view);
    }

    private sealed class View(string fileName, Window? window)
    {
        internal readonly string FileName = fileName;
        internal readonly Window? Window = window;
        internal XElement Previous = Compiled(fileName);

        private static XElement Compiled(string file)
        {
            using var stream = typeof(LiveXaml).Assembly.GetManifestResourceStream("Live." + file)!;
            return XElement.Load(stream);
        }
    }

    private void Add(View view)
    {
        if (!targets.TryGetValue(view.FileName, out var views)) targets.Add(view.FileName, views = []);
        views.Add(view);
        // Reapply outstanding edits to newly opened dialogs and on startup.
        Queue(view.FileName);
    }

    private void Changed(object sender, FileSystemEventArgs e)
    {
        if (e.Name is { } file) dispatcher.InvokeAsync(() => Queue(file));
    }

    private void Queue(string file)
    {
        if (disposed || !targets.ContainsKey(file)) return;
        dirty.Add(file);
        retries = 0;
        debounce.Stop();
        debounce.Start();
    }

    private void Refresh(object? sender, EventArgs args)
    {
        debounce.Stop();
        foreach (string file in dirty.ToArray())
        {
            dirty.Remove(file);
            try
            {
                using var stream = File.Open(Path.Combine(watcher.Path, file), FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                using var xml = XmlReader.Create(stream, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 512 * 1024
                });
                var next = XElement.Load(xml);
                var edits = new List<Action>();
                foreach (var view in targets[file])
                    if (!XNode.DeepEquals(view.Previous, next))
                        VisualEdits.Plan(view.Window, view.Previous, next, edits);
                foreach (var edit in edits) edit();
                foreach (var view in targets[file]) view.Previous = next;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Editors may truncate or atomically replace a file. Keep the last good preview.
                if (retries < 3 && ex is IOException or XmlException or UnauthorizedAccessException)
                    dirty.Add(file);
                Trace.WriteLine($"BIN UI preview skipped {file}: {ex.GetType().Name}");
            }
        }
        if (dirty.Count > 0) { retries++; debounce.Start(); }
    }

    public void Dispose()
    {
        disposed = true;
        debounce.Stop();
        debounce.Tick -= Refresh;
        watcher.Dispose();
    }
}
