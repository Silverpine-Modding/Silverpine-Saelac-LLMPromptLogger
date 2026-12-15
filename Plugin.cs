using BepInEx;
using HarmonyLib;
using KoboldSharp;
using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("PromptLoggerChecks")]

namespace SilverpineMods.LLMPromptLogger;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
public sealed class Plugin : BaseUnityPlugin
{
    public const string PluginGuid = "renegadex.silverpine.llmpromptlogger";
    public const string PluginName = "LLM Prompt Logger";
    public const string PluginVersion = "1.0.1";

    internal static PromptLog? Session { get; set; }

    private void Awake()
    {
        using var process = Process.GetCurrentProcess();
        var session = new PromptLog(Config, Logger, Paths.BepInExRootPath, process.Id);
        Session = session;
        // Silverpine destroys the entry component during bootstrap.
        UnityEngine.Application.quitting += session.Shutdown;

        var harmony = new Harmony(PluginGuid);
        Install(typeof(LogApiPromptPatch));
        if (Install(typeof(GenerationScope)))
            Install(typeof(LogKoboldPromptPatch));
        session.Announce();

        bool Install(Type patch)
        {
            try
            {
                harmony.CreateClassProcessor(patch).Patch();
                return true;
            }
            catch (Exception error)
            {
                session.Report($"Could not install {patch.Name}. {error}");
                return false;
            }
        }
    }
}

[HarmonyPatch(typeof(APIModelHandler), nameof(APIModelHandler.GetChatCompletion),
    new[] { typeof(GenParams) })]
internal static class LogApiPromptPatch
{
    // Observe the game's prompt after budget adjustments and before any provider
    // can replace the original handler or rewrite the request.
    [HarmonyAfter("renegadex.silverpine.npcresponsemultiplier")]
    [HarmonyBefore("com.silverpine.novelai-endpoint", "saelac.silverpine.localllmendpoint")]
    [HarmonyPriority(Priority.High)]
    private static void Prefix(GenParams __0)
    {
        var queued = GenerationScope.Take(__0);
        Plugin.Session?.Capture(__0, "API chat/completions", queued);
    }
}

// In Silverpine 1.7.3 Generate dispatches or serializes before its first await.
// Leave MoveNext untouched: re-emitting its nested exception handlers under
// HarmonyX can complete a failed Task twice. Each invocation restores the
// previous scope even on a synchronous exception or an early return.
[HarmonyPatch(typeof(KoboldClient), nameof(KoboldClient.Generate), new[] { typeof(GenParams) })]
internal static class GenerationScope
{
    [ThreadStatic] private static Scope current;

    internal readonly struct Scope
    {
        internal readonly GenParams? Request;
        internal readonly DateTime Started;

        internal Scope(GenParams request)
        {
            Request = request;
            Started = DateTime.UtcNow;
        }
    }

    [HarmonyPriority(Priority.Last)]
    private static void Prefix(GenParams __0, out Scope __state)
    {
        __state = current;
        current = __0 != null && Plugin.Session?.IsRecording == true ? new Scope(__0) : default;
    }

    [HarmonyPriority(Priority.First)]
    private static void Finalizer(Scope __state) => current = __state;

    internal static DateTime? Take(GenParams? request)
    {
        if (request == null || !ReferenceEquals(request, current.Request))
            return null;

        var started = current.Started;
        current = default;
        return started;
    }
}

[HarmonyPatch(typeof(GenParams), nameof(GenParams.GetJson), new Type[] { })]
internal static class LogKoboldPromptPatch
{
    [HarmonyPriority(Priority.Last)]
    private static void Postfix(GenParams __instance, string __result)
    {
        // No global markers. Token counting and standalone serialization
        // normally return here before inspecting any game or config state.
        if (string.IsNullOrEmpty(__result) || GenerationScope.Take(__instance) is not DateTime queued)
            return;

        Plugin.Session?.Capture(__instance, InferenceServerSetupHandler.Instance?.remoteMode == true
            ? "Remote Kobold /api/v1/generate"
            : "Local Kobold /api/v1/generate", queued);
    }
}
