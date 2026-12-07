using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kadr
{
    /// <summary>Une info sensible trouvée dans l'image.</summary>
    public sealed class SensitiveHit
    {
        public Rect Rect;
        public string Kind;
        public string Text;
    }

    /// <summary>
    /// Floutage automatique : l'OCR local lit l'image, puis des règles repèrent les e-mails, clés d'API et jetons,
    /// numéros de carte (clé de Luhn), IBAN et, si demandé, numéros de téléphone. Rien ne quitte le PC.
    /// </summary>
    public static class Redactor
    {
        const RegexOptions Opt = RegexOptions.CultureInvariant | RegexOptions.Compiled;

        static readonly Regex Email = new Regex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9\-]+(?:\.[A-Za-z0-9\-]+)*\.[A-Za-z]{2,}", Opt);
        static readonly Regex Card = new Regex(@"(?<![\d])(?:\d[ \-]?){12,18}\d(?![\d])", Opt);
        static readonly Regex Iban = new Regex(@"\b[A-Z]{2}\d{2}(?: ?[A-Z0-9]{4}){2,7}(?: ?[A-Z0-9]{1,3})?\b", Opt);
        static readonly Regex PhoneFr = new Regex(@"(?<![\d+])(?:\+33 ?|0)[1-9](?:[ .\-]?\d{2}){4}(?!\d)", Opt);
        static readonly Regex PhoneIntl = new Regex(@"\+\d{1,3}(?:[ .\-]?\d{2,4}){3,5}(?!\d)", Opt);
        static readonly Regex[] Keys =
        {
            new Regex(@"\b(?:sk|pk|rk)_(?:live|test)_[A-Za-z0-9]{8,}", Opt),
            new Regex(@"\bsk-[A-Za-z0-9_\-]{16,}", Opt),
            new Regex(@"\bgh[pousr]_[A-Za-z0-9]{20,}", Opt),
            new Regex(@"\bgithub_pat_[A-Za-z0-9_]{20,}", Opt),
            new Regex(@"\bxox[abprs]-[A-Za-z0-9\-]{10,}", Opt),
            new Regex(@"\bAKIA[0-9A-Z]{16}\b", Opt),
            new Regex(@"\bAIza[0-9A-Za-z_\-]{30,}", Opt),
            new Regex(@"\beyJ[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]{8,}", Opt),
            // préfixe_live_xxx : l'OCR lit souvent les « _ » comme des espaces
            new Regex(@"\b[A-Za-z]{2,10}[_ ](?:live|test|prod|secret|key|token|api)[_ ][A-Za-z0-9]{6,}", Opt),
            // long jeton mélangeant lettres et chiffres
            new Regex(@"\b(?=[A-Za-z0-9_\-]*\d)(?=[A-Za-z0-9_\-]*[A-Za-z])[A-Za-z0-9_\-]{20,}\b", Opt),
        };
        /// <summary>« Mot de passe : xxx », « token = xxx » : seule la valeur est masquée.</summary>
        static readonly Regex Labeled = new Regex(@"(?i)\b(?:mot de passe|mdp|password|passwd|pwd|passcode|secret|token|api[ _\-]?key)\s*[:=]\s*(?<v>\S{3,})", Opt);

        /// <summary>
        /// Lit l'image avec l'OCR de Windows, puis relit mot par mot les lignes de texte qu'il a sautées :
        /// Windows tait volontairement toute ligne qui contient un vrai numéro de carte bancaire,
        /// alors que l'image, elle, le montre. Lus par petits groupes de mots, ces numéros réapparaissent.
        /// </summary>
        public static async Task<List<SensitiveHit>> DetectAsync(BitmapSource img, AppSettings s)
        {
            var hits = new List<SensitiveHit>();
            void Merge(IEnumerable<SensitiveHit> found)
            {
                foreach (var h in found)
                {
                    var overlap = hits.FirstOrDefault(x => x.Rect.IntersectsWith(h.Rect));
                    if (overlap == null) hits.Add(h);
                    else overlap.Rect = Rect.Union(overlap.Rect, h.Rect);
                }
            }

            var full = await Ocr.RecognizeLinesAsync(img);
            if (full == null) return hits; // pas de langue OCR installée
            Merge(Detect(full, s));
            var known = full.SelectMany(l => l.Words).Select(w => w.Rect).ToList();
            foreach (var line in await ReadSkippedLinesAsync(img, known))
                Merge(Detect(new[] { line }, s));
            return hits;
        }

        /// <summary>
        /// Repère les lignes de texte de l'image (profil des pixels d'encre, ligne par ligne) que l'OCR n'a pas
        /// rendues, et les relit par groupes de trois mots au plus : aucun groupe ne contient alors un numéro complet.
        /// </summary>
        /// <summary>Pour l'autotest : trace de la relecture des lignes sautées.</summary>
        internal static List<string> Trace;

        static async Task<List<OcrLine>> ReadSkippedLinesAsync(BitmapSource img, List<Rect> known)
        {
            var result = new List<OcrLine>();
            int w = img.PixelWidth, h = img.PixelHeight;
            var bgra = new FormatConvertedBitmap(img, PixelFormats.Bgra32, null, 0);
            var px = new byte[w * h * 4];
            bgra.CopyPixels(px, w * 4, 0);

            // Encre : pixel nettement différent de la couleur la plus fréquente de sa ligne
            var ink = new bool[w * h];
            var rowInk = new int[h];
            var counts = new Dictionary<int, int>();
            for (int y = 0; y < h; y++)
            {
                counts.Clear();
                for (int x = 0; x < w; x += 2)
                {
                    int i = (y * w + x) * 4, c = px[i] | px[i + 1] << 8 | px[i + 2] << 16;
                    counts[c] = counts.TryGetValue(c, out int n) ? n + 1 : 1;
                }
                int bg = counts.Aggregate((a, b) => a.Value >= b.Value ? a : b).Key;
                int bb = bg & 255, bgG = bg >> 8 & 255, br = bg >> 16 & 255;
                for (int x = 0; x < w; x++)
                {
                    int i = (y * w + x) * 4;
                    if (Math.Abs(px[i] - bb) + Math.Abs(px[i + 1] - bgG) + Math.Abs(px[i + 2] - br) > 90) { ink[y * w + x] = true; rowInk[y]++; }
                }
            }

            // Bandes de texte : lignes consécutives avec un peu d'encre (pas un filet plein)
            var bands = new List<(int Y0, int Y1)>();
            int start = -1;
            for (int y = 0; y <= h; y++)
            {
                bool on = y < h && rowInk[y] >= 2 && rowInk[y] < w * 0.6;
                if (on && start < 0) start = y;
                if (!on && start >= 0) { if (y - start >= 7 && y - start <= 64) bands.Add((start, y - 1)); start = -1; }
            }

            int processed = 0;
            foreach (var (y0, y1) in bands)
            {
                if (processed >= 15) break;
                int bh = y1 - y0 + 1;
                var colInk = new int[w];
                for (int y = y0; y <= y1; y++) for (int x = 0; x < w; x++) if (ink[y * w + x]) colInk[x]++;
                var covered = new bool[w];
                foreach (var r in known)
                {
                    double overlap = Math.Min(r.Bottom, y1 + 1) - Math.Max(r.Top, y0);
                    if (overlap < bh * 0.4) continue;
                    for (int x = Math.Max(0, (int)r.Left - 2); x < Math.Min(w, (int)r.Right + 2); x++) covered[x] = true;
                }
                int inkCols = 0, uncovered = 0;
                for (int x = 0; x < w; x++) if (colInk[x] > 0) { inkCols++; if (!covered[x]) uncovered++; }
                if (inkCols < 30 || uncovered < inkCols * 0.5) continue;

                // Morceaux d'encre de la ligne qui n'ont pas été lus
                var segments = new List<(int X0, int X1)>();
                int ws = -1, last = -1;
                for (int x = 0; x < w; x++)
                {
                    if (colInk[x] == 0 || covered[x]) continue;
                    if (ws < 0) ws = x;
                    else if (x - last > bh * 2) { segments.Add((ws, last)); ws = x; }
                    last = x;
                }
                if (ws >= 0) segments.Add((ws, last));
                Trace?.Add($"ligne sautée y={y0}..{y1} : " + string.Join(" ", segments.Select(sg => $"[{sg.X0}-{sg.X1}]")));
                processed++;

                // Lu en entier si possible ; sinon coupé en deux au plus grand espace du milieu, et ainsi de suite.
                // Un numéro de carte finit toujours coupé en morceaux que l'OCR accepte de lire.
                var line = new OcrLine();
                foreach (var (sx0, sx1) in segments)
                    line.Words.AddRange(await ReadSegmentAsync(img, colInk, sx0, sx1, y0, y1, 0));
                Trace?.Add("  lu : " + line.Text);
                if (line.Words.Count > 0) result.Add(line);
            }
            return result;
        }

        static async Task<List<OcrWord>> ReadSegmentAsync(BitmapSource img, int[] colInk, int x0, int x1, int y0, int y1, int depth)
        {
            var read = await ReadPieceAsync(img, x0, x1, y0, y1);
            int bh = y1 - y0 + 1;
            if (read.Count > 0 || depth >= 4 || x1 - x0 < bh * 2) return read;
            // Coupe au plus large espace vide du tiers central (entre deux mots, le plus souvent)
            int third = (x1 - x0) / 3, bestStart = -1, bestLen = 0;
            for (int x = x0 + third; x <= x1 - third; x++)
            {
                if (colInk[x] != 0) continue;
                int s = x;
                while (x <= x1 - third && colInk[x] == 0) x++;
                if (x - s > bestLen) { bestLen = x - s; bestStart = s; }
            }
            int cutL, cutR;
            if (bestStart < 0) { cutL = cutR = (x0 + x1) / 2; }
            else { cutL = bestStart - 1; cutR = bestStart + bestLen; }
            var words = await ReadSegmentAsync(img, colInk, x0, cutL, y0, y1, depth + 1);
            words.AddRange(await ReadSegmentAsync(img, colInk, cutR, x1, y0, y1, depth + 1));
            return words;
        }

        static async Task<List<OcrWord>> ReadPieceAsync(BitmapSource img, int x0, int x1, int y0, int y1)
        {
            int pad = Math.Max(3, (y1 - y0) / 3);
            int left = Math.Max(0, x0 - pad), top = Math.Max(0, y0 - pad);
            int right = Math.Min(img.PixelWidth - 1, x1 + pad), bottom = Math.Min(img.PixelHeight - 1, y1 + pad);
            var crop = new CroppedBitmap(img, new Int32Rect(left, top, right - left + 1, bottom - top + 1));
            crop.Freeze();
            var lines = await Ocr.RecognizeLinesAsync(crop, 2);
            var words = new List<OcrWord>();
            if (lines == null) return words;
            foreach (var l in lines)
                foreach (var wd in l.Words)
                    words.Add(new OcrWord { Text = wd.Text, Rect = new Rect(wd.Rect.X + left, wd.Rect.Y + top, wd.Rect.Width, wd.Rect.Height) });
            return words.OrderBy(x => x.Rect.X).ToList();
        }

        /// <summary>Cherche dans les lignes lues (sans OCR : testable).</summary>
        public static List<SensitiveHit> Detect(IEnumerable<OcrLine> lines, AppSettings s)
        {
            var hits = new List<SensitiveHit>();
            foreach (var line in lines)
            {
                // Texte de la ligne et position de chaque mot dedans
                var sb = new StringBuilder();
                var spans = new List<(int Start, int End, OcrWord Word)>();
                foreach (var w in line.Words)
                {
                    if (sb.Length > 0) sb.Append(' ');
                    spans.Add((sb.Length, sb.Length + w.Text.Length, w));
                    sb.Append(w.Text);
                }
                string text = sb.ToString();
                string digits = DigitView(line.Words);

                void Add(int start, int length, string kind)
                {
                    var words = spans.Where(sp => sp.Start < start + length && sp.End > start).Select(sp => sp.Word).ToList();
                    if (words.Count == 0) return;
                    var r = words[0].Rect;
                    foreach (var w in words.Skip(1)) r.Union(w.Rect);
                    double pad = Math.Max(2, r.Height * 0.18);
                    r.Inflate(pad, pad);
                    if (hits.Any(h => h.Rect.Contains(r))) return;
                    hits.RemoveAll(h => r.Contains(h.Rect));
                    hits.Add(new SensitiveHit { Rect = r, Kind = kind, Text = text.Substring(start, length) });
                }

                if (s.RedactEmails)
                    foreach (Match m in Email.Matches(text)) Add(m.Index, m.Length, "e-mail");
                if (s.RedactKeys)
                {
                    foreach (var rx in Keys)
                        foreach (Match m in rx.Matches(text)) Add(m.Index, m.Length, "clé");
                    foreach (Match m in Labeled.Matches(text)) Add(m.Groups["v"].Index, m.Groups["v"].Length, "secret");
                }
                if (s.RedactCards)
                    foreach (Match m in Card.Matches(digits))
                        if (Luhn(Digits(m.Value))) Add(m.Index, m.Length, "carte");
                if (s.RedactIban)
                    foreach (Match m in Iban.Matches(digits))
                    {
                        string compact = m.Value.Replace(" ", "");
                        if (compact.Length >= 15 && (IbanValid(compact) || text.IndexOf("IBAN", StringComparison.OrdinalIgnoreCase) >= 0))
                            Add(m.Index, m.Length, "IBAN");
                    }
                if (s.RedactPhones)
                {
                    foreach (Match m in PhoneFr.Matches(digits)) Add(m.Index, m.Length, "téléphone");
                    foreach (Match m in PhoneIntl.Matches(digits)) Add(m.Index, m.Length, "téléphone");
                }
            }
            return hits;
        }

        static string Digits(string s) => new string(s.Where(char.IsDigit).ToArray());

        /// <summary>
        /// Texte de la ligne où les confusions classiques de l'OCR sont corrigées dans les groupes de chiffres
        /// (« Ill » → « 111 », « O » → « 0 »), caractère pour caractère : les positions restent les mêmes.
        /// </summary>
        static string DigitView(List<OcrWord> words)
        {
            static bool DigitLike(string w) => w.Length > 0 && w.All(c => char.IsDigit(c) || "IlO|o".IndexOf(c) >= 0);
            static bool HasDigit(string w) => w.Any(char.IsDigit);
            var parts = new List<string>();
            for (int i = 0; i < words.Count; i++)
            {
                string w = words[i].Text;
                bool near = (i > 0 && HasDigit(words[i - 1].Text)) || (i + 1 < words.Count && HasDigit(words[i + 1].Text));
                if (DigitLike(w) && (HasDigit(w) || near))
                    w = new string(w.Select(c => c == 'I' || c == 'l' || c == '|' ? '1' : c == 'O' || c == 'o' ? '0' : c).ToArray());
                parts.Add(w);
            }
            return string.Join(" ", parts);
        }

        public static bool Luhn(string digits)
        {
            if (digits.Length < 13 || digits.Length > 19) return false;
            int sum = 0;
            bool dbl = false;
            for (int i = digits.Length - 1; i >= 0; i--)
            {
                int d = digits[i] - '0';
                if (dbl) { d *= 2; if (d > 9) d -= 9; }
                sum += d;
                dbl = !dbl;
            }
            return sum % 10 == 0;
        }

        public static bool IbanValid(string iban)
        {
            if (iban.Length < 15 || iban.Length > 34) return false;
            string moved = iban.Substring(4) + iban.Substring(0, 4);
            var sb = new StringBuilder();
            foreach (char c in moved)
            {
                if (char.IsDigit(c)) sb.Append(c);
                else if (c >= 'A' && c <= 'Z') sb.Append(c - 'A' + 10);
                else return false;
            }
            return BigInteger.Parse(sb.ToString()) % 97 == 1;
        }

        /// <summary>Pixellise ces zones de l'image (gros pavés : le texte devient illisible).</summary>
        public static BitmapSource Apply(BitmapSource img, IEnumerable<Rect> rects)
        {
            var list = rects.ToList();
            if (list.Count == 0) return img;
            var bounds = new Rect(0, 0, img.PixelWidth, img.PixelHeight);
            var dv = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.NearestNeighbor);
            using (var dc = dv.RenderOpen())
            {
                dc.DrawImage(img, bounds);
                foreach (var raw in list)
                {
                    var r = raw;
                    r.Intersect(bounds);
                    if (r.IsEmpty || r.Width < 2 || r.Height < 2) continue;
                    var ir = new Int32Rect((int)r.X, (int)r.Y, Math.Max(1, (int)r.Width), Math.Max(1, (int)r.Height));
                    var crop = new CroppedBitmap(img, ir);
                    double block = Math.Max(6, ir.Height / 2.2);
                    double f = Math.Max(1.0 / block, 1.0 / Math.Min(ir.Width, ir.Height));
                    var small = new TransformedBitmap(crop, new ScaleTransform(f, f));
                    dc.DrawImage(small, new Rect(ir.X, ir.Y, ir.Width, ir.Height));
                }
            }
            var rtb = new RenderTargetBitmap(img.PixelWidth, img.PixelHeight, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        public static async Task<(BitmapSource Image, List<SensitiveHit> Hits)> RedactAsync(BitmapSource img, AppSettings s)
        {
            var hits = await DetectAsync(img, s);
            return (hits.Count == 0 ? img : Apply(img, hits.Select(h => h.Rect)), hits);
        }

        public static string Describe(List<SensitiveHit> hits)
        {
            if (hits.Count == 0) return "Rien de sensible trouvé";
            var kinds = hits.GroupBy(h => h.Kind).Select(g => g.Count() > 1 ? $"{g.Count()} {Plural(g.Key)}" : $"1 {g.Key}");
            return $"{hits.Count} info{(hits.Count > 1 ? "s" : "")} masquée{(hits.Count > 1 ? "s" : "")} : {string.Join(", ", kinds)}";
        }

        static string Plural(string kind) => kind switch
        {
            "e-mail" => "e-mails",
            "clé" => "clés",
            "carte" => "cartes",
            "secret" => "secrets",
            "téléphone" => "téléphones",
            _ => kind
        };
    }
}
