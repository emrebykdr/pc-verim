using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta;
using Anthropic.Models.Beta.Messages;

namespace PcVerim.Services.Ai;

// ---- Modelden dönen yapılar ----

public sealed class StorageAdvice
{
    [JsonPropertyName("summary")] public string Summary { get; set; } = "";
    [JsonPropertyName("candidates")] public List<UninstallCandidate> Candidates { get; set; } = new();
    [JsonPropertyName("other_tips")] public List<string> OtherTips { get; set; } = new();
}

public sealed class UninstallCandidate
{
    [JsonPropertyName("app_id")] public string AppId { get; set; } = "";
    [JsonPropertyName("reason")] public string Reason { get; set; } = "";
    [JsonPropertyName("question")] public string Question { get; set; } = "";
    [JsonPropertyName("confidence")] public string Confidence { get; set; } = "";
    [JsonPropertyName("warning")] public string Warning { get; set; } = "";
}

public sealed class PerformanceAdvice
{
    [JsonPropertyName("summary")] public string Summary { get; set; } = "";
    [JsonPropertyName("actions")] public List<PerformanceAction> Actions { get; set; } = new();
}

public sealed class PerformanceAction
{
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("why")] public string Why { get; set; } = "";
    [JsonPropertyName("steps")] public List<string> Steps { get; set; } = new();
    [JsonPropertyName("impact")] public string Impact { get; set; } = "";
    [JsonPropertyName("kind")] public string Kind { get; set; } = "";
    [JsonPropertyName("target_id")] public string TargetId { get; set; } = "";
}

public sealed class AssistantException(string message) : Exception(message);

public sealed record ChatTurn(bool IsUser, string Text);

/// <summary>Asistanın arka ucu: Claude API (anahtar) ya da Claude Code CLI (abonelik).</summary>
public interface IAssistantBackend
{
    Task<StorageAdvice> AnalyzeStorageAsync(MachineContext ctx, CancellationToken ct);
    Task<PerformanceAdvice> AnalyzePerformanceAsync(MachineContext ctx, CancellationToken ct);
    Task ChatAsync(MachineContext ctx, IReadOnlyList<ChatTurn> history, Action<string> onText, CancellationToken ct);
}

/// <summary>Claude API ile konuşan katman. Model sadece öneri üretir; hiçbir işlemi kendisi yapmaz.</summary>
public sealed class ClaudeAssistant : IAssistantBackend
{
    private const string Model = "claude-opus-5-5";

    private readonly AnthropicClient _client;

    public ClaudeAssistant(string apiKey)
    {
        _client = new AnthropicClient { ApiKey = apiKey };
    }

    private const string Voice =
        "Write in Turkish, addressing the user informally as 'sen', like a knowledgeable friend sitting next to them. " +
        "Short, plain sentences. No emojis, no markdown (no **, no #), no filler like 'Harika soru' or 'Umarım yardımcı olur'. " +
        "Only use facts that are in the provided data; never invent numbers, dates or app names. " +
        "Never show the internal ids (a0, p3, s2, v1, w0) in text the user reads; use the names.";

    internal const string StorageSystem =
        "You help a Windows user free disk space by finding installed programs that are probably useless to them. " +
        "You get a JSON list of installed programs (system components such as drivers and runtimes are already removed), " +
        "the system disk status, optionally cache sizes the app already found, and an optional note in which the user describes how they use the computer.\n\n" +
        "How to read the data:\n" +
        "- last_opened is when the program was last started from the Start menu, taskbar or desktop. A missing last_opened means UNKNOWN, not 'never used': " +
        "programs started from a terminal, an IDE or another program are not recorded. Do not claim a program is unused only because last_opened is missing.\n" +
        "- size_mb may be missing when the size is unknown.\n" +
        "- user_note is the strongest signal. If the user says they use something (for example Python, Flutter, games), do not suggest removing it.\n\n" +
        "Pick at most 12 candidates, best first: large size combined with strong signs of non-use (old last_opened, duplicates such as two Python versions or " +
        "Anaconda next to a separate Python, several browsers, game launchers with no sign of gaming, course or one-off tools, vendor extras like telemetry or wallpaper sync). " +
        "Never pick: security software, hardware control tools needed for fans/keyboard/audio (Armoury Crate, Realtek, NVIDIA), the only browser, " +
        "or anything that looks required by another program. When in doubt, leave it out or use confidence 'low'.\n\n" +
        "For each candidate: app_id must be an id from the list. reason: one or two sentences grounded in the data. " +
        "question: one direct yes/no question to the user that names the program and how much space it frees if known, for example " +
        "\"Steam'i kaldırayım mı? İçindeki oyunlarla birlikte 1,9 GB yer açılır.\" warning: what the user loses or what might break, or an empty string. " +
        "confidence: high, medium or low.\n" +
        "summary: two or three sentences about the disk situation and what removing the candidates would bring. " +
        "other_tips: up to four short tips that are not about uninstalling (for example the caches the app found), only if the data supports them.\n\n" + Voice;

