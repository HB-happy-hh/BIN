using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace QuickTranslate;

internal static class SelectionProvider
{
    private sealed record Scope(AutomationElement? Provider, nint NativeHandle, bool Pdf, bool ContextAllowed);

    // Cache metadata only. Requesting Name, Value or Text at this stage can expose protected inputs.
    internal static CacheRequest Metadata()
    {
        var request = new CacheRequest { TreeScope = TreeScope.Element };
        request.Add(AutomationElement.NativeWindowHandleProperty);
        request.Add(AutomationElement.ControlTypeProperty);
        request.Add(AutomationElement.IsPasswordProperty);
        request.Add(AutomationElement.ClassNameProperty);
        request.Add(AutomationElement.IsTextPatternAvailableProperty);
        return request;
    }

    private static Scope? Locate(AutomationElement start, nint window, CacheRequest cache, Func<bool> live)
    {
        var node = start;
        AutomationElement? provider = null;
        nint handle = 0;
        bool pdf = false, reachedField = false, contextAllowed = true;
        int documents = 0;
        for (int depth = 0; node != null && depth < 40 && live(); depth++)
        {
            var info = node.Cached;
            nint hwnd = info.NativeWindowHandle;
            if (hwnd != 0)
            {
                if (NativeSelection.Root(hwnd) != window || NativeSelection.IsPasswordField(hwnd)) return null;
                if (handle == 0) handle = hwnd;
            }
            var type = info.ControlType;
            bool edit = type == ControlType.Edit;
            bool document = type == ControlType.Document;
            if (document) documents++;
            object password = node.GetCachedPropertyValue(AutomationElement.IsPasswordProperty, true);
            if (password is true || (edit && password is not false) ||
                info.ClassName?.Contains("password", StringComparison.OrdinalIgnoreCase) == true) return null;
            contextAllowed &= SelectionContext.AllowsControl(type, password, info.ClassName);
            if (info.ClassName?.Contains("pdf", StringComparison.OrdinalIgnoreCase) == true) pdf = true;

            if (!reachedField)
            {
                bool hasText = node.GetCachedPropertyValue(AutomationElement.IsTextPatternAvailableProperty) is true;
                if (edit || document)
                {
                    // A document exposes one continuous selection spanning its child text runs.
                    // Never go past an edit box to fetch a different, enclosing selection.
                    if (hasText || edit || provider == null) provider = node;
                    reachedField = true;
                }
                else if (hasText && provider == null && (password is false || type == ControlType.Text))
                {
                    provider = node;
                }
            }
            if (handle != 0 && (reachedField || hwnd == window))
                return new Scope(provider, handle,
                    pdf || (documents >= 4 && info.ClassName == "Chrome_RenderWidgetHostHWND"), contextAllowed);
            node = TreeWalker.RawViewWalker.GetParent(node, cache);
        }
        return null;
    }

    public static SelectionSnapshot? Read(nint window, int pid, Point point, string app,
        Func<bool> live, out bool retry, Action<SelectionSnapshot>? beforeContext = null, Point? dragStart = null)
    {
        retry = false;
        var hitWindow = NativeSelection.WindowAt(point);
        nint hitRoot = NativeSelection.Root(hitWindow);
        bool covered = hitRoot != window;
        int other = NativeSelection.Pid(hitRoot);
        if (covered && other != Environment.ProcessId && app != "winword")
        {
            SelectionTrace.Mark("OtherWindow");
            return null;
        }
        if (!covered && NativeSelection.IsPasswordField(hitWindow)) return null;
        var cache = Metadata();
        using var activation = cache.Activate();
        var focused = AutomationElement.FocusedElement;
        if (focused == null || !live()) { retry = true; return null; }
        // An overlay covering the release point belongs to a different tree. In that case
        // only consult the source window's focused provider.
        var underPointer = covered ? null : AutomationElement.FromPoint(point);
        if (!covered && underPointer == null) { retry = true; return null; }
        return ReadTargets(window, pid, point, app, live, cache, focused, underPointer, out retry, beforeContext, dragStart);
    }

