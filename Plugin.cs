using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using KoboldSharp;
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;

namespace SilverpineMods.LLMPromptLogger;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
public sealed class Plugin : BaseUnityPlugin
{
    public const string PluginGuid = "renegadex.silverpine.llmpromptlogger";
    public const string PluginName = "LLM Prompt Logger";
    public const string PluginVersion = "1.0.0";

    private static readonly ConditionalWeakTable<GenParams, PendingRequest>
        PendingRequests = new();
    private static readonly object PendingLock = new();
    private static readonly object FileLock = new();
    private static readonly Encoding Utf8WithoutBom = new UTF8Encoding(false);

    private static ConfigEntry<bool> captureEnabled = null!;
    private static ConfigEntry<bool> writeToBepInExLog = null!;
    private static ConfigEntry<bool> writeToFile = null!;
    private static ConfigEntry<string> outputDirectory = null!;
    private static ManualLogSource log = null!;
    private static string sessionLogPath = "";
    private static long nextRequestId;
    private static bool fileLoggingFailed;

    private sealed class PendingRequest
    {
        internal long Id { get; }
        internal DateTime CreatedUtc { get; }

        internal PendingRequest(long id)
        {
            Id = id;
            CreatedUtc = DateTime.UtcNow;
        }
    }

    private void Awake()
    {
        log = Logger;
        captureEnabled = Config.Bind(
            "General",
            "Enabled",
            true,
            "Capture prompts immediately before an LLM generation request.");
        writeToBepInExLog = Config.Bind(
            "Output",
            "WriteToBepInExLog",
            true,
            "Write each full prompt to the normal BepInEx log.");
        writeToFile = Config.Bind(
            "Output",
            "WriteToFile",
            true,
            "Write each full prompt to a dedicated per-session log file.");
        outputDirectory = Config.Bind(
            "Output",
            "Directory",
            "LLMPromptLogs",
            "Absolute path, or a path relative to the BepInEx directory.");

        InitializeSessionLog();
        Harmony.CreateAndPatchAll(typeof(Plugin).Assembly, PluginGuid);

        Logger.LogInfo(
            writeToFile.Value && !fileLoggingFailed
                ? $"Prompt capture installed. Session log: {sessionLogPath}"
                : "Prompt capture installed. Dedicated file logging is disabled.");
    }

    private static void InitializeSessionLog()
    {
        if (!writeToFile.Value)
            return;

        try
        {
            string configuredPath = outputDirectory.Value.Trim();
            if (configuredPath.Length == 0)
                configuredPath = "LLMPromptLogs";

            string directory = Path.IsPathRooted(configuredPath)
                ? configuredPath
                : Path.Combine(Paths.BepInExRootPath, configuredPath);
            directory = Path.GetFullPath(directory);
            Directory.CreateDirectory(directory);

            string fileName = string.Format(
                CultureInfo.InvariantCulture,
                "prompts-{0:yyyyMMdd-HHmmss}-pid{1}.log",
                DateTime.Now,
                Process.GetCurrentProcess().Id);
            sessionLogPath = Path.Combine(directory, fileName);
        }
        catch (Exception exception)
        {
            fileLoggingFailed = true;
            log.LogError(
                "Could not initialize the dedicated prompt log; LLM " +
                $"requests will continue normally. {exception}");
        }
    }

    internal static void MarkGeneration(GenParams parameters)
    {
        if (!captureEnabled.Value || parameters == null)
            return;

        var pending = new PendingRequest(
            Interlocked.Increment(ref nextRequestId));
        lock (PendingLock)
        {
            PendingRequests.Remove(parameters);
            PendingRequests.Add(parameters, pending);
        }
    }

    internal static void CaptureApiRequest(GenParams parameters)
    {
        Capture(parameters, "API chat/completions", requirePending: false);
    }

    internal static void CaptureSerializedGeneration(GenParams parameters)
    {
        string route = "Local Kobold /api/v1/generate";
        try
        {
            if (InferenceServerSetupHandler.Instance.remoteMode)
                route = "Remote Kobold /api/v1/generate";
        }
        catch
        {
            // Route metadata is optional; prompt capture must remain harmless.
        }

        Capture(parameters, route, requirePending: true);
    }