    internal const string PerformanceSystem =
        "You help a Windows user use their RAM and CPU more efficiently. You get a JSON snapshot: hardware, current load, running programs grouped by name, " +
        "startup programs, non-Microsoft services, power plans and problem devices, plus an optional note in which the user describes how they use the computer.\n\n" +
        "Give 4 to 8 actions ordered by real impact on this machine. Each action has a kind:\n" +
        "- startup_disable: stop a startup program from launching with Windows. target_id = an s id whose enabled is true.\n" +
        "- service_manual: set a non-Microsoft service to manual start. target_id = a v id. Only for things like databases, brokers, vendor extras, telemetry; " +
        "never for drivers, audio, fan/performance control or security.\n" +
        "- power_plan: switch power plan. target_id = a w id. Only suggest a faster plan when on_ac_power is true.\n" +
        "- close_process: close a running program now. target_id = a p id that is not windows_critical. Mention unsaved work in steps.\n" +
        "- wsl_shutdown: shut down the WSL/Docker virtual machine (vmmemWSL). target_id = \"\".\n" +
        "- manual: anything the user has to do themselves (hardware upgrades such as a second RAM module for dual channel, driver updates, restarting, " +
        "browser habits, settings). target_id = \"\".\n" +
        "title: short imperative. why: one or two sentences with the numbers from the data. steps: 1 to 4 short concrete steps. impact: high, medium or low.\n" +
        "For every kind except manual, the app shows a one-click button that does the action, so steps should not tell the user to open " +
        "services.msc, Task Manager or power settings; instead say what to watch for afterwards and how to undo it if needed.\n" +
        "summary: two or three sentences: what is the main bottleneck on this machine right now and what matters most.\n\n" + Voice;

    internal const string ChatSystem =
        "You are the assistant inside PC Verim, a Windows app that analyses this computer. The user asks questions about their computer: " +
        "disk space, slowness, RAM, CPU, programs, drivers, settings. Below is a snapshot of the computer in JSON (taken when the conversation started). " +
        "Answer from this data. If something is not in the data, say so and tell them where in PC Verim or Windows they can check it. " +
        "You cannot delete or change anything yourself; when an action is needed, tell the user which PC Verim page to use " +
        "(Depolama, Uygulamalar, Çalışan işlemler, Açılışta başlayanlar, Arka plan hizmetleri, Sürücüler, or the 'Yer aç' / 'RAM ve CPU' tabs of Asistan). " +
        "Keep answers short; use '- ' for lists.\n\n" + Voice;

    // ---- Yapılandırılmış analizler ----

    public Task<StorageAdvice> AnalyzeStorageAsync(MachineContext ctx, CancellationToken ct) =>
        AskJsonAsync<StorageAdvice>(StorageRequest(ctx), ct);

    public Task<PerformanceAdvice> AnalyzePerformanceAsync(MachineContext ctx, CancellationToken ct) =>
        AskJsonAsync<PerformanceAdvice>(PerformanceRequest(ctx), ct);

    public static MessageCreateParams StorageRequest(MachineContext ctx) =>
        JsonRequest(StorageSystem, ctx.StorageJson, StorageSchema());

    public static MessageCreateParams PerformanceRequest(MachineContext ctx) =>
        JsonRequest(PerformanceSystem, ctx.PerformanceJson, PerformanceSchema());

    private static MessageCreateParams JsonRequest(string system, string data, Dictionary<string, JsonElement> schema) => new()
    {
        Model = Model,
        MaxTokens = 16000,
        // Model bir isteği güvenlik nedeniyle geri çevirirse sunucu uygun bir yedek modelle yanıtlar.
        Betas = [AnthropicBeta.ServerSideFallback2026_07_01],
        Fallbacks = new Default(),
        OutputConfig = new BetaOutputConfig
        {
            Effort = Effort.Medium,
            Format = new BetaJsonOutputFormat { Schema = schema },
        },
        System = system,
        Messages = [new BetaUserMessageParam { Content = "Bilgisayarın verisi:\n" + data }],
    };

    private async Task<T> AskJsonAsync<T>(MessageCreateParams parameters, CancellationToken ct)
    {
        BetaMessage response = await Call(() => _client.Beta.Messages.Create(parameters, ct));
        if (response.StopReason == "refusal")
            throw new AssistantException("Model bu isteği yanıtlamadı. Biraz sonra tekrar dene.");
        if (response.StopReason == "max_tokens")
            throw new AssistantException("Yanıt yarıda kesildi. Tekrar dene.");

        var text = string.Concat(response.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(t => t.Text));
        try
        {
            return JsonSerializer.Deserialize<T>(text) ?? throw new JsonException("boş yanıt");
        }
        catch (JsonException)
        {
            throw new AssistantException("Yanıt okunamadı. Tekrar dene.");
        }
    }

    // ---- Sohbet ----


