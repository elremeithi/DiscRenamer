using System.Text;
using System.Text.Json;

namespace DiscRenamer;

static class Program
{
    public static string SettingsFile => Path.Combine(AppContext.BaseDirectory, "settings.json");

    public static void LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsFile)) return;
            using var d = JsonDocument.Parse(File.ReadAllText(SettingsFile));
            if (d.RootElement.TryGetProperty("DmmApiId", out var a)) Sources.DmmApiId = a.GetString() ?? "";
            if (d.RootElement.TryGetProperty("DmmAffiliateId", out var b)) Sources.DmmAffiliateId = b.GetString() ?? "";
            if (d.RootElement.TryGetProperty("UseYahoo", out var y)) Sources.UseYahoo = y.GetBoolean();
            if (d.RootElement.TryGetProperty("UseSearx", out var s)) Sources.UseSearx = s.GetBoolean();
            if (d.RootElement.TryGetProperty("UseBing", out var g)) Sources.UseBing = g.GetBoolean();
            if (d.RootElement.TryGetProperty("SearxUrl", out var u) && !string.IsNullOrWhiteSpace(u.GetString())) Sources.SearxUrl = u.GetString();
            if (d.RootElement.TryGetProperty("AiMode", out var mo) && mo.GetString() is "off" or "ratelimited" or "unsure" or "always") Ai.Mode = mo.GetString();
            else if (d.RootElement.TryGetProperty("AiEnabled", out var ae) && ae.GetBoolean()) Ai.Mode = "unsure";   // settings from the earlier version
            if (d.RootElement.TryGetProperty("AiStyle", out var ast) && ast.GetString() is "ollama" or "openai") Ai.Style = ast.GetString();
            if (d.RootElement.TryGetProperty("AiUrl", out var au) && !string.IsNullOrWhiteSpace(au.GetString())) Ai.Url = au.GetString();
            if (d.RootElement.TryGetProperty("AiModel", out var am) && !string.IsNullOrWhiteSpace(am.GetString()))
                Ai.Model = am.GetString() == "qwen2.5:7b" ? Ai.DefaultModel : am.GetString();   // the earlier default moves up to the newer model
            if (d.RootElement.TryGetProperty("AiKey", out var ak)) Ai.Key = ak.GetString() ?? "";
            if (d.RootElement.TryGetProperty("FlagLabels", out var fl) && fl.ValueKind == JsonValueKind.Array)
                Engine.FlagLabels = new HashSet<string>(fl.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x != ""), StringComparer.OrdinalIgnoreCase);
        }
        catch { }
    }

    public static void SaveSettings() =>
        File.WriteAllText(SettingsFile, JsonSerializer.Serialize(new
        {
            Sources.DmmApiId, Sources.DmmAffiliateId, Sources.UseYahoo, Sources.UseSearx, Sources.SearxUrl, Sources.UseBing,
            AiMode = Ai.Mode, AiStyle = Ai.Style, AiUrl = Ai.Url, AiModel = Ai.Model, AiKey = Ai.Key,
            FlagLabels = Engine.FlagLabels.OrderBy(x => x).ToArray()
        }, new JsonSerializerOptions { WriteIndented = true }));

    /// Command line (no window):
    ///   DiscRenamer.exe --preview <folder> <report.csv>          scan only, writes what would happen
    ///   DiscRenamer.exe --apply   <folder> <report.txt> [--flatten] [--upgrade]   apply rows that are ready
    ///   DiscRenamer.exe --undo    <log.csv> <report.txt>
    ///   DiscRenamer.exe --cover   <CODE> <out.jpg>                find the best cover for one code
    [STAThread]
    static int Main(string[] args)
    {
        LoadSettings();
        if (args.Length >= 3 && args[0].StartsWith("--"))
        {
            try { return RunCli(args); }
            catch (Exception e) { File.WriteAllText(args[2], "ERROR: " + e); return 1; }
        }
        Shortcut.SetAppId();      // must happen before the first window, so the taskbar groups it with the pinned shortcut
        Shortcut.Ensure();
        ApplicationConfiguration.Initialize();
        // a folder dropped on the exe arrives as the first argument; a dropped file means its folder
        var start = args.Length > 0 ? args[0].Trim('"') : "";
        if (start != "" && File.Exists(start)) start = Path.GetDirectoryName(start);
        Application.Run(new MainForm(start));
        return 0;
    }

    static int RunCli(string[] a)
    {
        var opt = new Options { Flatten = a.Contains("--flatten"), UpgradeCovers = a.Contains("--upgrade"), DownloadCovers = !a.Contains("--no-covers"), PictureFolders = !a.Contains("--no-picture-folders"), MarkAgm = !a.Contains("--no-agm") };
        switch (a[0])
        {
            case "--preview":
            {
                var rows = Engine.Scan(a[1], opt, _ => { }, CancellationToken.None);
                var sb = new StringBuilder(Csv.Line("Apply", "Type", "Folder", "OldName", "NewName", "Cover", "Genre", "Sources", "Note"));
                foreach (var r in rows) sb.Append(Csv.Line(r.Apply.ToString(), r.Type, r.Folder, r.OldName, r.NewName, r.Cover, r.Genre, r.Sources, r.Note));
                if (Web.Offline) sb.Append(Csv.Line("", "", "", "", "", "", "", "", Web.OfflineMessage));
                File.WriteAllText(a[2], sb.ToString(), new UTF8Encoding(true));
                return 0;
            }
            case "--apply":
            {
                var rows = Engine.Scan(a[1], opt, _ => { }, CancellationToken.None);
                File.WriteAllText(a[2], Engine.Apply(a[1], rows, opt, _ => { }), new UTF8Encoding(true));
                return 0;
            }
            case "--undo":
                File.WriteAllText(a[2], Engine.Undo(a[1]), new UTF8Encoding(true));
                return 0;
            case "--cover":
            {
                var info = Sources.Lookup(a[1].ToUpperInvariant(), "");
                var c = Covers.Find(a[1].ToUpperInvariant(), info);
                if (c == null) { File.WriteAllText(a[2] + ".txt", "no cover found"); return 2; }
                File.WriteAllBytes(a[2], c.Data);
                File.WriteAllText(a[2] + ".txt", $"{c.Description}\r\ndate={info.Date} cast={string.Join(";", info.Cast.Select(x => x.Jp + "/" + x.En))} sources={string.Join(",", info.Sources)} {info.SearchNote} {info.AiNote}", new UTF8Encoding(true));
                return 0;
            }
        }
        return 1;
    }
}
