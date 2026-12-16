// Native Windows OCR regression samples. No desktop, clipboard, language installation or network dependencies.
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Greenshot.Base.Core;
using Greenshot.Base.Interfaces.Ocr;
using Greenshot.Plugin.Win10;

internal static class WindowsOcrSmoke
{
    const string Mixed = "截图工具 LumeShot 1.3.4\n保存于 2026-12-16 09:30";
    const string Han = "清晨六点，山谷里还有薄雾。\n沿着湖岸向西，能看见第一束光。";
    const string English = "Project settings: local only.\nFile name: Capture_2026.png";
    const string Amount = "订单号 AB-84021635\n合计 1,284.50 元";
    const string Table = "名称\t数量\t合计\n月卡\t12\t1,280.00\n积分\t365\t92.40";
    const string Missing = "时间\t编号\t状态\n09:45\tLK-05\t已通过\n10:30\t\t待审核\n11:22\tF3\t已取消";
    const string Digits = "0123456789 34798251\n89.50%  1,299.00";
    static readonly string[] Samples = { Han, Mixed, English, Amount, Table, Digits };

    static Bitmap Card(string sample, int size, int style, bool ruled = false)
    {
        var rows = sample.Split('\n');
        int w = (sample.Contains('\t') ? 26 : 21) * size + 24;
        var image = new Bitmap(w, (rows.Length * 2 + 1) * size, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(image))
        using (var font = new Font("Microsoft YaHei UI", size, GraphicsUnit.Pixel))
        using (var brush = new SolidBrush(style == 1 ? Color.WhiteSmoke : style == 2 ? Color.FromArgb(94, 103, 129) : Color.FromArgb(19, 20, 24)))
        {
            g.Clear(style == 1 ? Color.FromArgb(27, 28, 32) : style == 2 ? Color.FromArgb(192, 211, 236) : Color.White);
            if (ruled)
            using (var border = new Pen(style == 1 ? Color.FromArgb(76, 76, 80) : Color.FromArgb(191, 195, 200), 1))
            {
                int top = size / 3;
                for (int i = 0; i <= rows.Length; ++i)
                    g.DrawLine(border, 0, i * size * 2 + top, w, i * size * 2 + top);
                foreach (int x in new[] { 3, 8 * size + 3, 16 * size + 3, w - 5 })
                    g.DrawLine(border, x, top, x, top + rows.Length * 2 * size);
            }
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            for (int i = 0; i < rows.Length; ++i)
            {
                string[] cells = rows[i].Split('\t');
                for (int j = 0; j < cells.Length; ++j)
                    g.DrawString(cells[j], font, brush, 9 + j * 8 * size, (i * 2 + 0.6f) * size);
            }
        }
        return image;
    }

    static string Normalize(string text)
    {
        return new string(text.Normalize(NormalizationForm.FormKC).Where(c => !char.IsWhiteSpace(c)).ToArray());
    }

    // Normalized CER deliberately ignores all whitespace. Check the unnormalized
    // exports separately, with CRLF preserved between rows and actual tabs between cells.
    static bool SameGrid(string truth, string found)
    {
        string[] expected = truth.Split('\n');
        string[] actual = found.Split(new[] { "\r\n" }, StringSplitOptions.None);
        if (expected.Length != actual.Length) return false;
        for (int i = 0; i < expected.Length; i++)
        {
            var cells = actual[i].Split('\t');
            if (!cells.Select(string.IsNullOrWhiteSpace).SequenceEqual(
                expected[i].Split('\t').Select(string.IsNullOrWhiteSpace))) return false;
        }
        return true;
    }

    static int Distance(string truth, string found)
    {
        int[] d = Enumerable.Range(0, found.Length + 1).ToArray();
        for (int i = 0; i < truth.Length; i++)
        {
            int ahead = d[0];
            d[0]++;
            for (int j = 0; j < found.Length; j++)
            {
                int above = d[j + 1];
                d[j + 1] = Math.Min(Math.Min(above, d[j]) + 1, ahead + (truth[i] == found[j] ? 0 : 1));
                ahead = above;
            }
        }
        return d[found.Length];
    }

