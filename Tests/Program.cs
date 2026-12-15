using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using KoboldSharp;
using SilverpineMods.LLMPromptLogger;

internal static class Program
{
    private static int checks;
    private static string root = "";
    private static readonly ConcurrentQueue<string> messages = new();
    private static readonly ConcurrentQueue<string> errors = new();
    private static readonly Exception SerializationFailure = new InvalidOperationException("test");
    private static bool failSerialization;
    private static bool breakListener;
    private static int serializations;

    private static void Check(bool result, string name)
    {
        if (!result) throw new InvalidOperationException(name);
        checks++;
    }

    private static int Main()
    {
        root = Path.Combine(Path.GetTempPath(), "PromptLoggerChecks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            typeof(BepInEx.Paths).GetProperty("BepInExConfigPath")!.SetValue(null, Path.Combine(root, "core.cfg"));
            Check(Type.GetType("Mono.Runtime") != null, "expected Unity Mono");
            Run();
            Console.WriteLine($"Passed {checks} prompt logging checks.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
        finally
        {
            Plugin.Session?.Shutdown();
            Directory.Delete(root, true);
        }
    }

    private static T Blank<T>() => (T)FormatterServices.GetUninitializedObject(typeof(T));

    private static GenParams Request(string prompt)
    {
        var request = Blank<GenParams>();
        request.prompt = prompt;
        request.grammar = "one\ntwo";
        request.max_length = 511;
        request.isDialog = true;
        request.server_key = "synthetic-secret";
        return request;
    }

    private static void Run()
    {
        var source = new ManualLogSource("prompt checks");
        source.LogEvent += (_, e) =>
        {
            if (breakListener) throw new IOException("broken listener");
            (e.Level == LogLevel.Error ? errors : messages).Enqueue((string)e.Data);
        };
        var config = new ConfigFile(Path.Combine(root, "test.cfg"), false) { SaveOnConfigSet = false };
        PromptLog log = Plugin.Session = new PromptLog(config, source, root, 123);
        var enabled = config.Bind("General", "Enabled", true);
        var file = config.Bind("Output", "WriteToFile", true);
        var mirror = config.Bind("Output", "WriteToBepInExLog", true);
        var directory = config.Bind("Output", "Directory", "LLMPromptLogs");
        file.Value = false;
        mirror.Value = false;
        var p = Request("disabled");
        log.Capture(p, "test");
        enabled.Value = false;
        mirror.Value = file.Value = true;
        log.Capture(p, "test");
        enabled.Value = true;
        log.Capture(null, "test");
        Check(messages.IsEmpty && !Directory.Exists(Path.Combine(root, "LLMPromptLogs")), "no disabled output");
        file.Value = false;
        Hooks();
        Check(!Directory.Exists(Path.Combine(root, "LLMPromptLogs")), "BepInEx alone creates no file");
        Check(!messages.Any(m => m.Contains("synthetic-secret")), "server key excluded");
        Check(errors.IsEmpty, "no hook errors");

        file.Value = true;
        directory.Value = "  ";
        string large = new string('x', 66197) + "\r\n猫🐾\t  ";
        p = Request(large);
        log.Capture(p, "test");
        string copy = messages.Last();
        Check(copy.Contains(large) && copy.Contains("Prompt chars:    " + large.Length), "full large prompt");
        p.prompt = "mutated";
        p.grammar = "mutated";
        breakListener = true;
        log.Capture(Request("listener failure"), "test");
        breakListener = false;
        directory.Value = Path.Combine(root, "other");
        log.Capture(Request("recovered listener"), "test");
        Check(messages.Last().Contains("recovered listener"), "listener recovers");
        mirror.Value = false;
        int before = messages.Count;
        log.Capture(Request("only file\n"), "test");
        file.Value = false;
        string other = Path.Combine(root, "other");
        Check(SpinWait.SpinUntil(() =>
        {
            if (!Directory.Exists(other)) return false;
            string? name = Directory.GetFiles(other).SingleOrDefault();
            if (name == null) return false;
            try
            {
                using var handle = new FileStream(name, FileMode.Open, FileAccess.Read, FileShare.None);
                using var input = new StreamReader(handle);
                return input.ReadToEnd().Contains("only file");
            }
            catch (IOException) { return false; }
        }, 3000), "switching off closes the session log while running");
        log.Capture(Request("disabled again"), "test");
        file.Value = true;
        log.Capture(Request("file resumed"), "test");
        log.Shutdown();
        log.Shutdown();
        log.Capture(Request("after shutdown"), "test");
        Check(messages.Count == before, "file only");
        string path = Directory.GetFiles(Path.Combine(root, "LLMPromptLogs")).Single();
        Check(!File.ReadAllBytes(path).Take(3).SequenceEqual(new byte[] { 239, 187, 191 }), "UTF-8 without BOM");
        string first = File.ReadAllText(path);
        Check(first.StartsWith(copy.Substring(Environment.NewLine.Length), StringComparison.Ordinal)
            && !first.Contains("mutated") && !first.Contains("synthetic-secret"), "immutable matching snapshot");
        Check(first.Contains("listener failure") && !first.Contains("recovered listener"), "listeners isolated");
        string next = File.ReadAllText(Path.Combine(root, "other", Path.GetFileName(path)));
        Check(next.Contains("recovered listener") && next.Contains("only file\n---") &&
            !next.Contains("after shutdown"), "new directory and shutdown drain");
        Check(next.Contains("file resumed") && !next.Contains("disabled again"), "append after re-enable");
        Check(errors.IsEmpty, "no unexpected logging errors");

        FailureAndConcurrency(config, source);
        Saturation();
        FileLockRecovery();
        StartupAndQuit(config, source);
    }

    private static bool ReplaceProvider(GenParams __0, ref Task<APIModelHandler.ChatCompletionsReponse> __result)
    {
        __0.prompt = "endpoint rewrote input";
        __result = Task.FromResult(new APIModelHandler.ChatCompletionsReponse());
        return false;
    }

    private static void AdjustBudget(GenParams __0) => __0.max_length = 1024;
    private static void ObserveSerialization()
    {
        ++serializations;
        if (failSerialization) throw SerializationFailure;
    }

    private static void Hooks()
    {
        var api = AccessTools.Method(typeof(APIModelHandler), nameof(APIModelHandler.GetChatCompletion));
        var budget = new Harmony("renegadex.silverpine.npcresponsemultiplier");
        var provider = new Harmony("com.silverpine.novelai-endpoint");
        var observe = new Harmony("test.promptlogger.serializer");
        var logger = new Harmony(Plugin.PluginGuid);
        try
        {
            var body = AccessTools.Method(typeof(KoboldClient), nameof(KoboldClient.Generate))
                .GetCustomAttribute<AsyncStateMachineAttribute>()!.StateMachineType.GetMethod("MoveNext", AccessTools.all);
            var getJson = AccessTools.Method(typeof(GenParams), nameof(GenParams.GetJson));
            var originalCode = PatchProcessor.GetOriginalInstructions(body);
            Check(originalCode.Count(i => i.Calls(getJson)) == 2 &&
                originalCode.Count(i => i.Calls(api)) == 1, "both generation sites and one API handoff");
            var p = Request("direct API");
            string original = p.GetJson();
            provider.Patch(api, prefix: new HarmonyMethod(typeof(Program), nameof(ReplaceProvider)));
            logger.PatchAll(typeof(Plugin).Assembly);
            budget.Patch(api, prefix: new HarmonyMethod(typeof(Program), nameof(AdjustBudget)) { priority = Priority.First });
            var hooks = logger.GetPatchedMethods().ToArray();
            Check(hooks.Contains(api) && !hooks.Contains(body) && hooks.Contains(getJson)
                && hooks.Contains(AccessTools.Method(typeof(KoboldClient), "Generate")), "installed Harmony targets");
            Check(APIModelHandler.GetChatCompletion(p).IsCompleted && p.prompt == "endpoint rewrote input", "provider runs");
            Check(messages.Count == 1 && messages.Single().Contains("direct API") &&
                messages.Single().Contains("Max length:      1024") && messages.Single().Contains("#000001"), "API order");
            observe.Patch(getJson, prefix: new HarmonyMethod(typeof(Program), nameof(ObserveSerialization)));
            p = Request("direct API");
            Check(p.GetJson() == original && messages.Count == 1, "unrelated serialization ignored");
            var server = InferenceServerSetupHandler.Instance = Blank<InferenceServerSetupHandler>();
            observe.Patch(AccessTools.Method(typeof(Program), nameof(SerializeInScope)),
                prefix: new HarmonyMethod(typeof(GenerationScope), "Prefix"),
                finalizer: new HarmonyMethod(typeof(GenerationScope), "Finalizer"));
            server.remoteMode = true;
            Check(SerializeInScope(p) == original && messages.Last().Contains("Remote Kobold"),
                "remote unchanged");
            server.remoteMode = false;
            Check(SerializeInScope(p) == original && messages.Last().Contains("Local Kobold")
                && messages.Count == 3 && serializations == 3, "local retry and serializer patches");
            failSerialization = true;
            try { SerializeInScope(p); throw new Exception("missing serialization failure"); }
            catch (Exception error) when (ReferenceEquals(error, SerializationFailure)) { }
            failSerialization = false;
            Check(p.GetJson() == original && messages.Count == 3, "no stale capture after failure");
            observe.Patch(AccessTools.Method(typeof(Program), nameof(NestedScope)),
                prefix: new HarmonyMethod(typeof(GenerationScope), "Prefix"),
                finalizer: new HarmonyMethod(typeof(GenerationScope), "Finalizer"));
            NestedScope(p);
            Check(messages.Count == 5 && messages.ElementAt(3).Contains("inner") &&
                messages.Last().Contains("direct API"), "nested calls restore the parent and consume markers once");
            observe.Patch(AccessTools.Method(typeof(Program), nameof(ConcurrentScope)),
                prefix: new HarmonyMethod(typeof(GenerationScope), "Prefix"),
                finalizer: new HarmonyMethod(typeof(GenerationScope), "Finalizer"));
            using var ready = new Barrier(2);
            var shared = Request("same instance");
            Task.WaitAll(Task.Run(() => ConcurrentScope(shared, ready)),
                Task.Run(() => ConcurrentScope(shared, ready)));
            Check(messages.Count == 7 && messages.Skip(5).All(m => m.Contains("same instance")),
                "two concurrent invocations sharing parameters are independent");
            NativeGeneration(server);
        }
        finally
        {
            observe.UnpatchSelf();
            logger.UnpatchSelf();
            provider.UnpatchSelf();
            budget.UnpatchSelf();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string SerializeInScope(GenParams p) => p.GetJson();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void NestedScope(GenParams p)
    {
        Request("unrelated").GetJson();
        SerializeInScope(Request("inner"));
        p.GetJson();
        p.GetJson();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ConcurrentScope(GenParams p, Barrier ready)
    {
        if (!ready.SignalAndWait(5000)) throw new TimeoutException();
        // FullSerializer itself cannot serialize concurrently.
        lock (p) p.GetJson();
    }

    // Stop after the native code has built its request but before sending
    // anything. The injected HttpClient has no network transport.
    private sealed class StopTransport : HttpMessageHandler
    {
        internal string Body = "";
        internal string Path = "";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken token)
        {
            Body = message.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            Path = message.RequestUri.AbsolutePath;
            if (Path == "/api/extra/tokencount")
                return Task.FromResult(new HttpResponseMessage { Content = new StringContent("{\"value\":17}") });
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest));
        }
    }

    private static void NativeGeneration(InferenceServerSetupHandler server)
    {
        server.activeModelDefinition = Blank<LegacyJSON_ModelDefinition>();
        var stop = new StopTransport();
        using var http = new HttpClient(stop);
        var client = new KoboldClient("http://localhost", http);
        var p = Request("native generation ");
        var before = messages.Count;
        try { client.Generate(p).GetAwaiter().GetResult(); throw new Exception("expected HTTP error"); }
        catch (HttpRequestException) { }
        Check(stop.Path == "/api/v1/generate" && stop.Body == p.GetJson() && stop.Body.Contains("synthetic-secret"),
            "native generation reaches the test handler with unchanged JSON");
        Check(messages.Count == before + 1 && messages.Last().Contains("native generation" + Environment.NewLine)
            && !messages.Last().Contains("synthetic-secret"), "game trims space first, capture exactly once");
        failSerialization = true;
        try { client.Generate(p).GetAwaiter().GetResult(); throw new Exception("expected original error"); }
        catch (Exception error) when (ReferenceEquals(error, SerializationFailure)) { }
        failSerialization = false;
        Check(client.GetTokenCount(p).GetAwaiter().GetResult() == 17 &&
            stop.Path == "/api/extra/tokencount" && messages.Count == before + 1,
            "real token-count serialization ignored after failed generation");
        server.apiMode = true;
        Check(client.GetTokenCount(p).Result > 0 && messages.Count == before + 1, "token counting ignored");
        // Native Generate expects a nonempty choice, so the empty fake reply
        // fails after the API handoff and must still produce just one log.
        var result = client.Generate(p);
        Check(result.IsFaulted && result.Exception!.GetBaseException() is ArgumentOutOfRangeException
            && messages.Count == before + 2 && messages.Last().Contains("API chat/completions"), "native API path");
        server.apiMode = false;
    }

    private static void Saturation()
    {
        using var blocked = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        int warnings = 0;
        var context = new AsyncLocal<string> { Value = "foreground" };
        string? inherited = "pending";
        var file = new SessionFile(root, 777, message =>
        {
            if (message.Contains("queue full")) Interlocked.Increment(ref warnings);
            else { inherited = context.Value; blocked.Set(); resume.Wait(5000); }
        });
        var entry = new PromptEntry(1, Request("pending"), "test", null);
        file.Enqueue("blocked", entry);
        Check(blocked.Wait(2000), "failed writer can be stalled separately");
        try
        {
            Check(inherited == null && context.Value == "foreground", "worker isolated from caller's dialogue scope");
            for (int i = 0; i < 140; i++) file.Enqueue("bounded", entry);
            Check(warnings == 1, "queue overflow warning emitted once");
        }
        finally { resume.Set(); }
        Check(file.Finish(), "drain blocked queue on exit");
        Check(Regex.Matches(File.ReadAllText(Path.Combine(root, "bounded", file.FileName)), "LLM REQUEST #").Count == 128,
            "bounded nonblocking queue retains all accepted entries");
    }

    private static void FileLockRecovery()
    {
        using var failure = new ManualResetEventSlim();
        var file = new SessionFile(root, 888, _ => failure.Set());
        string path = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "locked")).FullName, file.FileName);
        using (new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            file.Enqueue("locked", new PromptEntry(1, Request("blocked message"), "test", null));
            Check(failure.Wait(3000), "sharing violation reported");
        }
        file.Enqueue("locked", new PromptEntry(2, Request("unlocked message"), "test", null));
        Check(file.Finish(), "recovered writer drains");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        using var reader = new StreamReader(stream);
        var text = reader.ReadToEnd();
        Check(text.Contains("unlocked message") && !text.Contains("blocked message"), "retry and close file handle");
    }

    private static void StartupAndQuit(ConfigFile config, ManualLogSource source)
    {
        typeof(BepInEx.Paths).GetProperty("BepInExRootPath")!.SetValue(null, root);
        config.Bind("Output", "Directory", "LLMPromptLogs").Value = "lifecycle";
        var plugin = Blank<Plugin>();
        AccessTools.Field(typeof(BepInEx.BaseUnityPlugin), "<Config>k__BackingField").SetValue(plugin, config);
        AccessTools.Field(typeof(BepInEx.BaseUnityPlugin), "<Logger>k__BackingField").SetValue(plugin, source);
        var harmony = new Harmony(Plugin.PluginGuid);
        try
        {
            AccessTools.Method(typeof(Plugin), "Awake").Invoke(plugin, null);
            Check(harmony.GetPatchedMethods().Count() == 3 && Plugin.Session!.IsRecording,
                "production bootstrap installs three hooks");
            Check(AccessTools.Method(typeof(Plugin), "OnDestroy") == null, "no premature teardown");
            Plugin.Session!.Capture(Request("last entry"), "test");
            AccessTools.Method(typeof(UnityEngine.Application), "Internal_ApplicationQuit").Invoke(null, null);
            Check(!Plugin.Session.IsRecording &&
                File.ReadAllText(Directory.GetFiles(Path.Combine(root, "lifecycle")).Single()).Contains("last entry"),
                "Unity quit drains writer");
        }
        finally { harmony.UnpatchSelf(); }
    }

    // Run separately under .NET. Unity Mono implements the counter as a zero stub.
    internal static void AllocationCheck()
    {
        var allocated = (Func<long>)Delegate.CreateDelegate(typeof(Func<long>),
            typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread")!);
        long Measure(int size, bool mirror)
        {
            var p = Request(new string('a', size));
            long start = allocated();
            for (int i = 0; i < 32; i++)
            {
                var entry = new PromptEntry(i, p, "test", null);
                entry.WriteTo(TextWriter.Null);
                if (mirror) GC.KeepAlive(entry.ForBepInEx());
            }
            return (allocated() - start) / 32;
        }
        Measure(128, true);
        long small = Measure(128, false), large = Measure(66197, false), mirror = Measure(66197, true);
        Console.WriteLine($"Allocated bytes per entry (formatting only): file 128 chars {small}, file 66197 chars {large}, both 66197 chars {mirror}");
        Check(large <= small + 1024, "file formatting allocations independent of prompt length");
        Check(mirror > large + 66197 && mirror < large + 2 * 66197 + 4096, "one prompt-sized string for mirror");
    }

    private static void FailureAndConcurrency(ConfigFile config, ManualLogSource source)
    {
        var directory = config.Bind("Output", "Directory", "LLMPromptLogs");
        var mirror = config.Bind("Output", "WriteToBepInExLog", true);
        directory.Value = "blocked";
        File.WriteAllText(Path.Combine(root, "blocked"), "fixture");
        var log = Plugin.Session = new PromptLog(config, source, root, 456);
        mirror.Value = true;
        log.Capture(Request("mirror survives"), "test");
        log.Capture(Request("still blocked"), "test");
        Check(messages.Last().Contains("still blocked"), "mirror independent of disk errors");
        directory.Value = "recovery";
        mirror.Value = false;
        Parallel.For(0, 64, i => log.Capture(Request("unique " + i), "test"));
        log.Shutdown();
        Check(errors.Count == 1 && errors.Single().Contains("write failed"), "one warning per file failure streak");
        string text = File.ReadAllText(Directory.GetFiles(Path.Combine(root, "recovery")).Single());
        var blocks = Regex.Matches(text, @"(?ms)^=+ LLM REQUEST #(\d+) =+.*?^-+ PROMPT BEGIN -+\r?\n(.*?)^-+ PROMPT END");
        Check(blocks.Count == 64 && blocks.Cast<Match>().Select(m => m.Groups[1].Value).Distinct().Count() == 64,
            "unique concurrent request IDs");
        Check(blocks.Cast<Match>().Select(m => m.Groups[2].Value.Trim()).OrderBy(x => x)
            .SequenceEqual(Enumerable.Range(0, 64).Select(i => "unique " + i).OrderBy(x => x)), "no torn entries");
    }
}
