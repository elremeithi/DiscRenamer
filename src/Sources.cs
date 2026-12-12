using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DiscRenamer;

/// <summary>Everything found online about one release code.</summary>
public class ReleaseInfo
{
    public bool Found;
    public bool FromSearch;                        // some values came from a web search: user must confirm
    public string SearchNote = "";
    public string AiNote = "";                     // "AI checks every title" mode: what the AI made of the shop values
    public bool AiDisagrees;                       // the AI read a different date or name in the snippets: user must check
    public string Date = "";                     // yyyyMMdd
    public string Title = "";
    public string Genre = "";
    public List<(string Jp, string En)> Cast = new();
    public List<string> Sources = new();
    // which sources back each value (shops by name, websites from search results by domain), for the 2-source check
    public Dictionary<string, HashSet<string>> JpSrc = new(), EnSrc = new(StringComparer.OrdinalIgnoreCase), DateSrc = new();
    public List<(string Domain, string Text)> Snippets = new();   // search-result text near the code, per website
    public void Back(Dictionary<string, HashSet<string>> d, string value, string source)
    {
        if (string.IsNullOrWhiteSpace(value) || string.IsNullOrWhiteSpace(source)) return;
        // a shop and the same shop showing up in search results are one source, not two
        source = source switch { "neowing" => "neowing.co.jp", "cdjapan" => "cdjapan.co.jp", "dmm" => "dmm.co.jp", "wikipedia" => "wikipedia.org", _ => source };
        if (!d.TryGetValue(value, out var s)) d[value] = s = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        s.Add(source);
    }
    // cover candidates
    public List<(List<string> Front, List<string> Back, string From)> Pairs = new();
    public List<(string Url, string From)> Wide = new();     // full jacket, already landscape
    public List<(string Url, string From)> Single = new();   // front only
}

public static class Web
{
    static readonly HttpClient Client;
    static Web()
    {
        var h = new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All, AllowAutoRedirect = true };
        Client = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(30) };
        Client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) DiscRenamer/2.0");
        Client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ja,en;q=0.8");
    }

    public static string GetString(string url) => GetString(url, out _);

    /// <summary>Like GetString, but also gives the HTTP status (0 when the server could not be reached).</summary>
    public static string GetString(string url, out int status)
    {
        status = 0;
        try
        {
            using var r = Client.GetAsync(url).GetAwaiter().GetResult();
            status = (int)r.StatusCode;
            Interlocked.Increment(ref Reached);
            if (!r.IsSuccessStatusCode) return null;
            return r.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        }
        catch (Exception e) { NoteFailure(e); return null; }
    }

    // connection health: if nothing at all can be reached, the user is told (firewall / security app / offline)
    public static int Reached, Failed;
    public static string LastFailure = "";
    static void NoteFailure(Exception e)
    {
        if (e is not (HttpRequestException or TaskCanceledException)) return;
        Interlocked.Increment(ref Failed);
        var inner = e;
        while (inner.InnerException != null) inner = inner.InnerException;
        LastFailure = inner.Message;
    }
    public static bool Offline => Reached == 0 && Failed > 0;
    public static string OfflineMessage =>
        $"DiscRenamer couldn't connect to the internet ({LastFailure}). Something is blocking {Environment.ProcessPath}: " +
        "a VPN app that only lets it use the VPN while the VPN is off (for example a split-tunnel \"Only VPN\" rule in Private Internet Access), " +
        "a firewall, or a security app.";

    /// <summary>Downloads bytes; returns null for errors and for DMM/Neowing "no image" placeholders.</summary>
    public static byte[] GetBytes(string url)
    {
        try
        {
            using var r = Client.GetAsync(url).GetAwaiter().GetResult();
            Interlocked.Increment(ref Reached);
            if (!r.IsSuccessStatusCode) return null;
            var final = r.RequestMessage?.RequestUri?.AbsoluteUri ?? "";
            if (Regex.IsMatch(final, "now_printing|noimage|no_image", RegexOptions.IgnoreCase)) return null;
            var b = r.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
            return b.Length < 5000 ? null : b;
        }
        catch (Exception e) { NoteFailure(e); return null; }
    }
}

public static class Sources
{
    static readonly Dictionary<string, ReleaseInfo> Cache = new();
    public static string DmmApiId = "", DmmAffiliateId = "";
    // web search fallback, tried in this order; each can be switched off in Settings
    public static bool UseYahoo = true, UseSearx = true, UseBing = true;
    public static string SearxUrl = "https://searx.example.com/search?q=%s";

    static string Html(string s) => WebUtility.HtmlDecode(s ?? "").Trim();
    static string Abs(string u) => u.StartsWith("//") ? "https:" + u : u;

    public static IEnumerable<string> CodeVariants(string code)
    {
        yield return code;
        var m = Regex.Match(code, @"^(.+-)0+(\d{3,})$");
        if (m.Success) yield return m.Groups[1].Value + m.Groups[2].Value;
        m = Regex.Match(code, @"^(.+-)(\d{3})$");
        if (m.Success && code.StartsWith("LC")) yield return m.Groups[1].Value + "00" + m.Groups[2].Value;
    }

    public static ReleaseInfo Lookup(string code, string jpHint, string enHint = "")
    {
        lock (Cache) if (Cache.TryGetValue(code, out var c)) return c;
        var info = new ReleaseInfo();
        try { Neowing(code, info); } catch { }
        try { CdJapan(code, info); } catch { }
        try { RakutenBooks(code, info); } catch { }
        try { SevenNet(code, info); } catch { }
        try { DmmApi(code, info); } catch { }
        try { ILineCommunications(code, info); } catch { }
        try { DmmPictures(code, info); } catch { }
        try { Wikipedia(info, jpHint); } catch { }
        try
        {
            // search when something is missing, or when the names / date aren't yet backed by two separate sources
            bool missing = info.Date == "" || info.Cast.Count == 0 || info.Cast.Any(c => c.Jp == "" || c.En == "");
            if (missing || !Confirmed(info, jpHint, enHint)) { try { YahooAuctions(code, info); } catch { } }
            missing = info.Date == "" || info.Cast.Count == 0 || info.Cast.Any(c => c.Jp == "" || c.En == "");
            // "AI checks every title": search even confirmed titles, so the AI has snippets to read
            if (missing || !Confirmed(info, jpHint, enHint) || (Ai.Mode == "always" && !Ai.Unreachable)) SearchEngines(code, info, jpHint, enHint);
        }
        catch { }
        lock (Cache) Cache[code] = info;
        return info;
    }