    static Bitmap Variant(Bitmap original, int variant)
    {
        int factor = variant == 3 ? 2 : variant;
        var image = new Bitmap(original.Width * factor, original.Height * factor, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(image))
        using (var a = new ImageAttributes())
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            a.SetWrapMode(WrapMode.TileFlipXY);
            if (variant == 3)
            {
                var matrix = new ColorMatrix();
                matrix.Matrix00 = matrix.Matrix11 = matrix.Matrix22 = 1.8f;
                matrix.Matrix40 = matrix.Matrix41 = matrix.Matrix42 = -0.4f;
                a.SetColorMatrix(matrix);
            }
            g.DrawImage(original, new Rectangle(0, 0, image.Width, image.Height), 0, 0, original.Width, original.Height, GraphicsUnit.Pixel, a);
        }
        return image;
    }

    static void RuledTables(Win10OcrProvider engine, bool verbose)
    {
        int count = 0, intact = 0, errors = 0, chars = 0;
        foreach (int size in new[] { 12, 15, 18, 22 })
        for (int style = 0; style < 3; ++style)
        foreach (string sample in new[] { Table, Missing })
        using (var image = Card(sample, size, style, true))
        {
            var before = image.GetPixel(3, size);
            var lines = Task.Run(() => engine.DoOcrAsync(image)).GetAwaiter().GetResult();
            if (image.GetPixel(3, size) != before) throw new Exception("Input image was modified.");
            string found = OcrLines.JoinLines(lines);
            count++;
            if (SameGrid(sample, found)) intact++;
            errors += Distance(Normalize(sample), Normalize(found));
            chars += Normalize(sample).Length;
            if (verbose)
                Console.WriteLine("ruled px={0} style={1} sample={2} {3}", size, style, sample == Table ? 0 : 1,
                    found.Replace("\r", "").Replace("\n", "|").Replace("\t", "↹"));
        }
        Console.WriteLine("Ruled tables with matching rows and empty cells {0}/{1}, normalized CER {2}/{3} = {4:P2}",
            intact, count, errors, chars, errors / (double)chars);
    }

    static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        IniConfigHelper.EnsureInitialized();
        IniConfigHelper.EnsureSection<Greenshot.Configuration.IWin10Configuration>(() => new Greenshot.Configuration.Win10ConfigurationImpl());
        var engine = new Win10OcrProvider();
        var installed = engine.GetAvailableLanguages();
        Console.WriteLine("Windows OCR: {0}", string.Join(", ", installed.Select(l => l.LanguageTag)));
        if (installed.Count == 0) return 2;
        using (var warmup = Card(Mixed, 18, 0))
            Task.Run(() => engine.DoOcrAsync(warmup)).GetAwaiter().GetResult();
        foreach (int v in args.Contains("variants") ? new int[] { 1, 2, 3 } : new int[] { 1 })
        {
            int chars = 0, totalErrors = 0, count = 0;
            int tables = 0, intact = 0, paragraphs = 0;
            long ms = 0;
            foreach (int size in new int[] { 11, 14, 21, 30 })
            {
                int errors = 0, n = 0;
                for (int style = 0; style < 3; ++style)
                foreach (string text in Samples)
                using (var raw = Card(text, size, style))
                using (var variant = v == 1 ? null : Variant(raw, v))
                {
                    var image = variant ?? raw;
                    var timer = Stopwatch.StartNew();
                    var lines = Task.Run(() => engine.DoOcrAsync(image)).GetAwaiter().GetResult();
                    timer.Stop();
                    string found = OcrLines.JoinLines(lines);
                    if (text == Table)
                    {
                        tables++;
                        if (SameGrid(text, found)) intact++;
                    }
                    else if (SameGrid(text, found)) paragraphs++;
                    string truth = Normalize(text);
                    int diff = Distance(truth, Normalize(found));
                    n += truth.Length;
                    errors += diff;
                    count++;
                    ms += timer.ElapsedMilliseconds;
                    if (args.Contains("verbose"))
                        Console.WriteLine("variant={0} px={1} style={2} sample={3} errors={4} ms={5} {6}", v, size,
                            style, Array.IndexOf(Samples, text), diff, timer.ElapsedMilliseconds, found.Replace("\r", "").Replace("\n", "|").Replace("\t","↹"));
                }
                totalErrors += errors; chars += n;
                Console.WriteLine("variant={0} px={1} normalized CER {2}/{3} = {4:P2}", v, size, errors, n, errors / (double)n);
            }
            Console.WriteLine("Table grid with all nonempty cells {0}/{1}, non-table rows without stray tabs {2}/{3}", intact, tables, paragraphs, count - tables);
            Console.WriteLine("{0} images, normalized CER {1}/{2} = {3:P2}, mean {4:F1} ms", count, totalErrors, chars, totalErrors / (double)chars, ms / (double)count);
        }
        RuledTables(engine, args.Contains("verbose"));
        return 0;
    }
}
