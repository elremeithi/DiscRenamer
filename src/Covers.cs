using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace DiscRenamer;

public class CoverResult
{
    public byte[] Data;
    public string Ext = ".jpg";
    public int Width, Height;
    public string Description = "";
    public long Area => (long)Width * Height;
}

/// <summary>Finds the largest cover, preferring a landscape full jacket (back + front side by side).</summary>
public static class Covers
{
    static readonly Dictionary<string, CoverResult> Cache = new();

    static Size? Measure(byte[] b)
    {
        try { using var ms = new MemoryStream(b); using var im = Image.FromStream(ms, false, false); return im.Size; }
        catch { return null; }
    }

    static (byte[] data, Size size, string url) FirstGood(IEnumerable<string> urls, int minWidth = 200)
    {
        foreach (var u in urls)
        {
            var b = Web.GetBytes(u);
            if (b == null) continue;
            var s = Measure(b);
            if (s != null && s.Value.Width >= minWidth) return (b, s.Value, u);
        }
        return (null, Size.Empty, null);
    }

    public static CoverResult Find(string code, ReleaseInfo info)
    {
        lock (Cache) if (Cache.TryGetValue(code, out var cached)) return cached;
        CoverResult stitched = null, wide = null, single = null;

        // 1. front + back from retailers, stitched into one landscape image
        foreach (var p in info.Pairs)
        {
            var f = FirstGood(p.Front);
            if (f.data == null) continue;
            var single1 = new CoverResult { Data = f.data, Width = f.size.Width, Height = f.size.Height, Description = $"front only {f.size.Width}x{f.size.Height} ({p.From})" };
            if (single == null || single1.Area > single.Area) single = single1;
            var bk = FirstGood(p.Back);
            if (bk.data == null) continue;
            var s = Stitch(bk.data, f.data, p.From);
            if (s != null && (stitched == null || s.Area > stitched.Area)) stitched = s;
            if (stitched != null && stitched.Height >= 1000) break;   // big enough, skip the other retailers
        }

        // 2. ready-made full jacket from DMM (back + spine + front)
        foreach (var w in info.Wide)
        {
            var b = Web.GetBytes(w.Url);
            if (b == null) continue;
            var s = Measure(b);
            if (s == null || s.Value.Width <= s.Value.Height) continue;
            wide = new CoverResult { Data = b, Width = s.Value.Width, Height = s.Value.Height, Description = $"full jacket {s.Value.Width}x{s.Value.Height} ({w.From})" };
            break;
        }

        // 3. single front images from the label's own server
        foreach (var sg in info.Single)
        {
            var b = Web.GetBytes(sg.Url);
            if (b == null) continue;
            var s = Measure(b);
            if (s == null) continue;
            var what = s.Value.Width >= s.Value.Height * 1.25 ? "full jacket" : "front only";   // i-one's "jacket.jpg" is the whole jacket
            var c = new CoverResult { Data = b, Width = s.Value.Width, Height = s.Value.Height, Description = $"{what} {s.Value.Width}x{s.Value.Height} ({sg.From})" };
            if (single == null || c.Area > single.Area) single = c;
        }

        CoverResult best;
        if (stitched != null && (wide == null || stitched.Width >= wide.Width)) best = stitched;
        else if (wide != null) best = wide;
        else best = single;
        lock (Cache) Cache[code] = best;
        return best;
    }