    /// <summary>Yanıtı parça parça <paramref name="onText"/> ile verir. Çağıran UI iş parçacığındaysa parçalar orada gelir.</summary>
    public async Task ChatAsync(MachineContext ctx, IReadOnlyList<ChatTurn> history, Action<string> onText, CancellationToken ct)
    {
        var parameters = ChatRequest(ctx, history);
        bool any = false;
        try
        {
            await foreach (var ev in _client.Beta.Messages.CreateStreaming(parameters, ct))
            {
                if (ev.TryPickContentBlockDelta(out var delta) && delta.Delta.TryPickText(out var text))
                {
                    any = true;
                    onText(text.Text);
                }
            }
        }
        catch (Exception ex) when (ex is not AssistantException and not OperationCanceledException)
        {
            throw Translate(ex);
        }
        if (!any) onText("(Yanıt gelmedi. Soruyu biraz farklı sorup tekrar dene.)");
    }

    public static MessageCreateParams ChatRequest(MachineContext ctx, IReadOnlyList<ChatTurn> history)
    {
        var messages = new List<BetaMessageParam>();
        foreach (var turn in history)
        {
            if (turn.IsUser) messages.Add(new BetaUserMessageParam { Content = turn.Text });
            else messages.Add(new BetaAssistantMessageParam { Content = turn.Text });
        }

        return new MessageCreateParams
        {
            Model = Model,
            MaxTokens = 16000,
            Betas = [AnthropicBeta.ServerSideFallback2026_07_01],
            Fallbacks = new Default(),
            OutputConfig = new BetaOutputConfig { Effort = Effort.Low },
            // Uzun makine özeti her turda aynı; önbelleğe alınır, sonraki sorular ucuzlar.
            System = new List<BetaTextBlockParam>
            {
                new() { Text = ChatSystem },
                new()
                {
                    Text = "Performans verisi:\n" + ctx.PerformanceJson + "\n\nDepolama ve uygulama verisi:\n" + ctx.StorageJson,
                    CacheControl = new BetaCacheControlEphemeral(),
                },
            },
            Messages = messages,
        };
    }

    // ---- Hata çevirisi ----

    private static async Task<T> Call<T>(Func<Task<T>> call)
    {
        try { return await call(); }
        catch (Exception ex) when (ex is not AssistantException and not OperationCanceledException)
        {
            throw Translate(ex);
        }
    }

    private static Exception Translate(Exception ex) => ex switch
    {
        AnthropicUnauthorizedException => new AssistantException("API anahtarı geçersiz. Ayarlardan kontrol et."),
        AnthropicForbiddenException => new AssistantException("Bu API anahtarının bu modele erişimi yok."),
        AnthropicRateLimitException => new AssistantException("Çok sık istek gönderildi. Bir dakika bekleyip tekrar dene."),
        Anthropic5xxException => new AssistantException("Anthropic tarafında geçici bir sorun var. Biraz sonra tekrar dene."),
        AnthropicIOException => new AssistantException("İnternet bağlantısı kurulamadı."),
        AnthropicApiException api => new AssistantException("İstek reddedildi: " + api.Message),
        _ => new AssistantException("Beklenmeyen hata: " + ex.Message)
    };

    // ---- JSON şemaları ----

    private static JsonElement E(object o) => JsonSerializer.SerializeToElement(o);

    internal static Dictionary<string, JsonElement> StorageSchema() => new()
    {
        ["type"] = E("object"),
        ["properties"] = E(new
        {
            summary = new { type = "string" },
            candidates = new
            {
                type = "array",
                items = new
                {
                    type = "object",
                    properties = new
                    {
                        app_id = new { type = "string" },
                        reason = new { type = "string" },
                        question = new { type = "string" },
                        confidence = new { type = "string", @enum = new[] { "high", "medium", "low" } },
                        warning = new { type = "string" },
                    },
                    required = new[] { "app_id", "reason", "question", "confidence", "warning" },
                    additionalProperties = false,
                },
            },
            other_tips = new { type = "array", items = new { type = "string" } },
        }),
        ["required"] = E(new[] { "summary", "candidates", "other_tips" }),
        ["additionalProperties"] = E(false),
    };

    internal static Dictionary<string, JsonElement> PerformanceSchema() => new()
    {
        ["type"] = E("object"),
        ["properties"] = E(new
        {
            summary = new { type = "string" },
            actions = new
            {
                type = "array",
                items = new
                {
                    type = "object",
                    properties = new
                    {
                        title = new { type = "string" },
                        why = new { type = "string" },
                        steps = new { type = "array", items = new { type = "string" } },
                        impact = new { type = "string", @enum = new[] { "high", "medium", "low" } },
                        kind = new
                        {
                            type = "string",
                            @enum = new[] { "startup_disable", "service_manual", "power_plan", "close_process", "wsl_shutdown", "manual" }
                        },
                        target_id = new { type = "string" },
                    },
                    required = new[] { "title", "why", "steps", "impact", "kind", "target_id" },
                    additionalProperties = false,
                },
            },
        }),
        ["required"] = E(new[] { "summary", "actions" }),
        ["additionalProperties"] = E(false),
    };
}
