using System;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Windows.Threading;

namespace QuickTranslate;

// One producer (the engine) and one UI reader. A burst needs only one dispatcher
// wake-up. Never hold the buffer lock while touching a window or running layout.
internal sealed class TranslationPreview : IDisposable
{
    private readonly StringBuilder answer = new();
    private readonly DispatcherTimer timer;
    private readonly Action<string> append;
    private readonly CancellationToken token;
    private bool scheduled, stopped;
    private int displayed;
    private double pace = 1, credit;

    internal TranslationPreview(Dispatcher dispatcher, CancellationToken token, Action<string> append)
    {
        this.token = token;
        this.append = append;
        timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(24)
        };
        timer.Tick += (_, _) => Advance();
    }

    internal void Receive(string text)
    {
        lock (answer)
        {
            if (stopped || token.IsCancellationRequested || text.Length == 0) return;
            answer.Append(text);
            if (scheduled) return;
            scheduled = true;
        }
        timer.Dispatcher.InvokeAsync(Advance, DispatcherPriority.Render);
    }

    private void Advance()
    {
        string pending;
        lock (answer)
        {
            int length = answer.Length;
            // Keep a possible split surrogate or CRLF until its other half arrives.
            if (length > displayed && (char.IsHighSurrogate(answer[length - 1]) || answer[length - 1] == '\r'))
                length--;
            if (stopped || token.IsCancellationRequested || length <= displayed)
            {
                scheduled = false;
                timer.Stop();
                return;
            }
            pending = answer.ToString(displayed, length - displayed);
        }

        // Spread a burst over at most eight ticks. Hold the pace until caught up
        // so that the last few words don't slow to a crawl after a large burst.
        pace = Math.Max(pace, pending.Length / 8.0);
        credit += pace;
        int count = 0;
        while (count < (int)credit && count < pending.Length)
            count += StringInfo.GetNextTextElementLength(pending.AsSpan(count));
        credit = Math.Max(0, credit - count);
        if (count == pending.Length) { pace = 1; credit = 0; }
        displayed += count;
        timer.Start();
        append(pending[..count]);
    }

    // Finish and cancel never wait for the preview. A failed first attempt may
    // still show the text received before the interruption, with copying disabled.
    internal string Complete()
    {
        Dispose();
        return answer.ToString();
    }

    internal void FlushPartial()
    {
        Dispose();
        if (displayed < answer.Length) append(answer.ToString(displayed, answer.Length - displayed));
    }

    public void Dispose()
    {
        lock (answer) stopped = true;
        timer.Stop();
    }
}
