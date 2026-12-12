using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace DiscRenamer;

public class Row
{
    public bool Apply;
    public string Type = "video";       // video | cover
    public string Folder = "", OldName = "", FullPath = "", Ext = "";
    public string Code = "", Date = "", English = "", Japanese = "", Res = "", Suffix = "";
    public string NewName = "", Cover = "", Genre = "", Sources = "", Note = "";
    public bool CodeGuessed, AlreadyNamed, NoCode, NeedsCheck;
    public bool Unsure;                 // not fully confirmed: ticked anyway, but shown yellow so it gets a look
    public CoverResult Found;           // the online cover the scan found (saved at Apply)
    public bool CoverSearched;          // the scan already searched online covers for this title
    public string Dup = "";             // a smaller copy of a title another file already has: "dup720", "dup1080-2" …
    public bool IsDisc;                 // a DVD/Blu-ray folder: the folder is renamed, its files are not
    public bool Verified, Learned;      // names + date backed by 2+ sources / a name learned from another title
    public string JpHint = "", EnHint = "";
    public string DirEn = "", DirJp = "", DirName = "";
    public int ExtraIndex;              // for extra pictures: the _N number after the video's name
    public string ExistingCover;        // path of a cover image already next to the video
    public Row CoverRow;                // cover image row that will follow this video
    public Row Video;                   // for cover rows: the video it belongs to
    public string DonePath;
    public ReleaseInfo Info;
}

public class Options
{
    public bool DownloadCovers = true;
    public bool UpgradeCovers;
    public bool Flatten;
    public bool PictureFolders = true;   // pictures of a release with no video: renamed and moved into a folder of their own
}

public static class Engine
{
    public static readonly string[] VideoExt = { ".mp4", ".mkv", ".avi", ".wmv", ".m4v", ".mov", ".ts", ".flv", ".m2ts", ".iso" };
    public static readonly string[] ImageExt = { ".jpg", ".jpeg", ".png", ".webp" };
    static readonly Regex DoneName = new(@"^\d{8} ([A-Z]{2,6}(?:-[A-Z]{2}-?|-)\d{2,5}[A-Z]?) - ", RegexOptions.Compiled);

    // ---------------------------------------------------------------- names.csv

    public static string NamesFile => Path.Combine(AppContext.BaseDirectory, "names.csv");

    public static Dictionary<string, string> LoadNames()
    {
        var d = new Dictionary<string, string>();
        if (!File.Exists(NamesFile)) return d;
        foreach (var line in File.ReadAllLines(NamesFile, Encoding.UTF8).Skip(1))
        {
            var f = Csv.Split(line);
            if (f.Count >= 2 && f[0] != "" && f[1] != "" && !Sources.Junk(f[1].Trim().ToLowerInvariant())) d[f[0].Trim()] = f[1].Trim().ToLowerInvariant();
        }
        return d;
    }

    public static void RememberName(string jp, string en)
    {
        if (string.IsNullOrWhiteSpace(jp) || string.IsNullOrWhiteSpace(en) || jp.Contains(' ') || Sources.Junk(en.Trim().ToLowerInvariant())) return;
        var d = LoadNames();
        d[jp.Trim()] = en.Trim().ToLowerInvariant();
        var sb = new StringBuilder("\"Japanese\",\"English\"\r\n");
        foreach (var kv in d.OrderBy(k => k.Key)) sb.Append(Csv.Line(kv.Key, kv.Value));
        try { File.WriteAllText(NamesFile, sb.ToString(), new UTF8Encoding(true)); } catch { }
    }

    // ---------------------------------------------------------------- codes

    public static (string Code, bool Guess)? GetCode(string text)
    {
        var u = text.ToUpperInvariant();
        var m = Regex.Match(u, @"(?<![A-Z])([A-Z]{2,6}-[A-Z]{2})-?(\d{3,5})(?!\d)");
        if (m.Success) return (m.Groups[1].Value + m.Groups[2].Value, false);
        m = Regex.Match(u, @"(?<![A-Z])([A-Z]{2,6})-(\d{2,5})(?!\d)");
        if (m.Success) return (m.Groups[1].Value + "-" + m.Groups[2].Value, false);
        var junk = new HashSet<string> { "HHD", "HHB", "MHB", "DMM", "MP", "HD", "FHD", "UHD", "AV", "X", "H", "WWW", "COM" };
        foreach (Match c in Regex.Matches(u, @"(?<![A-Z])([A-Z]{2,6})(\d{3,5})(?!\d)"))
        {
            var pre = c.Groups[1].Value; var num = c.Groups[2].Value;
            if (junk.Contains(pre)) continue;
            if (num.Length == 5 && num.StartsWith("00")) num = num.TrimStart('0').PadLeft(3, '0');
            return (pre + "-" + num, true);
        }
        return null;
    }

    /// <summary>
    /// The release code of a picture. Besides the usual "ENFD-5393", DMM's own picture names count as certain:
    /// "enfd5393pl" (full jacket), "enfd5393ps" (front), "1enfd5393jp-3" (sample image).
    /// </summary>
    static string PicCode(string fileName)
    {
        var b = Path.GetFileNameWithoutExtension(fileName);
        var c = GetCode(b);
        if (c == null) return null;
        if (!c.Value.Guess) return c.Value.Code;
        return Regex.IsMatch(b.ToLowerInvariant(), @"^\d{0,3}[a-z]{2,6}\d{3,5}(pl|ps|jp-\d+)?$") ? c.Value.Code : null;
    }

    static string Suffix(FileInfo f)
    {
        var k = KeywordSuffix(f.Name);
        if (k != "") return k;
        if (Regex.IsMatch(f.Name.ToLowerInvariant(), @"_mhb|hhb|_w\.") || f.Length < 300L * 1024 * 1024) return "sample";
        return "";
    }

    /// <summary>"aiarty" (an Aiarty-upscaled copy) as it's written in the old name, or "": it stays at the very end of the new name.</summary>
    public static string Aiarty(Row r) => Regex.Match(r.OldName ?? "", "aiarty", RegexOptions.IgnoreCase) is { Success: true } m ? m.Value : "";

    static string KeywordSuffix(string name)
    {
        var n = name.ToLowerInvariant();
        if (n.Contains("enhanc")) return "enhanced";
        if (Regex.IsMatch(n, @"special|[-_]sp[-_.]")) return "special";
        if (Regex.IsMatch(n, @"sample|trailer")) return "sample";
        return "";
    }

    class TitleItem
    {
        public string Full, Name, Base, Ext, Dir, DirName;
        public bool IsDisc;
        public FileInfo File;
    }

    // ---------------------------------------------------------------- DVD / Blu-ray folders

    /// <summary>Folders that hold a DVD (VIDEO_TS) or Blu-ray (BDMV) structure. Each is one title, kept whole.</summary>
    public static List<string> FindDiscFolders(string root)
    {
        root = root.TrimEnd('\\');
        var found = new List<string>();
        foreach (var d in new DirectoryInfo(root).EnumerateDirectories("*", SearchOption.AllDirectories))
        {
            string title = null;
            var n = d.Name.ToUpperInvariant();
            if ((n == "VIDEO_TS" || n == "BDMV") && d.Parent != null) title = d.Parent.FullName;
            else if (File.Exists(Path.Combine(d.FullName, "VIDEO_TS.IFO")) || File.Exists(Path.Combine(d.FullName, "index.bdmv"))) title = d.FullName;
            if (title == null) continue;
            title = title.TrimEnd('\\');
            if (string.Equals(title, root, StringComparison.OrdinalIgnoreCase)) continue;   // the scanned folder itself can't be renamed
            found.Add(title);
        }
        found = found.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // only the outermost folder of each disc
        return found.Where(t => !found.Any(o => !o.Equals(t, StringComparison.OrdinalIgnoreCase) && t.StartsWith(o + "\\", StringComparison.OrdinalIgnoreCase))).ToList();
    }

