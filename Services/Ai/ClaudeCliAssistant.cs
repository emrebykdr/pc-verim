using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace PcVerim.Services.Ai;

/// <summary>
/// Claude Code CLI'yi arayüzsüz modda (-p) çalıştırarak kullanıcının Claude aboneliğiyle konuşur; API anahtarı gerekmez.
/// --safe-mode: kullanıcının eklentileri, hook'ları ve CLAUDE.md dosyaları yüklenmez (cevaplara karışmasın).
/// --tools "": model hiçbir araç (dosya, komut) kullanamaz, sadece metin üretir.
/// </summary>
public sealed class ClaudeCliAssistant(string exe) : IAssistantBackend
{
    private const string Model = "claude-opus-5-5";

    // Eski CLI sürümleri yeni modeli tanımaz; o zaman CLI'nin kendi "opus" takma adına düşeriz.
    private static string? _fallbackModel;

    /// <summary>Yedek modele düşüldüyse kullanıcıya gösterilecek not.</summary>
    public static string? UpgradeHint { get; private set; }

    private sealed class ModelUnsupportedException(string message) : Exception(message);

    private static async Task<T> WithModelFallback<T>(Func<Task<T>> run)
    {
        try
        {
            return await run();
        }
        catch (ModelUnsupportedException ex) when (_fallbackModel == null)
        {
            _fallbackModel = "opus";
            UpgradeHint = "Claude Code sürümün en yeni modeli (Claude Opus 5.5) desteklemediği için bir önceki Opus kullanıldı. " +
                          "Güncellemek için bir terminalde: claude update" + (ex.Message.Contains("2.1.") ? $" ({Short(ex.Message)})" : "");
            return await run();
        }
        catch (ModelUnsupportedException ex)
        {
            throw new AssistantException("Claude Code bu modeli desteklemiyor: " + Short(ex.Message));
        }
    }

    private static bool IsModelUnsupported(string message)
    {
        var m = message.ToLowerInvariant();
        return m.Contains("does not support this model") ||
               (m.Contains("model") && (m.Contains("not supported") || m.Contains("not available") || m.Contains("not found") || m.Contains("invalid model")));
    }

    private static readonly string WorkDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcVerim", "cli");

    // ---- Bulma ----