    /// <summary>Back on the left, front on the right, both scaled to the front's height.</summary>
    static CoverResult Stitch(byte[] back, byte[] front, string from)
    {
        try
        {
            using var fs = new MemoryStream(front); using var f = Image.FromStream(fs);
            using var bs = new MemoryStream(back); using var b = Image.FromStream(bs);
            int h = f.Height;
            int bw = (int)Math.Round(b.Width * (double)h / b.Height);
            // a "back" that is wildly different in shape is probably not a back cover
            if (bw < f.Width * 0.6 || bw > f.Width * 1.6) return null;
            using var bmp = new Bitmap(bw + f.Width, h);
            using (var g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.White);
                g.DrawImage(b, new Rectangle(0, 0, bw, h));
                g.DrawImage(f, new Rectangle(bw, 0, f.Width, h));
            }
            var data = ToJpeg(bmp, 92);
            return new CoverResult { Data = data, Width = bmp.Width, Height = bmp.Height, Description = $"back+front stitched {bmp.Width}x{bmp.Height} ({from})" };
        }
        catch { return null; }
    }

    public static byte[] ToJpeg(Image img, long quality)
    {
        var enc = ImageCodecInfo.GetImageEncoders().First(e => e.FormatID == ImageFormat.Jpeg.Guid);
        using var p = new EncoderParameters(1);
        p.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
        using var ms = new MemoryStream();
        img.Save(ms, enc, p);
        return ms.ToArray();
    }

    public static Size? MeasureFile(string path)
    {
        try { using var im = Image.FromFile(path); return im.Size; } catch { return null; }
    }

    // ---------------------------------------------------------------- what kind of picture is it?

    /// <summary>Picture kinds in the order they're numbered: the DVD cover always comes first.</summary>
    public enum Kind { Jacket = 0, Front = 1, Back = 2, Other = 3, Screenshots = 4 }

    static readonly Dictionary<string, Kind> KindCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Sorts a release's pictures: the full jacket (back + front side by side) or the front cover first, then the
    /// back, then anything else, and screenshot sheets / trickplay contact sheets last. Decided from the file name
    /// when it says so, otherwise from the picture: a contact sheet is a grid of frames split by plain lines that
    /// run the whole width and the whole height; a cover isn't.
    /// </summary>
    public static Kind KindOf(string path)
    {
        // keyed by size and date too: after names are swapped, the same path holds a different picture
        string key = path;
        try { var fi = new FileInfo(path); key = $"{path}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}"; } catch { }
        lock (KindCache) if (KindCache.TryGetValue(key, out var k)) return k;
        var kind = Classify(path);
        lock (KindCache) KindCache[key] = kind;
        return kind;
    }

    static Kind Classify(string path)
    {
        var n = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        // words in the name win: "…screenshots", "…thumbs", "…back", DMM's "…pl" (full jacket) / "…ps" (front)
        if (System.Text.RegularExpressions.Regex.IsMatch(n, @"screen|thumb|trickplay|capture|contact|sheet|snapshot|(^|[^a-z])caps?([^a-z]|$)")) return Kind.Screenshots;
        if (System.Text.RegularExpressions.Regex.IsMatch(n, @"(^|[^a-z])(back|rear|ura)([^a-z]|$)|裏|\d[-_ ]?(b|bk)$")) return Kind.Back;
        if (System.Text.RegularExpressions.Regex.IsMatch(n, @"\d[-_ ]?(f|fr)$")) return Kind.Front;
        if (System.Text.RegularExpressions.Regex.IsMatch(n, @"\dpl$|jacket|(^|[^a-z])full([^a-z]|$)")) return Kind.Jacket;
        if (System.Text.RegularExpressions.Regex.IsMatch(n, @"\dps$|(^|[^a-z])(front|cover|omote)([^a-z]|$)|表")) return Kind.Front;
        try
        {
            using var src = Image.FromStream(new MemoryStream(File.ReadAllBytes(path)));
            if (IsContactSheet(src)) return Kind.Screenshots;
            double ratio = (double)src.Width / src.Height;
            if (ratio >= 1.25) return Kind.Jacket;      // a DVD jacket opened flat is about 1.4-1.5 : 1
            if (ratio <= 0.85) return Kind.Front;       // a front cover is portrait, about 0.7 : 1
            return Kind.Other;
        }
        catch { return Kind.Other; }
    }

    /// <summary>
    /// A grid of video frames: at least two plain lines across the whole width and two down the whole height,
    /// away from the edges. Covers have photos and text running across, so they don't have both.
    /// </summary>
    static bool IsContactSheet(Image src)
    {
        int w = Math.Min(800, src.Width), h = Math.Max(1, (int)((long)src.Height * w / src.Width));
        using var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bmp)) { g.InterpolationMode = InterpolationMode.NearestNeighbor; g.DrawImage(src, 0, 0, w, h); }
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        var px = new byte[data.Stride * h];
        System.Runtime.InteropServices.Marshal.Copy(data.Scan0, px, 0, px.Length);
        bmp.UnlockBits(data);
        var lum = new float[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * data.Stride + x * 3;
                lum[y * w + x] = 0.114f * px[i] + 0.587f * px[i + 1] + 0.299f * px[i + 2];
            }
        // a line is "plain" when its brightness barely changes along its whole length
        bool Flat(int count, Func<int, float> at)
        {
            double s = 0, s2 = 0;
            for (int k = 0; k < count; k++) { var v = at(k); s += v; s2 += v * v; }
            var mean = s / count;
            return s2 / count - mean * mean < 36;    // standard deviation under 6 brightness levels
        }
        var rows = Enumerable.Range(0, h).Select(y => Flat(w, x => lum[y * w + x])).ToArray();
        var cols = Enumerable.Range(0, w).Select(x => Flat(h, y => lum[y * w + x])).ToArray();
        // count separate runs of plain lines that don't touch the picture's edge (borders don't count)
        static int InnerRuns(bool[] a)
        {
            int runs = 0;
            for (int i = 0; i < a.Length; i++)
            {
                if (!a[i] || (i > 0 && a[i - 1])) continue;
                int j = i; while (j + 1 < a.Length && a[j + 1]) j++;
                if (i > 0 && j < a.Length - 1) runs++;
            }
            return runs;
        }
        return InnerRuns(rows) >= 2 && InnerRuns(cols) >= 2;
    }
}
