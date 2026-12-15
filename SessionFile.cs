using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace SilverpineMods.LLMPromptLogger;

// One background consumer owns the stream. File I/O never holds the producer
// lock, even if a custom directory is on a slow or disconnected drive.
internal sealed class SessionFile
{
    internal const string DefaultDirectory = "LLMPromptLogs";
    private const int Capacity = 128;
    private static readonly Encoding Utf8 = new UTF8Encoding(false);
    private readonly string root;
    private readonly Action<string> report;
    private readonly object gate = new();
    private readonly Queue<(string Directory, PromptEntry Entry)> entries = new();
    private Thread? worker;
    private bool overflow;
    private bool closeWhenDrained;
    private bool finished;
    internal string FileName { get; }

    internal SessionFile(string root, int pid, Action<string> report)
    {
        this.root = root;
        this.report = report;
        FileName = string.Format(CultureInfo.InvariantCulture,
            "prompts-{0:yyyyMMdd-HHmmss}-pid{1}.log", DateTime.Now, pid);
    }

    internal void Enqueue(string directory, PromptEntry entry)
    {
        lock (gate)
        {
            if (finished)
                return;
            if (worker == null)
            {
                var thread = new Thread(WriteLoop) { IsBackground = true, Name = "LLM prompt log" };
                // The first request may run inside another mod's AsyncLocal
                // dialogue or cancellation scope. Do not keep it for the session.
                if (ExecutionContext.IsFlowSuppressed())
                    thread.Start();
                else
                    using (ExecutionContext.SuppressFlow()) thread.Start();
                worker = thread;
            }
            if (entries.Count < Capacity)
            {
                entries.Enqueue((directory, entry));
                Monitor.Pulse(gate);
                overflow = false;
                return;
            }
            if (overflow)
                return;
            overflow = true;
        }
        report("Session log queue full. Skipping file entries until the writer catches up.");
    }

    internal void CloseWhenDrained()
    {
        lock (gate)
        {
            if (worker == null || finished)
                return;
            closeWhenDrained = true;
            Monitor.Pulse(gate);
        }
    }

    internal bool Finish()
    {
        Thread? thread;
        lock (gate)
        {
            finished = true;
            Monitor.Pulse(gate);
            thread = worker;
        }
        return thread == null || thread == Thread.CurrentThread || thread.Join(2000);
    }

    private void WriteLoop()
    {
        StreamWriter? writer = null;
        string? activeDirectory = null;
        bool failed = false;
        try
        {
            while (true)
            {
                (string Directory, PromptEntry Entry) item = default;
                bool closing;
                lock (gate)
                {
                    while (entries.Count == 0 && !finished && !closeWhenDrained)
                        Monitor.Wait(gate);
                    closing = entries.Count == 0;
                    if (!closing)
                        item = entries.Dequeue();
                    else if (finished)
                        return;
                    else
                        closeWhenDrained = false;
                }
                try
                {
                    if (closing)
                    {
                        writer?.Dispose();
                        writer = null;
                        continue;
                    }
                    if (writer == null || activeDirectory != item.Directory)
                    {
                        writer?.Dispose();
                        writer = Open(item.Directory);
                        activeDirectory = item.Directory;
                    }
                    item.Entry.WriteTo(writer);
                    writer.Flush();
                    failed = false;
                }
                catch (Exception error)
                {
                    // A failed flush may leave a partial entry. Never replay
                    // that buffer into a later request or a different directory.
                    try { writer?.Dispose(); } catch (Exception) { }
                    writer = null;
                    if (!failed)
                        report($"Session log write failed ({error.GetType().Name}). " +
                            "The next request will retry. Check Output.Directory and disk access.");
                    failed = true;
                }
                finally
                {
                    // Do not retain the last prompt while idle.
                    item = default;
                }
            }
        }
        catch (Exception error)
        {
            report("Session log writer stopped. " + error.GetType().Name);
        }
        finally
        {
            try { writer?.Dispose(); }
            catch (Exception error) { report("Could not close session log. " + error.GetType().Name); }
            lock (gate)
            {
                worker = null;
                entries.Clear();
            }
        }
    }

    private StreamWriter Open(string? configured)
    {
        string directory = string.IsNullOrWhiteSpace(configured) ? DefaultDirectory : configured.Trim();
        string path = Path.GetFullPath(Path.Combine(root, directory));
        Directory.CreateDirectory(path);
        return new StreamWriter(Path.Combine(path, FileName), true, Utf8, 4096);
    }
}