    public static string? FindExecutable()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new List<string>
        {
            Path.Combine(home, ".local", "bin", "claude.exe"),
            Path.Combine(appData, "npm", "node_modules", "@anthropic-ai", "claude-code", "bin", "claude.exe"),
            Path.Combine(local, "Programs", "claude", "claude.exe"),
        };
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var d = dir.Trim().Trim('"');
            candidates.Add(Path.Combine(d, "claude.exe"));
            // npm kurulumunda PATH'te sadece claude.cmd olur; asıl exe yanındaki node_modules içindedir
            if (File.Exists(Path.Combine(d, "claude.cmd")))
                candidates.Add(Path.Combine(d, "node_modules", "@anthropic-ai", "claude-code", "bin", "claude.exe"));
        }
        return candidates.FirstOrDefault(File.Exists);
    }

    public static async Task<string?> VersionAsync(string exe)
    {
        try
        {
            var psi = new ProcessStartInfo(exe, "--version")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            using var p = Process.Start(psi)!;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var text = await p.StandardOutput.ReadToEndAsync(cts.Token);
            await p.WaitForExitAsync(cts.Token);
            return p.ExitCode == 0 ? text.Trim() : null;
        }
        catch
        {
            return null;
        }
    }

    // ---- Analizler ----

    public Task<StorageAdvice> AnalyzeStorageAsync(MachineContext ctx, CancellationToken ct) =>
        AskJsonAsync<StorageAdvice>(ClaudeAssistant.StorageSystem, ctx.StorageJson, ClaudeAssistant.StorageSchema(), ct);

    public Task<PerformanceAdvice> AnalyzePerformanceAsync(MachineContext ctx, CancellationToken ct) =>
        AskJsonAsync<PerformanceAdvice>(ClaudeAssistant.PerformanceSystem, ctx.PerformanceJson, ClaudeAssistant.PerformanceSchema(), ct);

    /// <summary>Bağlantıyı denemek için en küçük istek.</summary>
    public Task<string> PingAsync(CancellationToken ct) => WithModelFallback(async () =>
    {
        var args = BaseArgs("low");
        args.AddRange(["--output-format", "json", "--system-prompt", "Kısa cevap ver."]);
        using var doc = await RunJsonAsync(args, "Sadece 'Bağlantı tamam' yaz.", ct);
        return doc.RootElement.TryGetProperty("result", out var r) ? r.GetString() ?? "" : "";
    });

    private static List<string> BaseArgs(string effort) =>
        ["-p", "--safe-mode", "--tools", "", "--model", _fallbackModel ?? Model, "--effort", effort, "--no-session-persistence"];

    private Task<T> AskJsonAsync<T>(string system, string data, Dictionary<string, JsonElement> schema, CancellationToken ct) =>
        WithModelFallback(() => AskJsonOnceAsync<T>(system, data, schema, ct));

    private async Task<T> AskJsonOnceAsync<T>(string system, string data, Dictionary<string, JsonElement> schema, CancellationToken ct)
    {
        var args = BaseArgs("medium");
        args.AddRange(["--output-format", "json", "--system-prompt", system, "--json-schema", JsonSerializer.Serialize(schema)]);
        using var doc = await RunJsonAsync(args, "Bilgisayarın verisi:\n" + data, ct);
        var root = doc.RootElement;

        try
        {
            if (root.TryGetProperty("structured_output", out var so) && so.ValueKind == JsonValueKind.Object)
                return so.Deserialize<T>() ?? throw new JsonException();
            // Eski sürümler yapılandırılmış çıktıyı metin olarak verebilir
            var text = root.TryGetProperty("result", out var r) ? r.GetString() ?? "" : "";
            int start = text.IndexOf('{'), end = text.LastIndexOf('}');
            if (start >= 0 && end > start) return JsonSerializer.Deserialize<T>(text[start..(end + 1)]) ?? throw new JsonException();
        }
        catch (JsonException) { }
        throw new AssistantException("Claude'un yanıtı okunamadı. Tekrar dene.");
    }

    private async Task<JsonDocument> RunJsonAsync(List<string> args, string stdin, CancellationToken ct)
    {
        var output = new StringBuilder();
        var stderr = await RunAsync(args, stdin, line => output.AppendLine(line), ct);

        // Çıktı tek bir JSON nesnesi; öncesinde uyarı satırı olabilir diye son satırdan okuyoruz
        var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var json = lines.LastOrDefault(l => l.StartsWith('{'));
        if (json == null) throw Translate(stderr.Length > 0 ? stderr : output.ToString());

        var doc = JsonDocument.Parse(json);
        if (IsError(doc.RootElement, out var message))
        {
            doc.Dispose();
            if (IsModelUnsupported(message)) throw new ModelUnsupportedException(message);
            throw Translate(message);
        }
        return doc;
    }

    // ---- Sohbet ----

    public Task ChatAsync(MachineContext ctx, IReadOnlyList<ChatTurn> history, Action<string> onText, CancellationToken ct) =>
        WithModelFallback(async () =>
        {
            await ChatOnceAsync(ctx, history, onText, ct);
            return true;
        });

    private async Task ChatOnceAsync(MachineContext ctx, IReadOnlyList<ChatTurn> history, Action<string> onText, CancellationToken ct)
    {
        var args = BaseArgs("low");
        args.AddRange(["--output-format", "stream-json", "--verbose", "--include-partial-messages", "--system-prompt", ClaudeAssistant.ChatSystem]);

        // CLI tek seferlik çalışıyor; konuşma geçmişini her turda kendimiz gönderiyoruz.
        var sb = new StringBuilder();
        sb.AppendLine("Bilgisayarın verisi (konuşma başında alındı):");
        sb.AppendLine("Performans: " + ctx.PerformanceJson);
        sb.AppendLine("Depolama ve uygulamalar: " + ctx.StorageJson);
        sb.AppendLine();
        if (history.Count > 1)
        {
            sb.AppendLine("Şu ana kadarki konuşma:");
            foreach (var t in history.Take(history.Count - 1))
                sb.AppendLine((t.IsUser ? "Kullanıcı: " : "Sen: ") + t.Text);
            sb.AppendLine();
        }
        sb.AppendLine("Kullanıcının yeni sorusu: " + history[^1].Text);

        bool any = false;
        string? error = null;
        var stderr = await RunAsync(args, sb.ToString(), line =>
        {
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                var type = root.TryGetProperty("type", out var tp) ? tp.GetString() : null;
                if (type == "stream_event"
                    && root.TryGetProperty("event", out var ev)
                    && ev.TryGetProperty("type", out var et) && et.GetString() == "content_block_delta"
                    && ev.TryGetProperty("delta", out var delta)
                    && delta.TryGetProperty("type", out var dt) && dt.GetString() == "text_delta"
                    && delta.TryGetProperty("text", out var text))
                {
                    any = true;
                    onText(text.GetString() ?? "");
                }
                else if (type == "result" && IsError(root, out var message))
                {
                    error = message;
                }
            }
            catch (JsonException) { }
        }, ct);

        if (error != null)
        {
            if (!any && IsModelUnsupported(error)) throw new ModelUnsupportedException(error);
            throw Translate(error);
        }
        if (!any) throw Translate(stderr.Length > 0 ? stderr : "Yanıt gelmedi.");
    }

    // ---- Süreç ----

    /// <summary>CLI'yi çalıştırır, stdin'e veriyi yazar, stdout'u satır satır verir. stderr'i döndürür.</summary>
    private async Task<string> RunAsync(List<string> args, string stdin, Action<string> onLine, CancellationToken ct)
    {
        Directory.CreateDirectory(WorkDir);
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = WorkDir,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false),
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = new Process { StartInfo = psi };
        try
        {
            p.Start();
        }
        catch (Exception ex)
        {
            throw new AssistantException("Claude Code başlatılamadı: " + ex.Message);
        }

        using var reg = ct.Register(() => { try { p.Kill(entireProcessTree: true); } catch { } });
        var errTask = p.StandardError.ReadToEndAsync();

        await p.StandardInput.WriteAsync(stdin);
        p.StandardInput.Close();

        string? line;
        while ((line = await p.StandardOutput.ReadLineAsync()) != null)
        {
            if (line.Length > 0) onLine(line);
        }
        await p.WaitForExitAsync();
        ct.ThrowIfCancellationRequested();
        return (await errTask).Trim();
    }

    private static bool IsError(JsonElement root, out string message)
    {
        message = "";
        bool isError = root.TryGetProperty("is_error", out var e) && e.ValueKind == JsonValueKind.True;
        var subtype = root.TryGetProperty("subtype", out var s) ? s.GetString() : "success";
        if (!isError && subtype == "success") return false;
        message = root.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.String
            ? r.GetString() ?? ""
            : subtype ?? "bilinmeyen hata";
        return true;
    }

    private static AssistantException Translate(string raw)
    {
        var m = raw.Trim();
        var lower = m.ToLowerInvariant();
        if (lower.Contains("login") || lower.Contains("not logged") || lower.Contains("oauth") || lower.Contains("authenticat"))
            return new("Claude Code'da oturum açık değil. Bir terminalde 'claude' yazıp giriş yap, sonra tekrar dene.");
        if (lower.Contains("limit") && (lower.Contains("usage") || lower.Contains("reached") || lower.Contains("reset")))
            return new("Claude kullanım limitin dolmuş. Limit sıfırlanınca tekrar dene. (" + Short(m) + ")");
        if (lower.Contains("model") && (lower.Contains("not") || lower.Contains("invalid") || lower.Contains("available")))
            return new("Bu model aboneliğinde kullanılamıyor: " + Short(m));
        if (lower.Contains("network") || lower.Contains("econn") || lower.Contains("connection"))
            return new("İnternet bağlantısı kurulamadı.");
        return new("Claude Code hata verdi: " + Short(m));
    }

    private static string Short(string s) => s.Length > 300 ? s[..300] + "…" : s;
}
