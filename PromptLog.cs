using BepInEx.Configuration;
using BepInEx.Logging;
using KoboldSharp;
using System;
using System.Globalization;
using System.Threading;

namespace SilverpineMods.LLMPromptLogger;

internal sealed class PromptLog
{
    private readonly ConfigEntry<bool> enabled;
    private readonly ConfigEntry<bool> toBepInEx;
    private readonly ConfigEntry<bool> toFile;
    private readonly ConfigEntry<string> directory;
    private readonly ManualLogSource log;
    private readonly SessionFile file;
    private long sequence;
    private int listenerFailed;
    private volatile bool stopped;
    internal bool IsRecording => !stopped && enabled.Value && (toBepInEx.Value || toFile.Value);

    internal PromptLog(ConfigFile config, ManualLogSource log, string root, int pid)
    {
        this.log = log;
        enabled = config.Bind("General", "Enabled", true,
            "Capture prompts at Silverpine's generation boundary.");
        toBepInEx = config.Bind("Output", "WriteToBepInExLog", true,
            "Include full prompts and potentially private dialogue in the BepInEx log.");
        toFile = config.Bind("Output", "WriteToFile", true,
            "Write full prompts to a dedicated session log.");
        directory = config.Bind("Output", "Directory", SessionFile.DefaultDirectory,
            "Absolute path, or a path relative to the BepInEx directory.");
        file = new SessionFile(root, pid, Report);
        enabled.SettingChanged += OnFileSettingChanged;
        toFile.SettingChanged += OnFileSettingChanged;
        directory.SettingChanged += OnFileSettingChanged;
    }

    private void OnFileSettingChanged(object sender, EventArgs args) => file.CloseWhenDrained();

    internal void Announce()
    {
        if (!IsRecording)
            Info("Prompt capture disabled by configuration.");
        else if (toFile.Value)
            Info($"Session log on first request in {directory.Value} ({file.FileName}).");
        else
            Info("Prompt capture enabled for the BepInEx log only.");
    }

    // No references to mutable game objects cross the writer thread boundary.
    internal void Capture(GenParams? parameters, string route, DateTime? queued = null)
    {
        if (parameters == null || stopped || !enabled.Value)
            return;

        bool mirror = toBepInEx.Value;
        bool save = toFile.Value;
        if (!mirror && !save)
            return;

        try
        {
            var entry = new PromptEntry(Interlocked.Increment(ref sequence), parameters, route, queued);
            if (save)
            {
                try { file.Enqueue(directory.Value, entry); }
                catch (Exception error) { Report("Could not queue session log entry. " + error.GetType().Name); }
            }
            if (mirror)
                Info(entry.ForBepInEx());
        }
        catch (Exception error)
        {
            Report("Could not capture prompt. " + error.GetType().Name);
        }
    }

    private void Info(string message)
    {
        try
        {
            log.LogInfo(message);
            Volatile.Write(ref listenerFailed, 0);
        }
        catch (Exception error)
        {
            if (Interlocked.Exchange(ref listenerFailed, 1) == 0)
                Report("BepInEx log listener failed. " + error.GetType().Name);
        }
    }

    internal void Report(string message)
    {
        try { log.LogError(message); }
        catch (Exception) { /* A broken listener must never escape into generation. */ }
    }

    internal void Shutdown()
    {
        stopped = true;
        enabled.SettingChanged -= OnFileSettingChanged;
        toFile.SettingChanged -= OnFileSettingChanged;
        directory.SettingChanged -= OnFileSettingChanged;
        if (!file.Finish())
            Report("Timed out waiting for the prompt log. Some entries may be missing.");
    }
}

internal readonly struct PromptEntry
{
    private const string Begin = "---------------- PROMPT BEGIN ----------------";
    private const string End = "----------------- PROMPT END -----------------";
    private static readonly string Footer = End + Environment.NewLine + Environment.NewLine;
    private static readonly string FooterWithBreak = Environment.NewLine + Footer;
    private static readonly string BodyStart = Environment.NewLine + Begin + Environment.NewLine;
    private readonly string header;
    private readonly string grammar;
    private readonly string prompt;
    private readonly string footer;

    internal PromptEntry(long id, GenParams p, string route, DateTime? queued)
    {
        DateTime now = DateTime.UtcNow;
        prompt = p.prompt ?? "<null>";
        grammar = string.IsNullOrEmpty(p.grammar) ? "<none>" : p.grammar;
        footer = prompt.EndsWith("\n", StringComparison.Ordinal) ? Footer : FooterWithBreak;
        header = string.Format(CultureInfo.InvariantCulture,
            "================ LLM REQUEST #{0:D6} ================{1}" +
            "Timestamp (UTC): {2:O}{1}Queued (UTC):    {3:O}{1}Route:           {4}{1}" +
            "Dialog:          {5}{1}Reasoning:       {6}{1}Max length:      {7}{1}" +
            "Prompt chars:    {8}{1}Grammar:         ",
            id, Environment.NewLine, now, queued ?? now, route, p.isDialog, p.useReasoning,
            p.max_length, prompt.Length);
    }

    // Allocate one combined string only when a listener needs it.
    internal string ForBepInEx() =>
        string.Concat(Environment.NewLine, header, grammar, BodyStart, prompt, footer);

    internal void WriteTo(System.IO.TextWriter writer)
    {
        writer.Write(header);
        writer.Write(grammar);
        writer.Write(BodyStart);
        writer.Write(prompt);
        writer.Write(footer);
    }
}