    // ---------------------------------------------------------------- the 2-source check

    /// <summary>Same English name, ignoring case and allowing the two words in either order.</summary>
    public static bool SameEnglish(string a, string b)
    {
        a = (a ?? "").Trim().ToLowerInvariant(); b = (b ?? "").Trim().ToLowerInvariant();
        if (a == "" || b == "") return false;
        if (a == b) return true;
        var pa = a.Split(' ', StringSplitOptions.RemoveEmptyEntries); var pb = b.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return pa.Length == 2 && pb.Length == 2 && pa[0] == pb[1] && pa[1] == pb[0];
    }

    /// <summary>Romanization without long-vowel spellings, so "yuuki" = "yuki" and "satou"/"satoh" = "sato".</summary>
    public static string Romaji(string s) => Regex.Replace(Regex.Replace((s ?? "").ToLowerInvariant(), "ou|oo|oh(?![aeiouy])", "o"), "([aiue])\\1", "$1");

    /// <summary>Every separate source that backs this Japanese and this English name for the release.</summary>
    public static (HashSet<string> Jp, HashSet<string> En) NameSupport(ReleaseInfo info, string jp, string en, string jpHint, string enHint, Dictionary<string, string> names)
    {
        var js = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var es = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(jp))
        {
            if (info.JpSrc.TryGetValue(jp, out var a)) js.UnionWith(a);
            foreach (var (d, t) in info.Snippets) if (t.Contains(jp)) js.Add(d);   // a website listing this name next to the code
            if (jpHint == jp) js.Add("file name");
        }
        if (!string.IsNullOrEmpty(en))
        {
            foreach (var kv in info.EnSrc) if (SameEnglish(kv.Key, en)) es.UnionWith(kv.Value);
            foreach (var (d, t) in info.Snippets) if (Ai.EnglishInEvidence(en.ToLowerInvariant(), t)) es.Add(d);
            if (SameEnglish(enHint, en)) es.Add("file name");
            if (!string.IsNullOrEmpty(jp) && names.TryGetValue(jp, out var n) && SameEnglish(n, en)) es.Add("your names list");
        }
        return (js, es);
    }

    /// <summary>A date is confirmed when a shop/database gives it, or when at least two websites agree on it.</summary>
    public static bool DateVerified(ReleaseInfo info, string date)
    {
        if (string.IsNullOrEmpty(date) || !info.DateSrc.TryGetValue(date, out var s)) return false;
        if (s.Overlaps(new[] { "neowing.co.jp", "cdjapan.co.jp", "dmm.co.jp", "wikipedia.org", "rakuten.co.jp", "omni7.jp" })) return true;
        return s.Count >= 2;
    }

    /// <summary>True when every performer's Japanese and English name, and the date, have two or more sources.</summary>
    public static bool Confirmed(ReleaseInfo info, string jpHint, string enHint)
    {
        var cast = info.Cast.Where(c => c.Jp != "" || c.En != "").ToList();
        if (cast.Count == 0 || info.Date == "" || !DateVerified(info, info.Date)) return false;
        var names = Engine.LoadNames();
        foreach (var c in cast)
        {
            var en = c.Jp != "" && names.TryGetValue(c.Jp, out var n) ? n : c.En;
            var (js, es) = NameSupport(info, c.Jp, en, jpHint, enHint, names);
            if (js.Count < 2 || es.Count < 2) return false;
        }
        return true;
    }

    // websites are counted by their site name; the search engines' own links don't count
    static string SiteOf(string host)
    {
        var parts = host.ToLowerInvariant().TrimEnd('.').Split('.');
        if (parts.Length >= 3 && parts[^2] is "co" or "ne" or "or" or "ac" or "go" or "com") return string.Join(".", parts[^3..]);
        return parts.Length >= 2 ? string.Join(".", parts[^2..]) : host.ToLowerInvariant();
    }

    static bool EngineSite(string site)
    {
        string searx = "";
        try { searx = SiteOf(new Uri(SearxUrl.Replace("%s", "x")).Host); } catch { }
        return site is "yahoo.co.jp" or "yahoo.com" or "bing.com" or "microsoft.com" or "msn.com" or "duckduckgo.com" or "google.com" or "w3.org"
               || site == searx || Regex.IsMatch(site, @"^[\d.]+$");   // bare IP addresses aren't a website we can count
    }

    // ---- 7. Last resort: Yahoo! JAPAN, then SearXNG, then Bing. Only the search engine's own result page is read
    //         (result pages are never opened), and only values found close to the code are used.
    static DateTime _lastSearch = DateTime.MinValue;
    static readonly object SearchGate = new();
    // engines that answered "too many requests" (or a robot check) are left alone for a while
    static readonly Dictionary<string, DateTime> LimitedUntil = new();
    public static bool IsLimited(string url) { lock (LimitedUntil) return LimitedUntil.TryGetValue(new Uri(url).Host, out var t) && t > DateTime.Now; }
    public static string LimitedHosts() { lock (LimitedUntil) return string.Join(", ", LimitedUntil.Where(x => x.Value > DateTime.Now).Select(x => x.Key)); }

    static string SearchText(string url, string code)
    {
        if (IsLimited(url)) return "";
        lock (SearchGate)
        {
            var wait = TimeSpan.FromSeconds(2) - (DateTime.Now - _lastSearch);   // be polite, avoid getting blocked
            if (wait > TimeSpan.Zero) Thread.Sleep(wait);
            _lastSearch = DateTime.Now;
        }
        var h = Web.GetString(url, out var status);
        // a robot-check page has no results; a results page that merely mentions a CAPTCHA (e.g. SearXNG listing
        // one of its own upstream engines as paused) is fine
        bool hasResults = h != null && Regex.IsMatch(h, Regex.Escape(code).Replace("\\-", "[\\s\\-_]?"), RegexOptions.IgnoreCase);
        bool robotCheck = h != null && !hasResults && Regex.IsMatch(h, @"captcha|unusual traffic|アクセスが集中|ロボットではありません|自動送信", RegexOptions.IgnoreCase);
        if (status == 429 || status == 503 || robotCheck)
        {
            lock (LimitedUntil) LimitedUntil[new Uri(url).Host] = DateTime.Now.AddMinutes(15);
            return "";
        }
        if (h == null) return "";
        h = Regex.Replace(h, @"(?s)<script.*?</script>|<style.*?</style>", " ");
        h = Regex.Replace(h, "<[^>]+>", " ");
        return Regex.Replace(WebUtility.HtmlDecode(h), @"\s+", " ");
    }

    /// <summary>The text of the first enabled search engine that answers for this query ("" if none). probe: a word the results must contain.</summary>
    public static string SearchWeb(string query, string probe)
    {
        var q = Uri.EscapeDataString(query);
        var engines = new List<string>();
        if (UseYahoo) engines.Add("https://search.yahoo.co.jp/search?p=" + q);
        if (UseSearx && SearxUrl.Contains("%s")) engines.Add(SearxUrl.Replace("%s", q));
        if (UseBing) engines.Add("https://www.bing.com/search?setlang=ja&q=" + q);
        foreach (var url in engines)
        {
            var t = SearchText(url, probe);
            if (t != "" && t.Contains(probe, StringComparison.OrdinalIgnoreCase)) return t;
        }
        return "";
    }

    const string Kana = @"\p{IsCJKUnifiedIdeographs}\p{IsHiragana}\p{IsKatakana}ー";

    static void SearchEngines(string code, ReleaseInfo info, string jpHint, string enHint)
    {
        // Evidence scorer: every clue near the code adds weight to a candidate value.
        //   Japanese shop labels (発売日 / 出演者 …)      weight 3  - shops and databases, most reliable
        //   "2014/6/27 発売" (date then 発売)             weight 2
        //   English labels (Release Date / Cast …)        weight 1  - often upload dates on video sites
        //   "CODE  Ayuka Terada 寺田安裕香" name pairs     weight 2  - also links the English and Japanese name
        var dates = new Dictionary<string, int>();
        var jp = new Dictionary<string, int>();
        var en = new Dictionary<string, int>();
        var pairs = new Dictionary<string, int>();   // "jp|en"
        var q = Uri.EscapeDataString("\"" + code + "\"");
        var engines = new List<string>();
        if (UseYahoo) engines.Add("https://search.yahoo.co.jp/search?p=" + q);
        if (UseSearx && SearxUrl.Contains("%s")) engines.Add(SearxUrl.Replace("%s", q));
        if (UseBing) engines.Add("https://www.bing.com/search?setlang=ja&q=" + q);
        bool extraQuery = false;
        var evidence = new StringBuilder();          // snippet text near the code: what the optional local AI gets to read
        for (int ei = 0; ei < engines.Count; ei++)
        {
            var url = engines[ei];
            var t = SearchText(url, code);
            if (t == "") continue;
            // only clues close to a mention of the code; each piece of text counts once
            var codeRx = Regex.Escape(code).Replace("\\-", "[\\s\\-_]?");      // also "mmr 396", "MMR396"
            var codeHits = Regex.Matches(t, codeRx, RegexOptions.IgnoreCase).ToList();
            var near = codeHits.Select(m => m.Index).ToList();
            // which website each piece of text belongs to: the nearest result address (shown as https://site › …)
            var hosts = Regex.Matches(t, @"https?://(?:www\.)?([A-Za-z0-9\-]+(?:\.[A-Za-z0-9\-]+)+)")
                .Select(m => (m.Index, Site: SiteOf(m.Groups[1].Value))).Where(h => !EngineSite(h.Site)).ToList();
            string SiteNear(int pos)
            {
                var best = hosts.OrderBy(h => Math.Abs(h.Index - pos)).FirstOrDefault();
                return best.Site != null && Math.Abs(best.Index - pos) <= 300 ? best.Site : "";
            }
            int lastEnd = -1;
            foreach (var hit in codeHits)
            {
                int s0 = Math.Max(Math.Max(0, hit.Index - 120), lastEnd);
                int e0 = Math.Min(t.Length, hit.Index + 300);
                if (e0 - s0 < 40) continue;
                var site = SiteNear(hit.Index);
                if (site != "" && info.Snippets.Count < 300) info.Snippets.Add((site, t.Substring(s0, e0 - s0)));
                if (evidence.Length <= 8000) evidence.Append(t, s0, e0 - s0).Append("\n---\n");
                lastEnd = e0;
            }
            // every clue also records the website it came from, for the 2-source check
            void VoteAt(Dictionary<string, int> v, Dictionary<string, HashSet<string>> src, string key, int w, int pos)
            {
                Vote(v, key, w);
                var site = SiteNear(pos);
                if (site != "") info.Back(src, key, site);
            }
            bool Near(int pos) => near.Any(i => pos >= i - 60 && pos <= i + 260);
            const string Sep = @"\s*[:：,、]?\s*";
            const string D = @"((?:19|20)\d\d)\s*[年/.\-]\s*(\d{1,2})\s*[月/.\-]\s*(\d{1,2})";
            string Ymd(Match m) => m.Groups[1].Value + m.Groups[2].Value.PadLeft(2, '0') + m.Groups[3].Value.PadLeft(2, '0');
            foreach (Match d in Regex.Matches(t, @"(?:商品発売日|発売日|リリース日)" + Sep + D)) if (Near(d.Index)) VoteAt(dates, info.DateSrc, Ymd(d), 3, d.Index);
            foreach (Match d in Regex.Matches(t, D + @"日?\s*発売")) if (Near(d.Index)) VoteAt(dates, info.DateSrc, Ymd(d), 2, d.Index);
            foreach (Match d in Regex.Matches(t, @"(?:Release Date|Released)" + Sep + D, RegexOptions.IgnoreCase)) if (Near(d.Index)) VoteAt(dates, info.DateSrc, Ymd(d), 1, d.Index);
            foreach (Match d in Regex.Matches(t, @"(?:Release Date|Released)" + Sep + @"([A-Z][a-z]+ \d{1,2}, \d{4})"))
                if (Near(d.Index) && DateTime.TryParseExact(d.Groups[1].Value, "MMMM d, yyyy", CultureInfo.GetCultureInfo("en-US"), DateTimeStyles.None, out var dt)) VoteAt(dates, info.DateSrc, dt.ToString("yyyyMMdd"), 1, d.Index);

            foreach (Match c in Regex.Matches(t, @"(?:出演者|出演|AV女優|女優)" + Sep + "([" + Kana + "]{2,8})"))
                if (Near(c.Index) && !JpJunk(c.Groups[1].Value)) VoteAt(jp, info.JpSrc, c.Groups[1].Value, 3, c.Index);
            foreach (Match c in Regex.Matches(t, @"(?:Actress(?:es)?|Cast|Pornstars?|Starring|Idol)" + Sep + @"([A-Z][a-z]+(?: [A-Z][a-z]+)?)"))
                if (Near(c.Index) && !Junk(c.Groups[1].Value)) VoteAt(en, info.EnSrc, c.Groups[1].Value.ToLowerInvariant(), 2, c.Index);
            // name pairs right after the code: "OME-247 Ayuka Terada 寺田安裕香" / "[ mmr 396 ] 寺田安裕香 ayuka terada"
            foreach (var hit in codeHits)
            {
                int i = hit.Index + hit.Length;
                var w = t.Substring(i, Math.Min(90, t.Length - i));
                var m1 = Regex.Match(w, @"^\s*\]?\s*[\-–:]?\s*([A-Za-z]+ [A-Za-z]+)\s+([" + Kana + "]{2,8})");
                var m2 = Regex.Match(w, @"^\s*\]?\s*[\-–:]?\s*([" + Kana + @"]{2,8})\s+([A-Za-z]+ [A-Za-z]+)(?![A-Za-z])");
                string nj = "", ne = "";
                if (m1.Success) { ne = m1.Groups[1].Value; nj = m1.Groups[2].Value; }
                else if (m2.Success) { nj = m2.Groups[1].Value; ne = m2.Groups[2].Value; }
                if (nj == "" || Junk(ne) || JpJunk(nj)) continue;
                ne = ne.ToLowerInvariant();
                VoteAt(jp, info.JpSrc, nj, 2, hit.Index); VoteAt(en, info.EnSrc, ne, 2, hit.Index); Vote(pairs, nj + "|" + ne, 2);
            }
            // move on to the next engine until every missing field has a clear (score 4+) winner and the names and
            // date are backed by two separate sources
            static int Top(Dictionary<string, int> d) => d.Count == 0 ? 0 : d.Values.Max();
            bool needDate = info.Date == "" && Top(dates) < 4;
            bool needJp = (info.Cast.Count == 0 || info.Cast.Any(c => c.Jp == "")) && Top(jp) < 4;
            bool needEn = (info.Cast.Count == 0 || info.Cast.Any(c => c.En == "")) && Top(en) < 4;
            bool needConfirm;
            {
                var namesMap = Engine.LoadNames();
                var cj = info.Cast.Count > 0 && info.Cast[0].Jp != "" ? info.Cast[0].Jp : Pick(jp).Key;
                var ce = info.Cast.Count > 0 && info.Cast[0].En != "" ? info.Cast[0].En : Pick(en).Key;
                if (cj != "" && namesMap.TryGetValue(cj, out var nm)) ce = nm;
                var cd = info.Date != "" ? info.Date : Pick(dates).Key;
                var (js, es) = NameSupport(info, cj, ce, jpHint, enHint, namesMap);
                needConfirm = js.Count < 2 || es.Count < 2 || cd == "" || !DateVerified(info, cd);
            }
            if (!needDate && !needJp && !needEn && !needConfirm) break;
            // still no date after every engine: ask once more, explicitly for the release date
            if (ei == engines.Count - 1 && !extraQuery && info.Date == "" && Top(dates) < 3)
            {
                extraQuery = true;
                var q2 = Uri.EscapeDataString("\"" + code + "\" 発売日");
                if (UseYahoo) engines.Add("https://search.yahoo.co.jp/search?p=" + q2);
                else if (UseSearx && SearxUrl.Contains("%s")) engines.Add(SearxUrl.Replace("%s", q2));
                else if (UseBing) engines.Add("https://www.bing.com/search?setlang=ja&q=" + q2);
            }
        }
        // a value wins when it has the highest score and no rival ties it; strength goes into the note
        static (string Key, string Desc) Pick(Dictionary<string, int> d)
        {
            var o = d.OrderByDescending(x => x.Value).ToList();
            if (o.Count == 0 || (o.Count > 1 && o[1].Value == o[0].Value)) return ("", "");
            int lead = o[0].Value - (o.Count > 1 ? o[1].Value : 0);
            var strength = o[0].Value >= 4 && lead >= 2 ? "strong" : "weak";
            var others = o.Count > 1 ? $", rival score {o[1].Value}" : "";
            return (o[0].Key, $"{strength} evidence, score {o[0].Value}{others}");
        }
        var notes = new List<string>();
        var pd = Pick(dates);
        var pj = Pick(jp); var pe = Pick(en);
        // prefer the English name that was seen paired with the winning Japanese name
        if (pj.Key != "")
        {
            var pair = pairs.Where(x => x.Key.StartsWith(pj.Key + "|")).OrderByDescending(x => x.Value).FirstOrDefault();
            if (pair.Key != null) pe = (pair.Key.Substring(pj.Key.Length + 1), pe.Desc != "" ? pe.Desc : "paired with Japanese name");
        }

        // optional local AI: only for fields the rules are unsure about, and only answers found in the snippets are used
        // in "always" mode the AI decides every missing field (its answer still has to be in the snippets) and
        // double-checks the values the shops gave
        bool always = Ai.Mode == "always";
        static bool Weak(string desc) => desc == "" || desc.StartsWith("weak");
        bool aiDate = info.Date == "" && (always || Weak(pd.Desc));
        bool aiJp = (info.Cast.Count == 0 || info.Cast[0].Jp == "") && (always || Weak(pj.Desc));
        bool aiEn = (info.Cast.Count == 0 || info.Cast[0].En == "") && (always || Weak(pe.Desc));
        // engines that are rate-limiting us were skipped, so the evidence is thinner than usual
        var limitedHosts = engines.Where(IsLimited).Select(u => new Uri(u).Host).Distinct().ToList();
        if (limitedHosts.Count > 0)
            notes.Add(string.Join(", ", limitedHosts) + " is rate-limiting, paused for 15 min" + (evidence.Length == 0 ? " - no search results, try again later" : ""));
        bool useAi = always || Ai.Mode == "unsure" || (Ai.Mode == "ratelimited" && limitedHosts.Count > 0);
        if (always && evidence.Length == 0 && !(aiDate || aiJp || aiEn)) info.AiNote = "local AI: no search snippets to check against";
        if (useAi && evidence.Length > 0 && (aiDate || aiJp || aiEn || always))
        {
            var ev = evidence.ToString();
            var a = Ai.Ask(code, ev);
            if (a == null)
            {
                var why = Ai.Unreachable ? "local AI server not reachable - skipped for this scan" : "local AI did not answer";
                if (aiDate || aiJp || aiEn) notes.Add(why); else info.AiNote = why;
            }
            else
            {
                var rejected = new List<string>();
                (string, string) Use(string val, (string Key, string Desc) rule)
                {
                    if (rule.Key == val) return (val, rule.Desc + ", confirmed by local AI");
                    return (val, "local AI, checked against snippets" + (rule.Key != "" ? $" (rules had {rule.Key})" : ""));
                }
                if (aiDate && a.Date != "")
                {
                    if (Ai.DateInEvidence(a.Date, ev)) pd = Use(a.Date.Replace("-", ""), pd); else rejected.Add("date " + a.Date);
                }
                if (aiJp && a.Japanese != "")
                {
                    // a Japanese name has to be written in Japanese script
                    if (Ai.JapaneseInEvidence(a.Japanese, ev) && !JpJunk(a.Japanese) && Regex.IsMatch(a.Japanese, "^[" + Kana + @"・\s]+$")) pj = Use(a.Japanese, pj);
                    else rejected.Add(a.Japanese);
                }
                if (aiEn && a.English != "")
                {
                    if (Ai.EnglishInEvidence(a.English, ev) && !Junk(a.English)) pe = Use(a.English, pe); else rejected.Add(a.English);
                }
                if (rejected.Count > 0) notes.Add("local AI suggested " + string.Join(", ", rejected) + " but it is not in the snippets - ignored");
                if (always)
                {
                    // second opinion on what the shops gave; only answers found in the snippets count
                    var agrees = new List<string>(); var differs = new List<string>();
                    var aDate = a.Date.Replace("-", "");
                    if (info.Date != "" && aDate != "" && Ai.DateInEvidence(a.Date, ev))
                    { if (aDate == info.Date) agrees.Add("date"); else differs.Add($"date {aDate} (shops: {info.Date})"); }
                    var shopJp = info.Cast.Where(c => c.Jp != "").ToList();
                    if (shopJp.Count > 0 && a.Japanese != "" && Ai.JapaneseInEvidence(a.Japanese, ev) && Regex.IsMatch(a.Japanese, "^[" + Kana + @"・\s]+$"))
                    { if (shopJp.Any(c => c.Jp == a.Japanese)) agrees.Add("Japanese name"); else differs.Add($"{a.Japanese} (shops: {string.Join(" ", shopJp.Select(c => c.Jp))})"); }
                    var shopEn = info.Cast.Where(c => c.En != "").ToList();
                    if (shopEn.Count > 0 && a.English != "" && Ai.EnglishInEvidence(a.English, ev) && !Junk(a.English))
                    {
                        if (shopEn.Any(c => SameEnglish(c.En, a.English))) agrees.Add("English name");
                        else if (shopEn.Any(c => SameEnglish(Romaji(c.En), Romaji(a.English))))
                        {
                            // same name, other spelling: kept, so the new file name carries both spellings
                            agrees.Add($"English name (also spelled {a.English})");
                            info.Back(info.EnSrc, a.English, "local AI");
                        } else differs.Add($"{a.English} (shops: {string.Join(", ", shopEn.Select(c => c.En))})"); }
                    var parts = new List<string>();
                    if (agrees.Count > 0) parts.Add("agrees on " + string.Join(", ", agrees));
                    if (differs.Count > 0) { parts.Add("read " + string.Join(", ", differs) + " - check"); info.AiDisagrees = true; }
                    if (parts.Count > 0) info.AiNote = "local AI " + string.Join("; ", parts);
                    else if (info.Date != "" || info.Cast.Count > 0) info.AiNote = "local AI found nothing in the snippets to compare";
                }
                if (pd.Desc.Contains("local AI") || pj.Desc.Contains("local AI") || pe.Desc.Contains("local AI")) info.Sources.Add("local AI");
            }
        }

        if (info.Date == "" && pd.Key != "") { info.Date = pd.Key; notes.Add("date: " + pd.Desc); }
        if (info.Cast.Count == 0)
        {
            if (pj.Key != "" || pe.Key != "") { info.Cast.Add((pj.Key, pe.Key)); notes.Add("name: " + (pj.Key != "" ? pj.Desc : pe.Desc)); }
        }
        else if (info.Cast.Count == 1)   // fill a missing half of a single performer's name
        {
            var c = info.Cast[0];
            if (c.Jp == "" && pj.Key != "") { info.Cast[0] = (pj.Key, c.En); notes.Add("Japanese name: " + pj.Desc); }
            else if (c.En == "" && pe.Key != "") { info.Cast[0] = (c.Jp, pe.Key); notes.Add("English name: " + pe.Desc); }
        }
        if (notes.Count > 0) { info.FromSearch = true; info.SearchNote = string.Join("; ", notes); info.Sources.Add("web search"); }
    }

    static void Vote(Dictionary<string, int> d, string k, int w = 1) { d.TryGetValue(k, out var n); d[k] = n + w; }

    static readonly HashSet<string> JunkWords = new(StringComparer.OrdinalIgnoreCase)
    { "release", "date", "code", "studio", "video", "videos", "download", "watch", "online", "english", "sub", "free", "full", "jav", "hd",
      "mp", "sd", "fhd", "uhd", "x264", "x265", "hevc", "avc", "aac", "rip", "remux", "main", "jig", "new", "old", "copy", "part", "disc", "cd",
      "idol", "gravure", "image", "director", "label", "maker", "series", "genre", "page", "the", "and", "with", "dvd", "blu", "ray",
      "www", "http", "https", "com", "net", "org", "youiv", "aiarty" };   // website watermarks such as "www.youiv.net" are never names
    // Japanese words that look like names but are labels, shops or genres
    static readonly string[] JpJunkWords = { "ワン", "アイドル", "グラビア", "イメージ", "映像", "通販", "ブルーレイ", "ディスク", "発売", "品番", "収録", "特典",
        "ライン", "コミュニケーション", "スパイス", "ビジュアル", "竹書房", "双葉社", "駿河屋", "楽天", "女優", "出演", "限定", "新品", "中古", "動画", "配信", "作品", "一覧" };
    static bool JpJunk(string s) => s.Length < 2 || JpJunkWords.Any(w => s.Contains(w)) || Regex.IsMatch(s, @"^[\p{IsKatakana}ー]{1,3}$");

    public static bool Junk(string s) => s.Split(' ').Any(w => JunkWords.Contains(w));

    // ---- 1. Neowing: date, Japanese cast, English cast (keywords), genre, front+back images
    static void Neowing(string code, ReleaseInfo info)
    {
        foreach (var c in CodeVariants(code).Distinct())
        {
            var h = Web.GetString("https://www.neowing.co.jp/product/" + c);
            if (h == null || !h.Contains(">" + c + "<")) continue;
            info.Found = true;
            info.Sources.Add("neowing");
            var d = Regex.Match(h, @"itemprop=""releaseDate"">\s*(\d{4})/(\d{2})/(\d{2})");
            if (d.Success)
            {
                var ymd = d.Groups[1].Value + d.Groups[2].Value + d.Groups[3].Value;
                if (info.Date == "") info.Date = ymd;
                info.Back(info.DateSrc, ymd, "neowing");
            }
            var t = Regex.Match(h, @"property=""og:title"" content=""([^""]*)""");
            var jp = Regex.Matches(h, @"class=""person-name""><i>([^<]+)</i>").Select(m => Html(m.Groups[1].Value)).Distinct().ToList();
            var kw = Regex.Match(h, @"name=""keywords"" content=""([^""]*)""");
            var parts = kw.Success ? Html(kw.Groups[1].Value).Split(',').Select(p => p.Trim()).ToList() : new List<string>();
            int last = -1;
            foreach (var j in jp)
            {
                int i = parts.IndexOf(j);
                string en = (i > 0 && Regex.IsMatch(parts[i - 1], @"^[A-Za-z][A-Za-z .'\-]+$")) ? parts[i - 1].ToLowerInvariant() : "";
                if (i > last) last = i;
                if (!info.Cast.Any(x => x.Jp == j)) info.Cast.Add((j, en));
                info.Back(info.JpSrc, j, "neowing"); info.Back(info.EnSrc, en, "neowing");
            }
            // brand-new listings often have no cast list yet: keywords are "Title,,English Name,,tags" and the
            // page title is "<title>  <Japanese name> DVD"
            if (jp.Count == 0)
            {
                string en = parts.Count > 2 && Regex.IsMatch(parts[2], @"^[A-Za-z][A-Za-z .'\-]+ [A-Za-z][A-Za-z.'\-]+$") ? parts[2].ToLowerInvariant() : "";
                var tj = t.Success ? Regex.Match(Html(t.Groups[1].Value), @"\s([" + Kana + @"]{2,8})\s+(?:DVD|Blu-ray|BD|UHD)\s*$") : Match.Empty;
                string j = tj.Success ? tj.Groups[1].Value : "";
                if (en != "" || j != "") { info.Cast.Add((j, en)); jp.Add(j); last = en != "" ? 2 : -1; info.Back(info.JpSrc, j, "neowing"); info.Back(info.EnSrc, en, "neowing"); }
            }
            if (last >= 0 && info.Genre == "")
                info.Genre = string.Join(" / ", parts.Skip(last + 1).Where(p => p != "" && !Regex.IsMatch(p, @"^[A-Z .'\-]+$")));
            if (t.Success && info.Title == "")
            {
                var title = Html(t.Groups[1].Value);
                foreach (var j in jp) if (j != "") title = title.Replace(j, "");
                info.Title = Regex.Replace(title, @"\s*(DVD|Blu-ray|BD)\s*$", "").Trim();
            }
            var img = Regex.Match(h, @"property=""og:image"" content=""([^""]+)""");
            if (img.Success) AddPair(info, Abs(img.Groups[1].Value), "neowing");
            return;
        }
    }

    static void AddPair(ReleaseInfo info, string lUrl, string from)
    {
        if (Regex.IsMatch(lUrl, "noimage|now_printing", RegexOptions.IgnoreCase)) return;
        lUrl = Regex.Replace(lUrl, @"\?.*$", "");
        var x = lUrl.Replace("/pictures/l/", "/pictures/x/");
        string back(string u) => Regex.Replace(u, @"(\.\w+)$", "_2$1");
        info.Pairs.Add((new List<string> { x, lUrl }, new List<string> { back(x), back(lUrl) }, from));
    }

    // ---- 2. CDJapan: English date + English cast names, front+back images
    static void CdJapan(string code, ReleaseInfo info)
    {
        foreach (var c in CodeVariants(code).Distinct())
        {
            var h = Web.GetString("https://www.cdjapan.co.jp/product/" + c);
            if (h == null || !h.Contains(c)) continue;
            info.Found = true;
            info.Sources.Add("cdjapan");
            var d = Regex.Match(h, @"itemprop=""releaseDate"">\s*([A-Za-z]+ \d{1,2}, \d{4})");
            if (d.Success && DateTime.TryParseExact(d.Groups[1].Value, "MMMM d, yyyy", CultureInfo.GetCultureInfo("en-US"), DateTimeStyles.None, out var dt))
            {
                if (info.Date == "") info.Date = dt.ToString("yyyyMMdd");
                info.Back(info.DateSrc, dt.ToString("yyyyMMdd"), "cdjapan");
            }
            var people = Regex.Matches(h, @"<h3 class=""person"">(.*?)</h3>", RegexOptions.Singleline)
                .SelectMany(m => Regex.Matches(m.Groups[1].Value, @">([^<]+)</a>").Select(x => Html(x.Groups[1].Value).ToLowerInvariant())).ToList();
            foreach (var p in people) info.Back(info.EnSrc, p, "cdjapan");
            // fill English names for Japanese names that have none, in the same order
            for (int i = 0; i < info.Cast.Count && i < people.Count; i++)
                if (info.Cast[i].En == "") info.Cast[i] = (info.Cast[i].Jp, people[i]);
            if (info.Cast.Count == 0) foreach (var p in people) info.Cast.Add(("", p));
            if (info.Title == "")
            {
                var t = Regex.Match(h, @"itemprop=""name"">([^<]+)<");
                if (t.Success) info.Title = Html(t.Groups[1].Value);
            }
            var img = Regex.Match(h, @"property=""og:image"" content=""([^""]+)""");
            if (img.Success) AddPair(info, Abs(img.Groups[1].Value).Replace("http://", "https://"), "cdjapan");
            return;
        }
    }

    static string StripHtml(string h) =>
        Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(h, @"(?s)<script.*?</script>|<style.*?</style>", " "), "<[^>]+>", " ")), @"\s+", " ");

    static bool SameCode(string a, string code) => CodeVariants(code).Any(v => v.Equals(a.Trim(), StringComparison.OrdinalIgnoreCase));

    static bool IsJapaneseName(string s) => Regex.IsMatch(s ?? "", "^[" + Kana + @"・]{2,12}$") && !JpJunk(s);

    // ---- 2b. Rakuten Books: date, Japanese cast, barcode (JAN) and front cover; only results whose code matches exactly
    static void RakutenBooks(string code, ReleaseInfo info)
    {
        var h = Web.GetString("https://books.rakuten.co.jp/search?sitem=" + Uri.EscapeDataString(code));
        if (h == null) return;
        foreach (var item in h.Split("class=\"rbcomp__item-list__item\"").Skip(1))
        {
            var isbn = Regex.Match(item, @"rbcomp__item-list__item__isbn[^>]*>\s*JAN：\s*(\d+)\s*\|\s*([^<\s]+)\s*<");
            if (!isbn.Success || !SameCode(isbn.Groups[2].Value, code)) continue;
            info.Found = true;
            info.Sources.Add("rakuten books");
            var author = Regex.Match(item, @"(?s)rbcomp__item-list__item__author[^>]*>(.*?)</p>");
            bool fill = info.Cast.Count == 0;   // only name the cast when no shop has; otherwise just back the names
            foreach (Match a in Regex.Matches(author.Groups[1].Value, @">([^<]+)</a>"))
            {
                var name = Html(a.Groups[1].Value);
                if (!IsJapaneseName(name)) continue;
                info.Back(info.JpSrc, name, "rakuten.co.jp");
                if (fill && !info.Cast.Any(c => c.Jp == name)) info.Cast.Add((name, ""));
            }
            var d = Regex.Match(item, @"(\d{4})年(\d{2})月(\d{2})日発売");
            if (d.Success)
            {
                var ymd = d.Groups[1].Value + d.Groups[2].Value + d.Groups[3].Value;
                if (info.Date == "") info.Date = ymd;
                info.Back(info.DateSrc, ymd, "rakuten.co.jp");
            }
            var img = Regex.Match(item, @"<img src=""(https://[^""]+?\.jpg)(?:\?[^""]*)?""");
            if (img.Success) info.Single.Add((img.Groups[1].Value, "rakuten books"));
            return;
        }
    }

    // ---- 2c. 7net (Seven Net Shopping): performer from the product title "名前／タイトル", full release date
    static void SevenNet(string code, ReleaseInfo info)
    {
        var h = Web.GetString("https://7net.omni7.jp/search/?keyword=" + Uri.EscapeDataString(code) + "&searchKeywordFlg=1");
        if (h == null) return;
        foreach (var link in Regex.Matches(h, @"href=""(/detail/\d+\.html)""").Select(m => m.Groups[1].Value).Distinct().Take(3))
        {
            var d = Web.GetString("https://7net.omni7.jp" + link);
            if (d == null) continue;
            var text = StripHtml(d);
            if (!Regex.IsMatch(text, @"(?<![A-Za-z0-9])" + Regex.Escape(code) + @"(?!\d)", RegexOptions.IgnoreCase)) continue;   // must be this release
            var title = Html(Regex.Match(d, @"<title>([^<]*)</title>").Groups[1].Value);
            var who = Regex.Match(title, @"^([^／]{2,40})／");
            bool any = false, fill = info.Cast.Count == 0;
            if (who.Success)
                foreach (var name in who.Groups[1].Value.Split(new[] { '・', '/', ' ', '　' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!IsJapaneseName(name)) continue;
                    info.Back(info.JpSrc, name, "omni7.jp"); any = true;
                    if (fill && !info.Cast.Any(c => c.Jp == name)) info.Cast.Add((name, ""));
                }
            var dm = Regex.Match(text, @"発売日[：:]\s*(\d{4})年(\d{1,2})月(\d{1,2})日");
            if (dm.Success)
            {
                var ymd = dm.Groups[1].Value + dm.Groups[2].Value.PadLeft(2, '0') + dm.Groups[3].Value.PadLeft(2, '0');
                if (info.Date == "") info.Date = ymd;
                info.Back(info.DateSrc, ymd, "omni7.jp"); any = true;
            }
            if (any) { info.Found = true; info.Sources.Add("7net"); return; }
        }
    }

    // ---- 2d. Yahoo! Auctions (ended listings): sellers' titles usually carry the code and the performer's name.
    //          Only listing titles that contain the exact code are used; they back names (and dates) like a website.
    static void YahooAuctions(string code, ReleaseInfo info)
    {
        var q = Uri.EscapeDataString(code);
        var h = Web.GetString($"https://auctions.yahoo.co.jp/closedsearch/closedsearch?p={q}&va={q}&b=1&n=50");
        if (h == null) return;
        var codeRx = new Regex(@"(?<![A-Za-z0-9])" + Regex.Escape(code).Replace("\\-", "[\\s\\-_]?") + @"(?!\d)", RegexOptions.IgnoreCase);
        int used = 0;
        foreach (var t in Regex.Matches(h, @"""title"":""((?:[^""\\]|\\.)*)""").Select(m => Regex.Unescape(m.Groups[1].Value)).Distinct())
        {
            if (!codeRx.IsMatch(t)) continue;
            info.Snippets.Add(("auctions.yahoo.co.jp", t));
            var d = Regex.Match(t, @"((?:19|20)\d\d)[/.年](\d{1,2})[/.月](\d{1,2})");
            if (d.Success) info.Back(info.DateSrc, d.Groups[1].Value + d.Groups[2].Value.PadLeft(2, '0') + d.Groups[3].Value.PadLeft(2, '0'), "auctions.yahoo.co.jp");
            if (++used >= 20) break;
        }
        if (used > 0) info.Sources.Add("yahoo auctions");
    }

    // ---- 3. DMM / FANZA official affiliate API (optional; needs your own free API ID + affiliate ID)
    static void DmmApi(string code, ReleaseInfo info)
    {
        if (string.IsNullOrWhiteSpace(DmmApiId) || string.IsNullOrWhiteSpace(DmmAffiliateId)) return;
        var plain = code.Replace("-", "").ToLowerInvariant();
        foreach (var site in new[] { "DMM.com", "FANZA" })
        {
            var url = "https://api.dmm.com/affiliate/v3/ItemList?api_id=" + Uri.EscapeDataString(DmmApiId) +
                      "&affiliate_id=" + Uri.EscapeDataString(DmmAffiliateId) + "&site=" + site +
                      "&hits=10&keyword=" + Uri.EscapeDataString(code) + "&output=json";
            var s = Web.GetString(url);
            if (s == null) continue;
            using var doc = JsonDocument.Parse(s);
            if (!doc.RootElement.TryGetProperty("result", out var res) || !res.TryGetProperty("items", out var items)) continue;
            foreach (var it in items.EnumerateArray())
            {
                string cid = it.TryGetProperty("content_id", out var ci) ? ci.GetString() ?? "" : "";
                string mp = it.TryGetProperty("maker_product", out var m) ? m.GetString() ?? "" : "";
                if (!mp.Equals(code, StringComparison.OrdinalIgnoreCase) && !Regex.IsMatch(cid, "^(\\d+|h_\\d+)?" + Regex.Escape(plain) + "$")) continue;
                info.Found = true;
                info.Sources.Add("dmm-api");
                if (info.Date == "" && it.TryGetProperty("date", out var dd))
                {
                    var dm = Regex.Match(dd.GetString() ?? "", @"(\d{4})-(\d{2})-(\d{2})");
                    if (dm.Success) { info.Date = dm.Groups[1].Value + dm.Groups[2].Value + dm.Groups[3].Value; info.Back(info.DateSrc, info.Date, "dmm"); }
                }
                if (info.Title == "" && it.TryGetProperty("title", out var tt)) info.Title = tt.GetString() ?? "";
                if (it.TryGetProperty("iteminfo", out var ii))
                {
                    if (info.Cast.Count == 0 && ii.TryGetProperty("actress", out var act))
                        foreach (var a in act.EnumerateArray()) if (a.TryGetProperty("name", out var n)) { info.Cast.Add((n.GetString() ?? "", "")); info.Back(info.JpSrc, n.GetString(), "dmm"); }
                    if (info.Genre == "" && ii.TryGetProperty("genre", out var gen))
                        info.Genre = string.Join(" / ", gen.EnumerateArray().Select(g => g.TryGetProperty("name", out var gn) ? gn.GetString() : "").Where(g => !string.IsNullOrEmpty(g)));
                }
                if (it.TryGetProperty("imageURL", out var iu) && iu.TryGetProperty("large", out var lg))
                    info.Wide.Add((lg.GetString(), "dmm-api"));
                return;
            }
        }
    }

    // ---- 4. Line Communications' own image server (front cover, LC* codes)
    static void ILineCommunications(string code, ReleaseInfo info)
    {
        var m = Regex.Match(code, @"^(LC[A-Z]{2})-(\d{2})(\d+)$");
        if (!m.Success) return;
        foreach (var c in CodeVariants(code).Distinct())
        {
            var mm = Regex.Match(c, @"^(LC[A-Z]{2})-(\d{2})");
            if (mm.Success) info.Single.Add(($"https://file.i-one.tv/images/content/{mm.Groups[1].Value}-{mm.Groups[2].Value}/{c}/jacket.jpg", "i-one.tv"));
        }
    }

    // ---- 5. DMM image server: full jacket (back + spine + front) for almost every idol/adult disc
    static void DmmPictures(string code, ReleaseInfo info)
    {
        var plain = code.Replace("-", "").ToLowerInvariant();
        var m = Regex.Match(plain, @"^([a-z]+)(\d+)$");
        var cids = new List<string> { plain, "9" + plain, "h_346" + plain };
        if (m.Success && m.Groups[2].Value.Length < 5) cids.Add(m.Groups[1].Value + m.Groups[2].Value.PadLeft(5, '0'));
        foreach (var cid in cids.Distinct())
        {
            info.Wide.Add(($"https://pics.dmm.com/mono/movie/idol/{cid}/{cid}pl.jpg", "dmm"));
            info.Wide.Add(($"https://pics.dmm.co.jp/mono/movie/adult/{cid}/{cid}pl.jpg", "dmm"));
        }
    }

    // ---- 6. Japanese Wikipedia: date from the performer's filmography when only the title is known
    static void Wikipedia(ReleaseInfo info, string jpHint)
    {
        if (info.Date != "" || info.Title == "") return;
        var names = info.Cast.Select(c => c.Jp).Where(j => j != "").ToList();
        if (names.Count == 0 && !string.IsNullOrEmpty(jpHint)) names.Add(jpHint);
        foreach (var n in names)
        {
            var s = Web.GetString("https://ja.wikipedia.org/w/api.php?action=parse&prop=wikitext&format=json&formatversion=2&redirects=1&page=" + Uri.EscapeDataString(n));
            if (s == null) continue;
            using var doc = JsonDocument.Parse(s);
            if (!doc.RootElement.TryGetProperty("parse", out var p)) continue;
            var text = p.GetProperty("wikitext").GetString() ?? "";
            var key = info.Title.Length > 12 ? info.Title.Substring(0, 12) : info.Title;
            foreach (var line in text.Split('\n'))
            {
                if (!line.Contains(key)) continue;
                var d = Regex.Match(line, @"(\d{4})年(\d{1,2})月(\d{1,2})日");
                if (!d.Success) continue;
                info.Date = d.Groups[1].Value + d.Groups[2].Value.PadLeft(2, '0') + d.Groups[3].Value.PadLeft(2, '0');
                info.Back(info.DateSrc, info.Date, "wikipedia");
                info.Sources.Add("wikipedia");
                return;
            }
        }
    }
}
