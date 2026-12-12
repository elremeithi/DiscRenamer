using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DiscRenamer;

/// <summary>
/// Optional connection to a language model you run yourself (Ollama, LM Studio, llama.cpp, vLLM ...).
/// Used only when the rule-based search reader is unsure. The model only reads the search snippets;
/// every answer is checked against those snippets before it is used, so it cannot invent names or dates.
/// </summary>
public static class Ai
{
    // "off", "ratelimited" (only when a search engine is rate-limiting us), "unsure" (default: every unsure result),
    // or "always" (every title: the AI fills every missing value and double-checks what the shops gave)
    public static string Mode = "unsure";
    public static string Style = "ollama";                       // "ollama" or "openai"
    public static string Url = "http://localhost:11434";
    public const string DefaultModel = "qwen3.5:9b";             // 6.1 GB; fits a 12-16 GB graphics card with room to spare
    public static string Model = DefaultModel;
    public static string Key = "";                               // only for OpenAI-compatible servers that need one

    public static bool Enabled => Mode != "off";
    // set when the server can't be reached; the rest of the scan then skips the AI instead of waiting on every title
    public static bool Unreachable;

    static readonly HttpClient Client = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(5) }) { Timeout = TimeSpan.FromSeconds(300) };   // the first answer includes loading the model onto the graphics card
    static readonly object Gate = new();                         // one request at a time; local models are slow

    public class Answer { public string Date = "", Japanese = "", English = ""; }

    const string SystemPrompt =
        "You extract facts about one Japanese DVD/Blu-ray release from web search snippets. " +
        "Reply with JSON only: {\"release_date\":\"YYYY-MM-DD\",\"japanese_name\":\"\",\"english_name\":\"\"}. " +
        "release_date is the disc's sales release date (発売日), never a web page's upload, post or streaming date. " +
        "japanese_name is the performer's name in Japanese script, copied exactly as written in the snippets. " +
        "english_name is the performer's romanized name, given name first, as written in the snippets. " +
        "If several performers appear, give the main one. Use an empty string for anything the snippets do not state. " +
        "Never guess and never use outside knowledge.";

    public static Answer Ask(string code, string evidence)
    {
        if (!Enabled || Unreachable || string.IsNullOrWhiteSpace(evidence)) return null;
        var user = $"Release code: {code}\n\nSearch snippets:\n{evidence}";
        string content;
        lock (Gate) content = Send(user);
        if (content == null) return null;
        var m = Regex.Match(content, @"\{[\s\S]*\}");
        if (!m.Success) return null;
        try
        {
            using var d = JsonDocument.Parse(m.Value);
            string Get(string k) => d.RootElement.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString().Trim() : "";
            return new Answer { Date = Get("release_date"), Japanese = Get("japanese_name"), English = Get("english_name").ToLowerInvariant() };
        }
        catch { return null; }
    }

    static string Send(string user)
    {
        try
        {
            var msgs = new object[] { new { role = "system", content = SystemPrompt }, new { role = "user", content = user } };
            HttpRequestMessage req;
            if (Style == "openai")
            {
                var body = JsonSerializer.Serialize(new { model = Model, messages = msgs, temperature = 0, response_format = new { type = "json_object" } });
                req = new HttpRequestMessage(HttpMethod.Post, Url.TrimEnd('/') + (Url.TrimEnd('/').EndsWith("/v1") ? "" : "/v1") + "/chat/completions")
                { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                if (!string.IsNullOrWhiteSpace(Key)) req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Key.Trim());
            }
            else
            {
                // Qwen 3 / 3.5 "think" before answering by default; that's slow and not needed to copy facts out of snippets
                var body = JsonSerializer.Serialize(new { model = Model, messages = msgs, stream = false, format = "json", think = false, options = new { temperature = 0, num_ctx = 8192 } });
                req = new HttpRequestMessage(HttpMethod.Post, Url.TrimEnd('/') + "/api/chat") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            }
            var r = Client.Send(req);
            if (Style != "openai" && (int)r.StatusCode == 400)
            {
                // models without a thinking switch may refuse "think"; ask again without it
                r.Dispose();
                var body = JsonSerializer.Serialize(new { model = Model, messages = msgs, stream = false, format = "json", options = new { temperature = 0, num_ctx = 8192 } });
                r = Client.Send(new HttpRequestMessage(HttpMethod.Post, Url.TrimEnd('/') + "/api/chat") { Content = new StringContent(body, Encoding.UTF8, "application/json") });
            }
            using var _r = r;
            if (!r.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(r.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            if (Style == "openai")
                return doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
            return doc.RootElement.GetProperty("message").GetProperty("content").GetString();
        }
        catch (HttpRequestException) { Unreachable = true; return null; }
        catch (TaskCanceledException) { Unreachable = true; return null; }
        catch { return null; }
    }

    // ---------------------------------------------------------------- one-click setup (Ollama)

    public static string OllamaExe => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Ollama", "ollama.exe");
    public static bool OllamaInstalled => File.Exists(OllamaExe);
    public static bool SafeModelName(string m) => Regex.IsMatch(m ?? "", @"^[A-Za-z0-9._:/\-]{1,80}$");

    /// <summary>Models already on the local Ollama server, or null when it isn't answering.</summary>
    public static List<string> LocalModels()
    {
        try
        {
            using var r = Client.GetAsync("http://localhost:11434/api/tags").GetAwaiter().GetResult();
            if (!r.IsSuccessStatusCode) return null;
            using var d = JsonDocument.Parse(r.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            return d.RootElement.GetProperty("models").EnumerateArray().Select(x => x.GetProperty("name").GetString()).ToList();
        }
        catch { return null; }
    }

    /// <summary>
    /// Opens a console window that installs Ollama with winget (if missing) and downloads the model, so the
    /// user sees the progress. Only called after the user confirmed in the Settings dialog.
    /// </summary>
    public static void StartSetup(string model)
    {
        if (!SafeModelName(model)) throw new ArgumentException("model name");
        if (OllamaInstalled && LocalModels() == null)
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(OllamaExe, "serve") { CreateNoWindow = true, UseShellExecute = false });
        var steps = new List<string> { "echo Setting up the local AI for DiscRenamer...", "echo." };
        if (!OllamaInstalled)
        {
            steps.Add("winget install --id Ollama.Ollama --exact --accept-package-agreements --accept-source-agreements");
            steps.Add("timeout /t 5 /nobreak >nul");   // the installer starts the Ollama server; give it a moment
        }
        steps.Add($"\"{OllamaExe}\" pull {model}");
        steps.Add("echo.");
        steps.Add("echo Done. Go back to DiscRenamer and press Test connection. You can close this window.");
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/k " + string.Join(" && ", steps)) { UseShellExecute = true });
    }

    /// <summary>Settings "Test" button: lists the models the server has, or says what went wrong.</summary>
    public static string Test()
    {
        try
        {
            var u = Style == "openai" ? Url.TrimEnd('/') + (Url.TrimEnd('/').EndsWith("/v1") ? "" : "/v1") + "/models" : Url.TrimEnd('/') + "/api/tags";
            using var req = new HttpRequestMessage(HttpMethod.Get, u);
            if (Style == "openai" && !string.IsNullOrWhiteSpace(Key)) req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Key.Trim());
            using var r = Client.Send(req);
            var s = r.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            if (!r.IsSuccessStatusCode) return $"The server answered {(int)r.StatusCode}. Check the address and API style.";
            using var d = JsonDocument.Parse(s);
            var names = Style == "openai"
                ? d.RootElement.GetProperty("data").EnumerateArray().Select(x => x.GetProperty("id").GetString()).ToList()
                : d.RootElement.GetProperty("models").EnumerateArray().Select(x => x.GetProperty("name").GetString()).ToList();
            var has = names.Any(n => n == Model || n.StartsWith(Model + ":") || Model.StartsWith(n));
            return $"Connected. Models on the server: {string.Join(", ", names.Take(12))}" +
                   (has ? $"\n\n'{Model}' is available." : $"\n\n'{Model}' is NOT on the server - pick one of the above.");
        }
        catch (HttpRequestException e) when (e.InnerException is System.Net.Sockets.SocketException se &&
                                             se.SocketErrorCode == System.Net.Sockets.SocketError.ConnectionRefused)
        {
            return $"No AI server is running at {Url}.\n\n" +
                   (Style == "openai"
                       ? "Start the server in your AI app (for example LM Studio → Developer → Start Server), then try again."
                       : "To use Ollama: install it from ollama.com, then in a terminal run\n\n    ollama pull " + Model + "\n\nOllama keeps running in the background after that.") +
                   "\n\nThe app works without it: the AI is only a last-resort helper.";
        }
        catch (TaskCanceledException) { return $"The server at {Url} did not answer in time. Check the address."; }
        catch (Exception e) { return "Could not connect: " + e.Message; }
    }

    // ---------------------------------------------------------------- answer checks (no invented values)

    public static bool DateInEvidence(string ymd, string evidence)
    {
        var m = Regex.Match(ymd ?? "", @"^(\d{4})-?(\d{2})-?(\d{2})$");
        if (!m.Success) return false;
        int y = int.Parse(m.Groups[1].Value), mo = int.Parse(m.Groups[2].Value), d = int.Parse(m.Groups[3].Value);
        if (y < 1980 || y > DateTime.Now.Year + 2 || mo < 1 || mo > 12 || d < 1 || d > 31) return false;
        var rx = $@"{y}\s*[年/.\-]\s*0?{mo}\s*[月/.\-]\s*0?{d}(?!\d)";
        var en = new DateTime(y, mo, Math.Min(d, DateTime.DaysInMonth(y, mo))).ToString("MMMM d, yyyy", System.Globalization.CultureInfo.GetCultureInfo("en-US"));
        return Regex.IsMatch(evidence, rx) || evidence.Contains(en, StringComparison.OrdinalIgnoreCase);
    }

    public static bool JapaneseInEvidence(string jp, string evidence) =>
        !string.IsNullOrWhiteSpace(jp) && jp.Length <= 12 && evidence.Contains(jp);

    public static bool EnglishInEvidence(string en, string evidence)
    {
        if (string.IsNullOrWhiteSpace(en) || !Regex.IsMatch(en, @"^[a-z][a-z .'\-]{1,40}$")) return false;
        var words = en.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // every word must appear in the snippets, and the full name in either word order
        if (!words.All(w => evidence.Contains(w, StringComparison.OrdinalIgnoreCase))) return false;
        return evidence.Contains(en, StringComparison.OrdinalIgnoreCase) ||
               (words.Length == 2 && evidence.Contains(words[1] + " " + words[0], StringComparison.OrdinalIgnoreCase));
    }
}