    /// <summary>
    /// Resolution of a DVD image without mounting it: walks the ISO 9660 directory to VIDEO_TS\VTS_01_0.IFO and reads
    /// its video standard (NTSC = 480 lines, PAL = 576). Returns 0 when it is not a readable DVD image (e.g. a Blu-ray ISO).
    /// </summary>
    static int IsoDvdHeight(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            byte[] Sector(long lba, int count = 1)
            {
                var b = new byte[2048 * count];
                fs.Seek(lba * 2048, SeekOrigin.Begin);
                int got = 0; while (got < b.Length) { int n = fs.Read(b, got, b.Length - got); if (n <= 0) break; got += n; }
                return b;
            }
            var pvd = Sector(16);
            if (pvd[0] != 1 || Encoding.ASCII.GetString(pvd, 1, 5) != "CD001") return 0;
            (uint lba, uint size) Find(uint dirLba, uint dirSize, Func<string, bool, bool> match)
            {
                var data = Sector(dirLba, (int)Math.Min(64, (dirSize + 2047) / 2048));
                for (int p = 0; p < data.Length;)
                {
                    int len = data[p];
                    if (len == 0) { p = (p / 2048 + 1) * 2048; continue; }   // records never cross a sector end
                    var name = Encoding.ASCII.GetString(data, p + 33, data[p + 32]).Split(';')[0];
                    bool isDir = (data[p + 25] & 2) != 0;
                    if (match(name.ToUpperInvariant(), isDir)) return (BitConverter.ToUInt32(data, p + 2), BitConverter.ToUInt32(data, p + 10));
                    p += len;
                }
                return (0, 0);
            }
            var root = (BitConverter.ToUInt32(pvd, 156 + 2), BitConverter.ToUInt32(pvd, 156 + 10));
            var vts = Find(root.Item1, root.Item2, (n, d) => d && n == "VIDEO_TS");
            if (vts.lba == 0) return 0;
            var ifo = Find(vts.lba, vts.size, (n, d) => !d && Regex.IsMatch(n, @"^VTS_\d\d_0\.IFO$"));
            if (ifo.lba == 0) return 0;
            var vtsi = Sector(ifo.lba);
            if (Encoding.ASCII.GetString(vtsi, 0, 12) != "DVDVIDEO-VTS") return 0;
            int standard = (vtsi[0x200] >> 4) & 3;   // video attributes of the title set: 0 = NTSC, 1 = PAL
            return standard == 1 ? 576 : 480;
        }
        catch { return 0; }
    }

    /// <summary>Resolution of a disc: the height of its largest title file (VOB on DVD, M2TS on Blu-ray).</summary>
    static int DiscHeight(string dir)
    {
        try
        {
            var biggest = Directory.EnumerateFiles(dir, "*.vob", SearchOption.AllDirectories)
                .Where(f => !Path.GetFileName(f).Equals("VIDEO_TS.VOB", StringComparison.OrdinalIgnoreCase))
                .Concat(Directory.EnumerateFiles(dir, "*.m2ts", SearchOption.AllDirectories))
                .Select(f => new FileInfo(f)).OrderByDescending(f => f.Length).FirstOrDefault();
            return biggest == null ? 0 : Height(biggest.FullName);
        }
        catch { return 0; }
    }

    // Japanese / English name hints already present in the old file name
    static string JpFromName(string s)
    {
        var junk = new[] { "通販", "ブルーレイ", "ディスク", "原创", "少女偶像" };
        foreach (Match m in Regex.Matches(s, @"[\p{IsCJKUnifiedIdeographs}\p{IsHiragana}\p{IsKatakana}ー]{2,8}"))
            if (!junk.Any(j => m.Value.Contains(j))) return m.Value;
        return "";
    }

    /// <summary>
    /// A file with no release code but "name - title" (e.g. "風友セリーヌ - Eight", "Celine Kazetomo - Megami No Sugao"):
    /// the web is searched for the name and title, and the code mentioned most often wins. A romaji name is first
    /// turned into the Japanese one (the name written next to it most often), since titles are listed in Japanese.
    /// </summary>
    static (string Code, string Jp, string En)? CodeFromNameTitle(string baseName)
    {
        if (!(Sources.UseYahoo || Sources.UseSearx || Sources.UseBing)) return null;
        var b = Regex.Replace(baseName, @"[\[\(【].*?[\]\)】]|aiarty\S*|\b\d{3,4}p\b|\b(sample|special|enhanced)\b", " ", RegexOptions.IgnoreCase);
        var parts = Regex.Split(b, @"\s+[-–—]\s+|\s*_-_\s*").Select(x => x.Trim(' ', '_', '.')).Where(x => x != "").ToList();
        if (parts.Count < 2) return null;   // a name and a title are needed
        var name = parts[0]; var title = string.Join(" ", parts.Skip(1));
        var jp = JpFromName(name) == name ? name : "";
        var en = jp == "" && Regex.IsMatch(name, @"^[A-Za-z][A-Za-z .'-]{2,40}$") ? name.ToLowerInvariant() : "";
        if (jp == "" && en == "") return null;

        var junk = new HashSet<string> { "ISBN", "ISSN", "JAN", "ASIN", "HTTP", "HTTPS", "AVI", "MP", "MKV", "WMV", "DVD", "BD", "CD", "HD", "FHD", "UHD",
            "ID", "NO", "VOL", "PART", "PDF", "ZIP", "RAR", "JPG", "PNG", "UTF", "ISO", "GB", "MB", "KB", "SS", "PC", "TV", "FC", "COVID" };
        var score = new Dictionary<string, int>();
        void Count(string text)
        {
            foreach (Match m in Regex.Matches(text, @"(?<![A-Za-z0-9])([A-Z]{2,6})\s?-?\s?(\d{2,5})([A-Z])?(?![A-Za-z0-9])"))
                if (!junk.Contains(m.Groups[1].Value))
                {
                    var c = m.Groups[1].Value + "-" + m.Groups[2].Value + m.Groups[3].Value;
                    score[c] = score.GetValueOrDefault(c) + 1;
                }
        }
        (string, int, int) Best() { var o = score.OrderByDescending(x => x.Value).ToList(); return o.Count == 0 ? ("", 0, 0) : (o[0].Key, o[0].Value, o.Count > 1 ? o[1].Value : 0); }

        Count(Sources.SearchWeb(name + " " + title, name));
        var (code, n1, n2) = Best();
        if ((n1 < 2 || n1 == n2) && jp == "")
        {
            // the Japanese name: the one written right next to the romaji name most often
            var t = Sources.SearchWeb("\"" + name + "\" DVD", name);
            var near = new Dictionary<string, int>();
            foreach (Match m in Regex.Matches(t, Regex.Escape(name), RegexOptions.IgnoreCase))
            {
                var win = t.Substring(Math.Max(0, m.Index - 25), Math.Min(t.Length, m.Index + m.Length + 25) - Math.Max(0, m.Index - 25));
                foreach (Match k in Regex.Matches(win, @"[\p{IsCJKUnifiedIdeographs}\p{IsHiragana}\p{IsKatakana}ー]{3,8}"))
                    near[k.Value] = near.GetValueOrDefault(k.Value) + 1;
            }
            var top = near.OrderByDescending(x => x.Value).FirstOrDefault();
            if (top.Value >= 3)
            {
                jp = top.Key;
                Count(Sources.SearchWeb(jp + " " + title, jp));
                (code, n1, n2) = Best();
            }
        }
        if (n1 < 2 || n1 == n2) return null;
        return (code, jp, en);
    }

    static string EnFromName(string s, string code)
    {
        s = Regex.Replace(s, Regex.Escape(code), " ", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\S*\.(com|net|pw|tv|org|cc|me|xyz|info|asia)\S*|www\W+\w+(\W+\w{2,4}\b)?|\[[^\]]*\]|aiarty[^\s_]*|\d+\S*|GROUP|enhanced|special|sample|4k|fhd|uhd|bd|dvd", " ", RegexOptions.IgnoreCase);
        var words = Regex.Matches(s, @"(?<![A-Za-z])[A-Za-z]{2,}(?![A-Za-z])").Select(m => m.Value.ToLowerInvariant()).Where(w => !Sources.Junk(w)).ToList();
        return words.Count >= 2 ? string.Join(" ", words.Take(2)) : "";
    }

    // ---------------------------------------------------------------- resolution

    static string _ffprobe;
    static string FfProbe()
    {
        if (_ffprobe != null) return _ffprobe;
        _ffprobe = "";
        var cands = new List<string> { Path.Combine(AppContext.BaseDirectory, "ffprobe.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WinGet\Links\ffprobe.exe") };
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            if (dir.Trim() != "") cands.Add(Path.Combine(dir.Trim(), "ffprobe.exe"));
        foreach (var c in cands) if (File.Exists(c)) { _ffprobe = c; break; }
        return _ffprobe;
    }

    public static int Height(string path)
    {
        if (path.EndsWith(".iso", StringComparison.OrdinalIgnoreCase)) return IsoDvdHeight(path);
        var fp = FfProbe();
        if (fp != "")
        {
            try
            {
                var psi = new ProcessStartInfo(fp) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 };
                foreach (var a in new[] { "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=height", "-of", "csv=p=0", "--", path }) psi.ArgumentList.Add(a);
                using var p = Process.Start(psi);
                var o = p.StandardOutput.ReadToEnd();
                p.WaitForExit(60000);
                var m = Regex.Match(o, @"\d+");
                if (m.Success) return int.Parse(m.Value);
            }
            catch { }
        }
        try
        {
            var t = Type.GetTypeFromProgID("Shell.Application");
            dynamic sh = Activator.CreateInstance(t);
            dynamic folder = sh.NameSpace(Path.GetDirectoryName(path));
            dynamic item = folder.ParseName(Path.GetFileName(path));
            object h = item.ExtendedProperty("System.Video.FrameHeight");
            if (h != null) return Convert.ToInt32(h);
        }
        catch { }
        return 0;
    }

    // ---------------------------------------------------------------- scan

    /// <summary>
    /// Other spellings of the chosen English name found for this title ("yuuki mita" next to "yuki mita"): the
    /// shops, websites, the AI, the old file name and its folder. They're kept in the new name so nothing that
    /// was known is lost and the file can be found by either spelling. One performer only.
    /// </summary>
    public static List<string> EnglishVariants(Row r)
    {
        var res = new List<string>();
        var en = (r.English ?? "").Trim().ToLowerInvariant();
        if (en == "" || r.Japanese.Contains(' ')) return res;
        var cands = new List<string> { r.EnHint, r.DirEn };
        if (r.Info != null) cands.AddRange(r.Info.EnSrc.Keys);
        foreach (var c0 in cands)
        {
            var c = (c0 ?? "").Trim().ToLowerInvariant();
            if (c == "" || Sources.SameEnglish(c, en) || res.Any(x => Sources.SameEnglish(x, c))) continue;
            if (!Sources.SameEnglish(Sources.Romaji(c), Sources.Romaji(en))) continue;
            // written in the same word order as the chosen name
            var w = c.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (w.Length == 2 && Sources.Romaji(w[0]) != Sources.Romaji(en.Split(' ')[0])) c = w[1] + " " + w[0];
            res.Add(c);
        }
        return res;
    }

    public static string NewBase(Row r)
    {
        // a cover is named exactly like its video
        var v = r.Type == "cover" && r.Video != null ? r.Video : r;
        var alt = EnglishVariants(v);
        var english = alt.Count == 0 ? r.English : $"{r.English} ({string.Join(", ", alt)})";
        var name = string.Join(" ", new[] { english, r.Japanese }.Where(x => !string.IsNullOrWhiteSpace(x)));
        var b = $"{r.Date} {r.Code} - {name} {(r.Res != "" ? r.Res + "p" : "")} {r.Suffix} {v.Dup} {Aiarty(v)}";
        b = Regex.Replace(b, @"\s+", " ").Trim();
        return Regex.Replace(b, @"[\\/:*?""<>|]", "");
    }

    /// <summary>
    /// The 2-source check: each performer's Japanese and English name must be backed by at least two separate
    /// sources (shops, websites in the search results, the file or folder name, your names list), and the date by a
    /// shop or two websites. The Note column lists what backs each name.
    /// </summary>
    static void Verify(Row r, Dictionary<string, string> learned)
    {
        var info = r.Info;
        if (info == null) return;
        var names = LoadNames();
        var pairs = new List<(string Jp, string En)>();
        var jps = r.Japanese.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (jps.Length > 1)
            foreach (var j in jps)
            {
                var c = info.Cast.FirstOrDefault(x => x.Jp == j);
                pairs.Add((j, names.TryGetValue(j, out var n) ? n : c.En ?? ""));
            }
        else pairs.Add((r.Japanese, r.English));

        bool ok = true;
        var parts = new List<string>();
        foreach (var (j, e) in pairs)
        {
            var (js, es) = Sources.NameSupport(info, j, e, r.JpHint, r.EnHint, names);
            if (r.DirJp != "" && r.DirJp == j) js.Add("folder name");
            if (r.DirEn != "" && Sources.SameEnglish(r.DirEn, e)) es.Add("folder name");
            if (r.Learned && j != "" && learned.TryGetValue(j, out var le) && Sources.SameEnglish(le, e)) es.Add("another title in this scan");
            if (j == "" || e == "" || js.Count < 2 || es.Count < 2) ok = false;
            parts.Add($"{(j == "" ? "?" : j)} [{string.Join(", ", js)}] / {(e == "" ? "?" : e)} [{string.Join(", ", es)}]");
        }
        bool dateOk = Sources.DateVerified(info, r.Date);
        r.Verified = ok && dateOk;
        r.Note += (ok ? "names confirmed by 2+ sources: " : "names need a 2nd source - check: ") + string.Join("; ", parts) + "; ";
        if (!dateOk) r.Note += r.Date == "" ? "no release date found; " : "date found on only one website - check; ";
    }

    public static bool Ready(Row r) =>
        r.Type == "reorder" ||
        Regex.IsMatch(r.Date ?? "", @"^\d{8}$") && r.Code != "" && r.Japanese != "" && r.English != "" && (r.Res != "" || r.Type == "pictures");

    /// <summary>
    /// The folder a picture-only release goes into ("20110120 ENFD-5393 - names"): next to the main picture, or in
    /// the top folder when merging.
    /// </summary>
    public static string PictureFolder(Row r, string root, Options opt)
    {
        var lead = r.Video ?? r;
        return Path.Combine(opt.Flatten ? root.TrimEnd('\\') : Path.GetDirectoryName(lead.FullPath), NewBase(lead));
    }

    public static void Refresh(Row r)
    {
        if (r.Type == "pictures")
        {
            // the main picture is named like its folder, the others _1, _2 …
            r.NewName = r.Video == null ? NewBase(r) + r.Ext : NewBase(r.Video) + "_" + r.ExtraIndex + r.Ext;
            return;
        }
        if (r.Type == "extra")
        {
            var vb = r.Video.AlreadyNamed ? Path.GetFileNameWithoutExtension(r.Video.OldName) : NewBase(r.Video);
            r.NewName = vb + "_" + r.ExtraIndex + r.Ext;
            return;
        }
        if (r.AlreadyNamed) { r.NewName = r.OldName; return; }
        if (r.Code == "") return;
        r.NewName = NewBase(r) + r.Ext;
    }

    public static List<Row> Scan(string root, Options opt, Action<string> progress, CancellationToken ct)
    {
        root = root.TrimEnd('\\');
        var names = LoadNames();
        var rows = new List<Row>();
        var files = new DirectoryInfo(root).EnumerateFiles("*", SearchOption.AllDirectories)
            .Where(f => !Regex.IsMatch(f.Name, @"^_.*\.csv$")).ToList();
        // DVD / Blu-ray folders (VIDEO_TS, BDMV) are one title each: the folder is renamed, the disc files never touched
        var discs = FindDiscFolders(root);
        bool InDisc(string p) => discs.Any(d => p.StartsWith(d + "\\", StringComparison.OrdinalIgnoreCase));
        bool DirectlyInDisc(FileInfo f) => discs.Any(d => string.Equals(f.DirectoryName.TrimEnd('\\'), d, StringComparison.OrdinalIgnoreCase));
        var videos = files.Where(f => VideoExt.Contains(f.Extension.ToLowerInvariant()) && !InDisc(f.FullName)).ToList();
        // pictures directly in a disc folder can be its cover / extras; anything deeper belongs to the disc structure
        var images = files.Where(f => ImageExt.Contains(f.Extension.ToLowerInvariant()) && (!InDisc(f.FullName) || DirectlyInDisc(f))).ToList();
        string RelDir(string dir) { dir = dir.TrimEnd('\\'); return dir.Length > root.Length ? dir.Substring(root.Length + 1) : ""; }
        string Rel(FileInfo f) => RelDir(f.DirectoryName);

        var items = videos.Select(v => new TitleItem { Full = v.FullName, Name = v.Name, Base = Path.GetFileNameWithoutExtension(v.Name), Ext = v.Extension, Dir = v.DirectoryName, DirName = v.Directory.Name, File = v })
            .Concat(discs.Select(d => { var di = new DirectoryInfo(d); return new TitleItem { Full = d, Name = di.Name, Base = di.Name, Ext = "", Dir = di.Parent.FullName, DirName = di.Parent.Name, IsDisc = true }; }))
            .ToList();
        int i = 0;
        foreach (var v in items)
        {
            ct.ThrowIfCancellationRequested();
            i++; progress($"Looking up {i} of {items.Count}: {v.Name}");
            var r = new Row { Type = "video", IsDisc = v.IsDisc, Folder = RelDir(v.Dir), OldName = v.Name, FullPath = v.Full, Ext = v.Ext };
            rows.Add(r);
            var done = DoneName.Match(v.Name);
            if (done.Success)
            {
                r.AlreadyNamed = true; r.Code = done.Groups[1].Value; r.NewName = v.Name;
                var sm = Regex.Match(v.Base, @"\d+p (special|enhanced|sample)( |$)");
                if (sm.Success) r.Suffix = sm.Groups[1].Value;
                var coverDir = (v.IsDisc ? v.Full : v.Dir).TrimEnd('\\');
                var same = images.FirstOrDefault(im => string.Equals(im.DirectoryName.TrimEnd('\\'), coverDir, StringComparison.OrdinalIgnoreCase) && Path.GetFileNameWithoutExtension(im.Name) == v.Base);
                r.ExistingCover = same?.FullName;
                r.Note = v.IsDisc ? "disc folder, already renamed" : "already renamed";
                continue;
            }
            var c = GetCode(v.Base) ?? GetCode(v.DirName);
            (string Code, string Jp, string En)? byName = null;
            if (c == null)
            {
                progress($"Looking up {i} of {items.Count}: {v.Name} (searching the web for the name and title)");
                byName = CodeFromNameTitle(v.Base);
                if (byName != null) c = (byName.Value.Code, true);
            }
            if (c == null) { r.NoCode = true; r.Note = v.IsDisc ? "disc folder without a release code in its name" : "no release code in name"; continue; }
            r.Code = c.Value.Code; r.CodeGuessed = c.Value.Guess;
            var h = v.IsDisc ? DiscHeight(v.Full) : Height(v.Full);
            r.Res = h > 0 ? h.ToString() : "";
            r.Suffix = v.IsDisc ? KeywordSuffix(v.Name) : Suffix(v.File);
            if (v.IsDisc) r.Note += "disc folder: the folder is renamed, its files are kept as they are; ";
            var jpHint = byName?.Jp is { Length: > 0 } bj ? bj : JpFromName(v.Name);
            var enHint = byName?.En is { Length: > 0 } be ? be : EnFromName(v.Base, r.Code);
            // the names in the file name count as one source; the lookup searches until a second source agrees
            var info = Sources.Lookup(r.Code, jpHint, enHint);
            if (byName != null)
            {
                // the code came from a web search: the release must list the same person
                var people = info.Cast.Where(x => x.Jp != "" || x.En != "").ToList();
                bool same = people.Any(x => (jpHint != "" && x.Jp == jpHint) || (enHint != "" && x.En != "" && Sources.Romaji(x.En) == Sources.Romaji(enHint)));
                if (people.Count > 0 && !same)
                {
                    r.Code = ""; r.CodeGuessed = false; r.NoCode = true; r.Res = ""; r.Suffix = ""; r.Note = $"no release code in name; the web suggested {c.Value.Code}, but its cast is someone else";
                    continue;
                }
                r.Note += $"no code in the name: {r.Code} found by searching the web for the name and title - check; ";
            }
            r.Info = info;
            r.JpHint = jpHint; r.EnHint = enHint;
            r.Date = info.Date; r.Genre = info.Genre; r.Sources = string.Join(", ", info.Sources.Distinct());
            var cast = info.Cast.Where(x => x.Jp != "" || x.En != "").ToList();
            if (cast.Count > 0)
            {
                r.Japanese = string.Join(" ", cast.Select(x => x.Jp).Where(x => x != ""));
                var en = cast.Select(x => x.Jp != "" && names.TryGetValue(x.Jp, out var n) ? n : x.En).ToList();
                if (en.All(e => e != "")) r.English = string.Join(" ", en);
            }
            // hints from the file name, then from the folder it sits in (e.g. a folder named after the performer)
            var baseName = v.Base;
            var dirName = v.DirName;
            var jpDir = JpFromName(dirName);
            var enFile = EnFromName(baseName, r.Code);
            var enDir = EnFromName(dirName, r.Code);
            // names from the file/folder are only a starting point: the 2-source check below decides if they hold
            if (r.Japanese == "" && jpHint != "") { r.Japanese = jpHint; r.Note += "Japanese name taken from file name; "; }
            if (r.Japanese == "" && jpDir != "") { r.Japanese = jpDir; r.Note += "Japanese name taken from folder name; "; }
            if (r.English == "" && r.Japanese != "" && names.TryGetValue(r.Japanese, out var known)) r.English = known;
            if (r.English == "" && enFile != "") { r.English = enFile; r.Note += "English name taken from file name; "; }
            // the folder's English name is only used when we have no Japanese name from the web (else it may belong to someone else)
            if (r.English == "" && enDir != "" && (r.Japanese == "" || r.Note.Contains("Japanese name taken from")))
            { r.English = enDir; r.Note += "English name taken from folder name; "; }
            if (r.Japanese == "" && r.English != "")
            {
                var jpKnown = names.FirstOrDefault(kv => kv.Value == r.English).Key;
                if (!string.IsNullOrEmpty(jpKnown)) r.Japanese = jpKnown;
            }
            r.DirEn = enDir; r.DirJp = jpDir; r.DirName = dirName;
            if (info.AiNote != "") r.Note += info.AiNote + "; ";
            if (info.AiDisagrees) r.NeedsCheck = true;
            if (info.FromSearch) r.Note += $"web search ({info.SearchNote}); ";
            else if (Web.Offline) r.Note += "couldn't connect to the internet - a VPN, firewall or security app may be blocking DiscRenamer; ";
            else if (!info.Found && info.Snippets.Count == 0) r.Note += "not found online - check date/names; ";
            if (r.Res == "") r.Note += "resolution unknown; ";
            if (r.CodeGuessed) r.Note += "code guessed from name; ";
            if (r.Suffix != "") r.Note += $"marked '{r.Suffix}' - clear it if wrong; ";
        }

        // learn from the whole scan: a Japanese name seen with an English name on one title fills the
        // other titles that only got one half (e.g. 寺田安裕香 <-> ayuka terada)
        var learned = new Dictionary<string, string>(names);
        foreach (var x in rows.Where(x => x.Type == "video" && x.Japanese != "" && x.English != "" && !x.Japanese.Contains(' ') && !x.Note.Contains("taken from")))
            if (!learned.ContainsKey(x.Japanese)) learned[x.Japanese] = x.English;
        foreach (var x in rows.Where(x => x.Type == "video" && !x.AlreadyNamed && !x.NoCode))
        {
            if (x.English == "" && x.Japanese != "" && learned.TryGetValue(x.Japanese, out var en)) { x.English = en; x.Note += "English name learned from another title in this scan; "; x.Learned = true; }
            if (x.Japanese == "" && x.English != "")
            {
                var j = learned.FirstOrDefault(kv => kv.Value == x.English).Key;
                if (!string.IsNullOrEmpty(j)) { x.Japanese = j; x.Note += "Japanese name learned from another title in this scan; "; x.Learned = true; }
            }
            // the folder is named after someone other than the online data says: worth a look
            var dirPerson = x.DirEn != "" ? x.DirEn : x.DirJp;
            bool sameAsDir = (x.DirEn != "" && x.English != "" && (x.English.Contains(x.DirEn) || x.DirEn.Contains(x.English)))
                             || (x.DirJp != "" && x.Japanese.Contains(x.DirJp))
                             || (x.DirEn != "" && x.Japanese != "" && learned.TryGetValue(x.Japanese, out var le) && le.Contains(x.DirEn));
            if (dirPerson != "" && (x.English != "" || x.Japanese != "") && !sameAsDir && !x.Note.Contains("folder name"))
            { x.Note += $"folder is named '{x.DirName}' but this title lists {x.English} {x.Japanese} - check; "; x.NeedsCheck = true; }
            Verify(x, learned);
        }

        MarkDuplicates(root, rows, opt);

        // cover images that belong to a video
        // the DVD cover is the main picture: full jacket or front cover first, never a screenshot sheet
        // (only pictures named after a release are looked at, so big screenshot folders cost nothing)
        int CoverOrder(FileInfo im) => PicCode(im.Name) != null ? (int)Covers.KindOf(im.FullName) : 9;
        foreach (var im in images.OrderBy(CoverOrder).ThenBy(x => x.FullName, StringComparer.OrdinalIgnoreCase))
        {
            if (DoneName.IsMatch(im.Name)) continue;
            var rel = Rel(im);
            if (Regex.IsMatch(im.Name, @"\.s\.|screenshot|^\d+\.|-\d{2}\.|capture", RegexOptions.IgnoreCase) || rel.Contains("screenshots", StringComparison.OrdinalIgnoreCase)) continue;
            var pc = PicCode(im.Name);
            if (pc == null) continue;
            if (Covers.KindOf(im.FullName) == Covers.Kind.Screenshots) continue;   // goes with the extra pictures instead
            var vids = rows.Where(x => x.Type == "video" && x.Code == pc && !x.AlreadyNamed).ToList();
            var main = vids.Where(x => x.Suffix == "" && x.Dup == "").OrderBy(x => x.Folder == rel ? 0 : 1).Concat(vids).FirstOrDefault();
            if (main == null || main.CoverRow != null) continue;   // photo sets, extra images: left alone
            var r = new Row { Type = "cover", Folder = rel, OldName = im.Name, FullPath = im.FullName, Ext = im.Extension, Code = pc,
                Date = main.Date, English = main.English, Japanese = main.Japanese, Res = main.Res, Suffix = main.Suffix, Genre = main.Genre,
                Video = main, Note = "cover for " + main.OldName };
            main.CoverRow = r; main.ExistingCover = im.FullName;
            rows.Add(r);
        }

        // extra pictures of a release (screenshots, contact sheets, trickplay, other jackets): named after the
        // video with _1, _2 … so they stay together. Pictures already named that way are left as they are.
        var taken = new HashSet<string>(rows.Where(x => x.Type == "cover").Select(x => x.FullPath), StringComparer.OrdinalIgnoreCase);
        foreach (var v in rows.Where(x => x.Type == "video" && x.ExistingCover != null)) taken.Add(v.ExistingCover);
        var extras = new Dictionary<Row, List<FileInfo>>();
        // numbered in this order: back cover, other pictures, then screenshot sheets
        foreach (var im in images.Where(x => !taken.Contains(x.FullName) && !DoneName.IsMatch(x.Name))
                     .OrderBy(x => GetCode(Path.GetFileNameWithoutExtension(x.Name)) != null ? (int)Covers.KindOf(x.FullName) : (int)Covers.Kind.Screenshots)
                     .ThenBy(x => x.FullName, StringComparer.OrdinalIgnoreCase))
        {
            var bn = Path.GetFileNameWithoutExtension(im.Name);
            var code = GetCode(bn)?.Code;
            if (code == null && im.Directory.Name.Equals("screenshots", StringComparison.OrdinalIgnoreCase) && im.Directory.Parent != null)
                code = GetCode(im.Directory.Parent.Name)?.Code;
            if (code == null) continue;
            var vids = rows.Where(x => x.Type == "video" && !x.NoCode && x.Code == code).ToList();
            if (vids.Count == 0) continue;
            var rel = Rel(im);
            // a picture that says special / enhanced / sample belongs to that version of the video
            var lower = im.Name.ToLowerInvariant();
            var want = lower.Contains("special") || Regex.IsMatch(lower, @"[-_]sp[-_.]") ? "special" : lower.Contains("enhanc") ? "enhanced" : lower.Contains("sample") ? "sample" : "";
            var main = vids.OrderBy(x => x.Suffix == want ? 0 : 1).ThenBy(x => x.Dup == "" ? 0 : 1)
                           .ThenBy(x => x.Folder == rel || rel.StartsWith(x.Folder + "\\") ? 0 : 1).First();
            if (!extras.TryGetValue(main, out var list)) extras[main] = list = new List<FileInfo>();
            list.Add(im);
        }
        foreach (var kv in extras)
        {
            var v = kv.Key;
            // continue after any numbers already used next to the video
            var vbase = v.AlreadyNamed ? Path.GetFileNameWithoutExtension(v.OldName) : NewBase(v);
            int next = 1;
            var vdir = Path.GetDirectoryName(v.FullPath);
            foreach (var f in Directory.EnumerateFiles(vdir, vbase + "_*"))
            {
                var m = Regex.Match(Path.GetFileNameWithoutExtension(f), "_(\\d+)$");
                if (m.Success) next = Math.Max(next, int.Parse(m.Groups[1].Value) + 1);
            }
            foreach (var im in kv.Value)
                rows.Add(new Row { Type = "extra", Folder = Rel(im), OldName = im.Name, FullPath = im.FullName, Ext = im.Extension, Code = v.Code,
                    Date = v.Date, English = v.English, Japanese = v.Japanese, Res = v.Res, Suffix = v.Suffix, Genre = v.Genre,
                    Video = v, ExtraIndex = next++, Note = "extra picture for " + v.OldName });
        }

        // pictures of a release that has no video here (a cover, screenshots …): the release is looked up and named
        // like a title, and at Apply its pictures go into a new folder of that name. The biggest picture is the main
        // one (named like the folder), the others get _1, _2 …
        var usedPics = new HashSet<string>(rows.Where(x => x.Type is "cover" or "extra").Select(x => x.FullPath), StringComparer.OrdinalIgnoreCase);
        foreach (var v in rows.Where(x => x.ExistingCover != null)) usedPics.Add(v.ExistingCover);
        var lone = new Dictionary<string, List<FileInfo>>();
        if (opt.PictureFolders) foreach (var im in images.OrderBy(x => x.FullName, StringComparer.OrdinalIgnoreCase))
        {
            if (usedPics.Contains(im.FullName) || InDisc(im.FullName) || DoneName.IsMatch(im.Name) || DoneName.IsMatch(im.Directory.Name)) continue;
            var code = PicCode(im.Name);
            if (code == null && im.Directory.Name.Equals("screenshots", StringComparison.OrdinalIgnoreCase) && im.Directory.Parent != null)
                code = GetCode(im.Directory.Parent.Name)?.Code;
            if (code == null || rows.Any(x => x.Type == "video" && x.Code == code)) continue;
            if (!lone.TryGetValue(code, out var list)) lone[code] = list = new List<FileInfo>();
            list.Add(im);
        }
        foreach (var (code, pics) in lone)
        {
            ct.ThrowIfCancellationRequested();
            progress("Looking up pictures of " + code);
            long Area(FileInfo f) { var s = Covers.MeasureFile(f.FullName); return s == null ? 0 : (long)s.Value.Width * s.Value.Height; }
            // the DVD cover first (full jacket or front), then the back, other pictures, screenshot sheets; biggest first within each
            var ordered = pics.OrderBy(f => (int)Covers.KindOf(f.FullName)).ThenByDescending(Area).ToList();
            var first = ordered[0];
            var jpHint = JpFromName(first.Name); var enHint = EnFromName(Path.GetFileNameWithoutExtension(first.Name), code);
            var info = Sources.Lookup(code, jpHint, enHint);
            var lead = new Row { Type = "pictures", Folder = Rel(first), OldName = first.Name, FullPath = first.FullName, Ext = first.Extension, Code = code,
                Date = info.Date, Genre = info.Genre, Sources = string.Join(", ", info.Sources.Distinct()), Info = info, JpHint = jpHint, EnHint = enHint };
            var cast = info.Cast.Where(x => x.Jp != "" || x.En != "").ToList();
            if (cast.Count > 0)
            {
                lead.Japanese = string.Join(" ", cast.Select(x => x.Jp).Where(x => x != ""));
                var en = cast.Select(x => x.Jp != "" && names.TryGetValue(x.Jp, out var n) ? n : x.En).ToList();
                if (en.All(e => e != "")) lead.English = string.Join(" ", en);
            }
            if (lead.Japanese == "" && jpHint != "") lead.Japanese = jpHint;
            if (lead.English == "" && lead.Japanese != "" && names.TryGetValue(lead.Japanese, out var known)) lead.English = known;
            if (lead.English == "" && enHint != "") lead.English = enHint;
            lead.Note = $"no video of {code} here: its {pics.Count} picture(s) go into a new folder named like the release; ";
            if (info.FromSearch) lead.Note += $"web search ({info.SearchNote}); ";
            Verify(lead, learned);
            rows.Add(lead);
            int k = 1;
            foreach (var im in ordered.Skip(1))
                rows.Add(new Row { Type = "pictures", Folder = Rel(im), OldName = im.Name, FullPath = im.FullName, Ext = im.Extension, Code = code,
                    Date = lead.Date, English = lead.English, Japanese = lead.Japanese, Genre = lead.Genre, Video = lead, ExtraIndex = k++,
                    Note = "picture of " + code + ", goes with " + first.Name });
        }

        // pictures renamed earlier ("… 480p.jpg", "… 480p_1.jpg" …): if a screenshot sheet holds the main name and the
        // DVD cover is one of the numbered ones, the names are swapped round so the cover is first again
        foreach (var g in images.Where(im => DoneName.IsMatch(im.Name))
                     .Select(im => (im, m: Regex.Match(Path.GetFileNameWithoutExtension(im.Name), @"^(.*?)(?:_(\d+))?$")))
                     .GroupBy(x => (x.im.DirectoryName + "\\" + x.m.Groups[1].Value).ToLowerInvariant()))
        {
            var set = g.Select(x => (x.im, Index: x.m.Groups[2].Success ? int.Parse(x.m.Groups[2].Value) : 0, Base: x.m.Groups[1].Value)).ToList();
            if (set.Count < 2 || set.Select(x => x.Index).Distinct().Count() != set.Count) continue;
            ct.ThrowIfCancellationRequested();
            // same slots as now, filled cover first; pictures of the same kind keep their order
            var slots = set.Select(x => x.Index).OrderBy(i => i).ToList();
            var want = set.OrderBy(x => (int)Covers.KindOf(x.im.FullName)).ThenBy(x => x.Index).ToList();
            if (want.Select(x => x.Index).SequenceEqual(slots)) continue;
            progress("Putting the cover first for " + set[0].Base);
            for (int s = 0; s < want.Count; s++)
            {
                var (im, idx, bas) = want[s];
                var newName = bas + (slots[s] == 0 ? "" : "_" + slots[s]) + im.Extension;
                if (newName.Equals(im.Name, StringComparison.OrdinalIgnoreCase)) continue;
                var kind = Covers.KindOf(im.FullName);
                rows.Add(new Row { Type = "reorder", Folder = Rel(im), OldName = im.Name, NewName = newName, FullPath = im.FullName, Ext = im.Extension,
                    Code = DoneName.Match(im.Name).Groups[1].Value,
                    Note = (slots[s] == 0 ? $"the {kind.ToString().ToLowerInvariant()} becomes the main picture" : $"{kind.ToString().ToLowerInvariant()} moves to number {slots[s]}") + "; " });
            }
        }

        foreach (var r in rows)
        {
            if (r.Type == "reorder") { r.Apply = true; continue; }
            Refresh(r);
            if (r.Type == "video" && !r.NoCode)
            {
                bool hasCover = r.ExistingCover != null;
                r.Cover = hasCover ? (opt.UpgradeCovers ? "upgrade if bigger" : "has cover") : (opt.DownloadCovers ? "find online" : "none");
            }
            if (r.AlreadyNamed) r.Apply = r.Cover == "find online" || r.Cover == "upgrade if bigger";
            else if (r.Type == "extra") r.Apply = r.Video.AlreadyNamed || r.Video.Apply;
            else if (r.Type == "cover") r.Apply = r.Video.Apply;
            // every title is ticked; one that isn't complete, or whose names and date aren't backed by two separate
            // sources, is shown yellow so it gets a look. Rows still missing a date, name or resolution are skipped at Apply.
            else if (!r.NoCode) { r.Unsure = !(Ready(r) && r.Verified && !r.NeedsCheck); r.Apply = true; }
        }
        foreach (var r in rows.Where(x => x.Type is "cover" or "extra" or "pictures" && x.Video != null)) r.Unsure = r.Video.Unsure;

        // covers are found now, during the scan, so the table shows what Apply will save; Apply only writes them
        if (opt.DownloadCovers || opt.UpgradeCovers)
        {
            var todo = rows.Where(r => r.Type == "video" && !r.NoCode && r.Code != "" && r.Cover is "find online" or "upgrade if bigger" && (r.AlreadyNamed || Ready(r))).ToList();
            int k = 0;
            foreach (var r in todo)
            {
                ct.ThrowIfCancellationRequested();
                k++; progress($"Finding cover {k} of {todo.Count}: {r.Code}");
                var best = Covers.Find(r.Code, r.Info ?? Sources.Lookup(r.Code, ""));
                r.Found = best; r.CoverSearched = true;
                if (r.Cover == "find online") r.Cover = best == null ? "none found online" : "found: " + best.Description;
                else
                {
                    var sz = r.ExistingCover != null ? Covers.MeasureFile(r.ExistingCover) : null;
                    bool bigger = best != null && sz != null && (long)sz.Value.Width * sz.Value.Height < best.Area;
                    r.Cover = bigger ? $"replace with bigger: {best.Description}" : "has cover (none bigger online)";
                    if (!bigger) r.Found = null;
                }
                if (r.AlreadyNamed) r.Apply = r.Found != null;   // nothing to do for it otherwise
            }
        }
        CheckClashes(rows);
        return rows;
    }

    /// <summary>
    /// Files of the same title (same code and suffix, in the same folder, or anywhere when merging into the top
    /// folder) are copies of one title: the biggest is the main one, the others get "dup" + their resolution at the end of the
    /// name ("dup720"), and a number if that's taken too ("dup720-2"). A file already renamed stays the main one.
    /// </summary>
    static void MarkDuplicates(string root, List<Row> rows, Options opt)
    {
        var vids = rows.Where(x => x.Type == "video" && !x.NoCode && x.Code != "").ToList();
        // the same title: same release code and suffix (sample / special …), whatever the resolution
        string Key(Row x)
        {
            var dir = opt.Flatten ? root : Path.GetDirectoryName(x.FullPath.TrimEnd('\\'));
            return (dir + "|" + x.Code + "|" + x.Suffix + "|" + Aiarty(x)).ToLowerInvariant();   // an Aiarty upscale isn't a duplicate of the original
        }
        foreach (var g in vids.GroupBy(Key).Where(g => g.Count() > 1))
        {
            var ordered = g.OrderBy(x => x.AlreadyNamed ? 0 : 1).ThenByDescending(SizeOf).ToList();
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var main = ordered[0];
            foreach (var x in ordered.Skip(1).Where(x => !x.AlreadyNamed))
            {
                var tag = "dup" + x.Res;
                for (int n = 2; !used.Add(tag); n++) tag = "dup" + x.Res + "-" + n;
                x.Dup = tag;
                x.Note += $"same title as the bigger {main.OldName} ({SizeOf(main) / 1048576:N0} MB vs {SizeOf(x) / 1048576:N0} MB) - marked {tag}; ";
            }
            main.Note += $"biggest of {g.Count()} copies - kept as the main one; ";
        }
    }

    static long SizeOf(Row r)
    {
        try
        {
            if (r.IsDisc) return new DirectoryInfo(r.FullPath).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
            return new FileInfo(r.FullPath).Length;
        }
        catch { return 0; }
    }

    public static void CheckClashes(List<Row> rows)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in rows.Where(x => x.Apply && !x.AlreadyNamed && x.Type != "reorder"))   // reordered pictures swap names among themselves
        {
            var dir = Path.GetDirectoryName(r.FullPath);
            var key = Path.Combine(dir, r.NewName);
            if (!seen.Add(key) || ((File.Exists(key) || Directory.Exists(key)) && !key.Equals(r.FullPath, StringComparison.OrdinalIgnoreCase)))
            { r.Apply = false; if (!r.Note.Contains("name clash")) r.Note += "name clash - set a suffix; "; }
        }
    }

    // ---------------------------------------------------------------- apply

    public static string Apply(string root, List<Row> rows, Options opt, Action<string> progress)
    {
        root = root.TrimEnd('\\');
        var log = new List<string[]>();
        void Log(string a, string from, string to, string src, string res) => log.Add(new[] { a, from, to, src, res });

        // folders that hold real files now: only these may be removed after merging, once this run has emptied them.
        // Folders that are already empty (or hold only Thumbs.db / desktop.ini / shortcuts) are someone's own
        // structure (pics\, B1\A9\ …) and are left exactly as they are.
        var hadFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (opt.Flatten)
            foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                if (FolderJunk(f) != null) continue;
                for (var d = f.Directory; d != null && !d.FullName.TrimEnd('\\').Equals(root, StringComparison.OrdinalIgnoreCase); d = d.Parent)
                    if (!hadFiles.Add(d.FullName.TrimEnd('\\'))) break;
            }

        // every row is ticked after a scan, so anything still missing a date, name or resolution is skipped here
        foreach (var r in rows.Where(x => x.Apply && !x.AlreadyNamed && !x.NoCode && !Ready(x)))
        { r.Apply = false; Log("skipped", r.FullPath, "", "", "missing date/name/resolution"); }
        // pictures renamed earlier that swap names (cover first): through a temporary name, so no name is ever taken
        var swaps = rows.Where(x => x.Apply && x.Type == "reorder").ToList();
        var parked = new List<(Row r, string tmp)>();
        foreach (var r in swaps)
        {
            var tmp = Path.Combine(Path.GetDirectoryName(r.FullPath), "_reorder-" + Guid.NewGuid().ToString("N")[..8] + r.Ext);
            try { File.Move(r.FullPath, tmp); Log("rename", r.FullPath, tmp, "", "ok"); parked.Add((r, tmp)); }
            catch (Exception e) { Log("rename", r.FullPath, tmp, "", "error: " + e.Message); }
        }
        foreach (var (r, tmp) in parked)
        {
            var dest = Path.Combine(Path.GetDirectoryName(r.FullPath), r.NewName);
            progress("Renaming " + r.OldName);
            try
            {
                if (File.Exists(dest)) throw new IOException("name already used");
                File.Move(tmp, dest); r.DonePath = dest; Log("rename", tmp, dest, "", "ok");
            }
            catch (Exception e)
            {
                // put it back under its old name rather than leave a temporary name behind
                try { File.Move(tmp, r.FullPath); Log("rename", tmp, r.FullPath, "", "ok"); } catch { }
                Log("rename", r.FullPath, dest, "", "error: " + e.Message);
            }
        }

        var todo = rows.Where(x => x.Apply && !x.AlreadyNamed && !x.NoCode && x.Type != "reorder" && x.NewName != "" && x.NewName != x.OldName).ToList();
        // pictures inside a disc folder are renamed before the folder itself, because their paths change with it
        todo = todo.Where(x => x.Video?.IsDisc == true).Concat(todo.Where(x => x.Video?.IsDisc != true)).ToList();
        foreach (var r in todo)
        {
            bool insideDisc = r.Video?.IsDisc == true;
            var dir = opt.Flatten && !insideDisc ? root : Path.GetDirectoryName(r.FullPath);
            if (r.Type == "pictures")
            {
                // pictures of a release with no video: into a folder named like the release
                dir = PictureFolder(r, root, opt);
                if (!Directory.Exists(dir))
                {
                    try { Directory.CreateDirectory(dir); Log("mkdir", "", dir, "", "ok"); }
                    catch (Exception e) { Log("mkdir", "", dir, "", "error: " + e.Message); continue; }
                }
            }
            var dest = Path.Combine(dir, r.NewName);
            progress("Renaming " + r.OldName);
            // an extra picture follows its video: if the video could not be renamed, leave the picture alone too
            if (r.Type == "extra" && !r.Video.AlreadyNamed && (insideDisc ? !r.Video.Apply : r.Video.DonePath == null))
            { Log("rename", r.FullPath, dest, "", "skipped: its video was not renamed"); continue; }
            if (File.Exists(dest) || Directory.Exists(dest)) { Log("rename", r.FullPath, dest, "", "skipped: target exists"); continue; }
            try
            {
                if (r.IsDisc)
                {
                    // a DVD/Blu-ray title: rename (and with "merge", move) the whole folder; nothing inside changes
                    Directory.Move(r.FullPath, dest); r.DonePath = dest; Log("renamedir", r.FullPath, dest, "", "ok");
                    var oldPrefix = r.FullPath.TrimEnd('\\') + "\\";
                    foreach (var x in rows.Where(x => x.DonePath != null && x.DonePath.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase)))
                        x.DonePath = dest + "\\" + x.DonePath.Substring(oldPrefix.Length);
                    if (r.ExistingCover != null && r.ExistingCover.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase))
                        r.ExistingCover = dest + "\\" + r.ExistingCover.Substring(oldPrefix.Length);
                }
                else { File.Move(r.FullPath, dest); r.DonePath = dest; Log("rename", r.FullPath, dest, "", "ok"); }
                if (r.Type == "video") RememberName(r.Japanese, r.English);   // names you approved are remembered for next time
            }
            catch (Exception e) { Log(r.IsDisc ? "renamedir" : "rename", r.FullPath, dest, "", "error: " + e.Message); }
        }
        foreach (var r in rows.Where(x => x.AlreadyNamed && x.Apply)) r.DonePath = r.FullPath;
        foreach (var r in rows.Where(x => x.Type == "cover" && x.DonePath != null && x.Video != null)) r.Video.ExistingCover = r.DonePath;

        if (opt.DownloadCovers || opt.UpgradeCovers)
        {
            foreach (var v in rows.Where(x => x.Type == "video" && x.DonePath != null && x.Code != ""))
            {
                bool has = v.ExistingCover != null && File.Exists(v.ExistingCover);
                if (has && !opt.UpgradeCovers) continue;
                if (!has && !opt.DownloadCovers) continue;
                if (v.CoverSearched && v.Found == null) { if (!has) Log("cover", "", "", "", "skipped: no cover found for " + v.Code); continue; }
                if (!v.CoverSearched) progress("Finding cover for " + v.Code);   // only when the scan didn't (e.g. a row you completed by hand)
                var best = v.CoverSearched ? v.Found : Covers.Find(v.Code, v.Info ?? Sources.Lookup(v.Code, ""));
                // a disc's cover goes inside its folder, named like the folder, so the title stays together
                var dest = v.IsDisc
                    ? Path.Combine(v.DonePath, Path.GetFileName(v.DonePath.TrimEnd('\\')) + best?.Ext)
                    : Path.Combine(Path.GetDirectoryName(v.DonePath), Path.GetFileNameWithoutExtension(v.DonePath) + best?.Ext);
                if (best == null) { Log("cover", "", "", "", "skipped: no cover found for " + v.Code); continue; }
                try
                {
                    if (has)
                    {
                        var sz = Covers.MeasureFile(v.ExistingCover);
                        if (sz == null || (long)sz.Value.Width * sz.Value.Height >= best.Area) continue;   // existing one is as big or unknown
                        var bdir = Path.Combine(root, "_replaced-covers");
                        Directory.CreateDirectory(bdir);
                        var bak = Path.Combine(bdir, Path.GetFileName(v.ExistingCover));
                        if (File.Exists(bak)) { Log("cover", "", dest, "", "skipped: backup name taken"); continue; }
                        File.Move(v.ExistingCover, bak);
                        Log("replace", v.ExistingCover, bak, "", "ok");
                    }
                    if (File.Exists(dest)) { Log("cover", "", dest, "", "skipped: exists"); continue; }
                    File.WriteAllBytes(dest, best.Data);
                    Log("cover", "", dest, best.Description, "ok");
                }
                catch (Exception e) { Log("cover", "", dest, best.Description, "error: " + e.Message); }
            }
        }

        if (opt.Flatten)
        {
            progress("Moving remaining files to the top folder");
            // DVD/Blu-ray folders are moved up whole; nothing inside them is moved, deleted or flattened.
            // So are the folders of picture-only releases ("20110120 ENFD-5393 - names", no video inside).
            var discNow = FindDiscFolders(root);
            foreach (var d in new DirectoryInfo(root).EnumerateDirectories("*", SearchOption.AllDirectories))
                if (DoneName.IsMatch(d.Name) && !discNow.Any(x => d.FullName.StartsWith(x, StringComparison.OrdinalIgnoreCase))
                    && !d.EnumerateFiles("*", SearchOption.AllDirectories).Any(f => VideoExt.Contains(f.Extension.ToLowerInvariant())))
                    discNow.Add(d.FullName.TrimEnd('\\'));
            discNow = discNow.Where(t => !discNow.Any(o => t.StartsWith(o + "\\", StringComparison.OrdinalIgnoreCase))).ToList();
            for (int k = 0; k < discNow.Count; k++)
            {
                var d = discNow[k];
                if (Path.GetDirectoryName(d).TrimEnd('\\').Equals(root, StringComparison.OrdinalIgnoreCase)) continue;
                var dest = Path.Combine(root, Path.GetFileName(d));
                if (Directory.Exists(dest) || File.Exists(dest)) { Log("movedir", d, dest, "", "skipped: name already used in top folder"); continue; }
                try { Directory.Move(d, dest); Log("movedir", d, dest, "", "ok"); discNow[k] = dest; }
                catch (Exception e) { Log("movedir", d, dest, "", "error: " + e.Message); }
            }
            bool InDiscNow(string p) => discNow.Any(d => p.TrimEnd('\\').Equals(d, StringComparison.OrdinalIgnoreCase) || p.StartsWith(d + "\\", StringComparison.OrdinalIgnoreCase));
            foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", SearchOption.AllDirectories)
                         .Where(f => f.DirectoryName.TrimEnd('\\') != root && !f.DirectoryName.EndsWith("_replaced-covers") && !InDiscNow(f.DirectoryName)).ToList())
            {
                // Windows' thumbnail cache and internet shortcuts are deleted instead of moved, so their folder can go
                if (FolderJunk(f) is string what)
                {
                    if (hadFiles.Contains(f.DirectoryName.TrimEnd('\\')) && DeleteThumbs(f)) Log("delete", f.FullName, "", what, "ok");
                    continue;
                }
                var dest = Path.Combine(root, f.Name);
                if (File.Exists(dest)) { Log("move", f.FullName, dest, "", "skipped: name already used in top folder"); continue; }
                try { File.Move(f.FullName, dest); Log("move", f.FullName, dest, "", "ok"); }
                catch (Exception e) { Log("move", f.FullName, dest, "", "error: " + e.Message); }
            }
            foreach (var d in new DirectoryInfo(root).EnumerateDirectories("*", SearchOption.AllDirectories).OrderByDescending(d => d.FullName.Length).ToList())
            {
                if (d.Name == "_replaced-covers") continue;
                if (InDiscNow(d.FullName)) continue;   // e.g. an empty AUDIO_TS belongs to the DVD and must stay
                if (!hadFiles.Contains(d.FullName.TrimEnd('\\'))) continue;   // was already empty before this run: not ours to remove
                try
                {
                    // a folder holding nothing but Thumbs.db / internet shortcuts counts as empty
                    foreach (var t in d.EnumerateFiles().ToList())
                        if (FolderJunk(t) is string what && DeleteThumbs(t)) Log("delete", t.FullName, "", what, "ok");
                    // folders with a desktop.ini are often marked read-only/system, which blocks removing them
                    if (!d.EnumerateFileSystemInfos().Any()) { d.Attributes = FileAttributes.Directory; d.Delete(); Log("rmdir", d.FullName, "", "", "ok"); }
                }
                catch { }
            }
        }

        var logFile = Path.Combine(root, $"_renamer-log-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
        var sb = new StringBuilder(Csv.Line("Action", "From", "To", "Source", "Result"));
        foreach (var l in log) sb.Append(Csv.Line(l));
        File.WriteAllText(logFile, sb.ToString(), new UTF8Encoding(true));

        var cat = Path.Combine(root, "_catalog.csv");
        var newRows = rows.Where(x => x.Type == "video" && x.DonePath != null && !x.AlreadyNamed).ToList();
        if (newRows.Count > 0)
        {
            var c = new StringBuilder();
            if (!File.Exists(cat)) c.Append(Csv.Line("File", "Code", "Date", "English", "Japanese", "Resolution", "Genre", "Sources"));
            foreach (var r in newRows) c.Append(Csv.Line(Path.GetFileName(r.DonePath), r.Code, r.Date, r.English, r.Japanese, r.Res, r.Genre, r.Sources));
            File.AppendAllText(cat, c.ToString(), new UTF8Encoding(!File.Exists(cat)));
        }
        int ok = log.Count(l => l[4] == "ok"), bad = log.Count - ok;
        return $"Done: {ok} changes, {bad} skipped or failed. Log: {logFile}";
    }

    /// <summary>
    /// Files that may be deleted so a folder can be removed: Windows' Thumbs.db and desktop.ini, and internet shortcuts (.url, .website).
    /// Returns a description for the log (for shortcuts, the web address they pointed to), or null for anything else.
    /// </summary>
    static string FolderJunk(FileInfo f)
    {
        if (f.Name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)) return "Thumbs.db (thumbnail cache)";
        if (f.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) return "desktop.ini (folder view settings)";
        var ext = f.Extension.ToLowerInvariant();
        if (ext != ".url" && ext != ".website") return null;
        string url = "";
        try
        {
            if (f.Length < 64 * 1024)
                url = File.ReadLines(f.FullName).Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))?.Substring(4) ?? "";
        }
        catch { }
        return "internet shortcut" + (url != "" ? " to " + url : "");
    }

    // Thumbs.db is usually hidden/system and sometimes read-only; clear those flags before deleting
    static bool DeleteThumbs(FileInfo f)
    {
        try { f.Attributes = FileAttributes.Normal; f.Delete(); return true; } catch { return false; }
    }

    public static string Undo(string logFile)
    {
        var lines = File.ReadAllLines(logFile, Encoding.UTF8).Skip(1).Select(Csv.Split).Where(f => f.Count >= 5).Reverse().ToList();
        int n = 0, fail = 0;
        foreach (var f in lines)
        {
            string a = f[0], from = f[1], to = f[2], res = f[4];
            if (res != "ok") continue;
            try
            {
                switch (a)
                {
                    case "rename": case "move": case "replace":
                        Directory.CreateDirectory(Path.GetDirectoryName(from));
                        if (File.Exists(from)) throw new IOException("original name is taken");
                        File.Move(to, from); n++; break;
                    case "renamedir": case "movedir":
                        Directory.CreateDirectory(Path.GetDirectoryName(from));
                        if (Directory.Exists(from)) throw new IOException("original folder name is taken");
                        Directory.Move(to, from); n++; break;
                    case "cover": File.Delete(to); n++; break;
                    case "rmdir": Directory.CreateDirectory(from); break;
                    case "mkdir":   // a folder made for a picture-only release: removed again once it's empty
                        if (Directory.Exists(to) && !Directory.EnumerateFileSystemEntries(to).Any()) { Directory.Delete(to); n++; }
                        break;
                }
            }
            catch { fail++; }
        }
        return $"Undo finished: {n} reverted, {fail} could not be reverted.";
    }
}

public static class Csv
{
    public static string Line(params string[] f) => string.Join(",", f.Select(x => "\"" + (x ?? "").Replace("\"", "\"\"") + "\"")) + "\r\n";

    public static List<string> Split(string line)
    {
        var res = new List<string>(); var sb = new StringBuilder(); bool q = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (q) { if (c == '"') { if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; } else q = false; } else sb.Append(c); }
            else if (c == '"') q = true;
            else if (c == ',') { res.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        res.Add(sb.ToString());
        return res;
    }
}