    internal static SelectionSnapshot? ReadTargets(nint window, int pid, Point point, string app,
        Func<bool> live, CacheRequest cache, AutomationElement focused, AutomationElement? underPointer,
        out bool retry, Action<SelectionSnapshot>? beforeContext = null, Point? dragStart = null)
    {
        retry = false;
        var focus = Locate(focused, window, cache, live);
        if (focus == null || !live()) { SelectionTrace.Mark("FocusRejected"); return null; }
        // Word overlays its document with native mini-toolbars on selection. Its
        // focused document remains the text provider even when a tooltip is hit.
        bool wordDocument = app == "winword" && focus.Provider?.Cached.ControlType == ControlType.Document;

        Scope? hit = null;
        if (underPointer != null && !wordDocument)
        {
            hit = Locate(underPointer, window, cache, live);
            if (hit == null || !live()) { SelectionTrace.Mark("HitRejected"); return null; }
        }
        if (underPointer == null && !wordDocument && app == "winword") return null;

        bool browser = app is "chrome" or "msedge" or "brave";
        // Before Chromium exposes its renderer, the hit can be a bare pane and
        // focus can still belong to the address bar. Never use its text here.
        if (browser && underPointer?.Cached.ControlType == ControlType.Pane &&
            hit?.Provider?.Cached.ControlType != ControlType.Document &&
            focus.Provider?.Cached.ControlType == ControlType.Edit)
        {
            retry = true;
            return null;
        }

        bool pdf = focus.Pdf || hit?.Pdf == true ||
                   app is "wpspdf" or "acrord32" or "acrobat" or "sumatrapdf" or "foxitpdfreader" or "pdfxedit";
        bool office = !pdf && app is "winword" or "wps";
        // The same Chrome PDF selection can be hit through either the plugin
        // document or its parent. Anchor to the focused document across reads.
        var target = focus.Pdf && focus.Provider?.Cached.ControlType == ControlType.Document
            && hit?.Provider?.Cached.ControlType != ControlType.Edit ? focus.Provider : hit?.Provider ?? focus.Provider;
        TextPatternRange[]? selected = null;
        try
        {
            if (target != null && target.TryGetCurrentPattern(TextPattern.Pattern, out object pattern))
                selected = ((TextPattern)pattern).GetSelection();
        }
        catch (Exception ex) when (office && (ex is NotSupportedException ||
                                               ex is COMException { HResult: unchecked((int)0x80004001) }))
        {
            // Some Office hosts expose a TextPattern stub returning E_NOTIMPL.
        }
        if (selected is { Length: > 1 }) return null;
        if (selected is { Length: 1 } && live())
        {
            var range = selected[0];
            if (range.CompareEndpoints(TextPatternRangeEndpoint.Start, range, TextPatternRangeEndpoint.End) == 0)
            {
                retry = browser;
                return null;
            }
            string text = range.GetText(SelectionText.MaxUnits + 1);
            if (!live()) return null;
            if (string.IsNullOrWhiteSpace(text)) { retry = browser; return null; }
            var id = target!.GetRuntimeId();
            if (id is not { Length: > 0 }) return null;
            Rect[] lines = text.Length > SelectionText.MaxUnits ? EdgeRects(range) : range.GetBoundingRectangles();
            if (lines is { Length: > 0 })
            {
                bool browserDocument = browser && !pdf &&
                    target.Cached.ControlType == ControlType.Document;
                var snapshot = SelectionText.Create(window, pid, "uia:" + string.Join('.', id), text, pdf,
                    lines, point, NativeSelection.Scale(window), browserDocument ? dragStart : null);
                if (snapshot == null) SelectionTrace.Mark("TextOrGeometryRejected");
                if (beforeContext == null || snapshot is not { Warning: null } ||
                    !focus.ContextAllowed || hit?.ContextAllowed == false || !live()) return snapshot;
                beforeContext(snapshot);
                return SelectionContext.TryAttach(snapshot, target, focus.Provider, hit?.Provider, range, live);
            }
        }
        if (!live()) return null;
        if (office)
            return NativeSelection.ReadOffice(window, pid, point, hit?.NativeHandle ?? focus.NativeHandle, live);
        retry = true;
        return null;
    }

    // Selecting an entire book must not allocate the geometry of its full text.
    // Either edge can be the visible one, depending on the drag direction.
    private static Rect[] EdgeRects(TextPatternRange range)
    {
        var first = range.Clone();
        var last = range.Clone();
        first.MoveEndpointByRange(TextPatternRangeEndpoint.End, range, TextPatternRangeEndpoint.Start);
        first.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, 32);
        last.MoveEndpointByRange(TextPatternRangeEndpoint.Start, range, TextPatternRangeEndpoint.End);
        last.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -32);
        return [.. first.GetBoundingRectangles(), .. last.GetBoundingRectangles()];
    }
}