    private static void Capture(
        GenParams parameters,
        string route,
        bool requirePending)
    {
        if (parameters == null)
            return;

        PendingRequest? pending = null;
        lock (PendingLock)
        {
            if (PendingRequests.TryGetValue(parameters, out pending))
                PendingRequests.Remove(parameters);
        }

        if (!captureEnabled.Value || (requirePending && pending == null))
            return;

        pending ??= new PendingRequest(
            Interlocked.Increment(ref nextRequestId));

        try
        {
            string entry = FormatEntry(pending, route, parameters);
            if (writeToBepInExLog.Value)
                log.LogInfo(Environment.NewLine + entry);

            if (writeToFile.Value && !fileLoggingFailed)
            {
                lock (FileLock)
                {
                    File.AppendAllText(
                        sessionLogPath,
                        entry + Environment.NewLine,
                        Utf8WithoutBom);
                }
            }
        }
        catch (Exception exception)
        {
            // A debugging aid must never be able to break an LLM request.
            if (!fileLoggingFailed)
            {
                fileLoggingFailed = true;
                log.LogError(
                    "Could not write an LLM prompt; generation will continue " +
                    $"normally. {exception}");
            }
        }
    }

    private static string FormatEntry(
        PendingRequest pending,
        string route,
        GenParams parameters)
    {
        string prompt = parameters.prompt ?? "<null>";
        var builder = new StringBuilder(prompt.Length + 512);
        builder.Append("================ LLM REQUEST #")
            .Append(pending.Id.ToString("D6", CultureInfo.InvariantCulture))
            .AppendLine(" ================")
            .Append("Timestamp (UTC): ")
            .AppendLine(DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture))
            .Append("Queued (UTC):    ")
            .AppendLine(pending.CreatedUtc.ToString("O", CultureInfo.InvariantCulture))
            .Append("Route:           ")
            .AppendLine(route)
            .Append("Dialog:          ")
            .AppendLine(parameters.isDialog.ToString())
            .Append("Reasoning:       ")
            .AppendLine(parameters.useReasoning.ToString())
            .Append("Max length:      ")
            .AppendLine(parameters.max_length.ToString(CultureInfo.InvariantCulture))
            .Append("Prompt chars:    ")
            .AppendLine(prompt.Length.ToString(CultureInfo.InvariantCulture))
            .Append("Grammar:         ")
            .AppendLine(string.IsNullOrEmpty(parameters.grammar)
                ? "<none>"
                : parameters.grammar)
            .AppendLine("---------------- PROMPT BEGIN ----------------")
            .Append(prompt);

        if (!prompt.EndsWith("\n", StringComparison.Ordinal))
            builder.AppendLine();

        builder.AppendLine("----------------- PROMPT END -----------------")
            .AppendLine();
        return builder.ToString();
    }
}

[HarmonyPatch(typeof(KoboldClient), nameof(KoboldClient.Generate))]
internal static class TrackGenerationPatch
{
    [HarmonyPriority(Priority.First)]
    private static void Prefix(GenParams __0)
    {
        Plugin.MarkGeneration(__0);
    }
}

[HarmonyPatch(
    typeof(APIModelHandler),
    nameof(APIModelHandler.GetChatCompletion))]
internal static class LogApiPromptPatch
{
    // Run before endpoint replacement plugins that may skip Silverpine's
    // original API implementation.
    [HarmonyPriority(Priority.First)]
    private static void Prefix(GenParams __0)
    {
        Plugin.CaptureApiRequest(__0);
    }
}

[HarmonyPatch(typeof(GenParams), nameof(GenParams.GetJson))]
internal static class LogSerializedKoboldPromptPatch
{
    // A postfix proves serialization actually occurred. The pending marker
    // excludes GetJson calls made only for token counting.
    [HarmonyPriority(Priority.Last)]
    private static void Postfix(GenParams __instance)
    {
        Plugin.CaptureSerializedGeneration(__instance);
    }
}
