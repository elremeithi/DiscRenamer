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
            var c = new CoverResult { Data = b, Width = s.Value.Width, Height = s.Value.Height, Description = $"front only {s.Value.Width}x{s.Value.Height} ({sg.From})" };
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
}
