using System;
using System.Collections.Generic;
using System.Globalization;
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
    /// Floutage automatique, 100 % local. L'OCR de Windows lit l'image, puis Kadr cherche :
    /// <list type="bullet">
    /// <item>des formats reconnaissables : e-mails, cartes (clé de Luhn), IBAN (clé 97), téléphones, n° de sécurité
    /// sociale (clé), adresses IP, clés d'API et jetons ;</item>
    /// <item>des repères : « @ », « + » suivi de chiffres, et des libellés (« Mot de passe : », « Tél. : »,
    /// « Identifiant », « IBAN »…) dont la valeur est masquée, même quand elle est dans la colonne d'à côté.</item>
    /// </list>
    /// Chaque zone est ensuite recalée sur les vrais pixels du texte, pour ne rien laisser dépasser.
    /// </summary>
    public static class Redactor
    {
        const RegexOptions Opt = RegexOptions.CultureInvariant | RegexOptions.Compiled;
        const RegexOptions OptI = Opt | RegexOptions.IgnoreCase;

        static readonly Regex Email = new Regex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9\-]+(?:\.[A-Za-z0-9\-]+)*\.[A-Za-z]{2,}", Opt);
        static readonly Regex Card = new Regex(@"(?<![\d])(?:\d[ \-]?){12,18}\d(?![\d])", Opt);
        static readonly Regex Iban = new Regex(@"\b[A-Z]{2}\d{2}(?: ?[A-Z0-9]{4}){2,7}(?: ?[A-Z0-9]{1,3})?\b", Opt);
        static readonly Regex PhoneFr = new Regex(@"(?<![\d+])(?:\+33 ?(?:\(0\) ?)?|0)[1-9](?:[ .\-]?\d{2}){4}(?!\d)", Opt);
        /// <summary>Repère « + » : indicatif international suivi de 6 à 14 chiffres.</summary>
        static readonly Regex PhoneIntl = new Regex(@"\+ ?\d{1,3}(?:[ .\-]?(?:\(0\))?[ .\-]?\d{1,4}){2,6}(?!\d)", Opt);
        static readonly Regex Nir = new Regex(@"(?<!\d)[12] ?\d{2} ?(?:0[1-9]|1[0-2]|[2-9]\d) ?(?:\d{2}|2A|2B) ?\d{3} ?\d{3}(?: ?\d{2})?(?!\d)", Opt);
        static readonly Regex Ipv4 = new Regex(@"(?<![\d.])(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)(?![\d.])", Opt);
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

        /// <summary>Libellés suivis d'une valeur à masquer, par catégorie.</summary>
        static readonly (string Kind, Regex Label)[] Labels =
        {
            ("secret", new Regex(@"(?<![\p{L}\d])(?:mots? ?de ?passe|mdp|password|passwd|pwd|passcode|pass|code ?(?:secret|pin|d['’ ]?acc[eè]s|de ?v[ée]rification|confidentiel)|pin|otp|secret|token|jeton|api[ _\-]?key|cl[ée]s? ?(?:d['’ ]?api|secr[eè]te|priv[ée]e|de ?licence|wi-?fi)|wi-?fi)", OptI)),
            ("téléphone", new Regex(@"(?<![\p{L}\d])(?:t[ée]l[ée]phone|t[ée]l|tel|portable|mobile|fixe|fax|gsm|whatsapp)\.?", OptI)),
            ("e-mail", new Regex(@"(?<![\p{L}\d])(?:e-?mail|courriel|mail|adresse ?(?:e-?mail|mail|[ée]lectronique))", OptI)),
            ("IBAN", new Regex(@"(?<![\p{L}\d])(?:iban|rib|bic|swift)", OptI)),
            ("carte", new Regex(@"(?<![\p{L}\d])(?:cvv2?|cvc|cryptogramme|n[°o]? ?(?:de ?)?carte|carte ?(?:bancaire|bleue|de ?cr[ée]dit)|expiration|exp\.)", OptI)),
            ("identité", new Regex(@"(?<![\p{L}\d])(?:n[°o]? ?(?:de ?)?s[ée]curit[ée] ?sociale|n[°o]? ?(?:de ?)?s[ée]cu|s[ée]cu|nir|date ?de ?naissance|n[ée]e? ?le|adresse ?(?:postale|ip)?|domicile|identifiant|login|utilisateur|username|user ?name|user|passeport|permis ?(?:de ?conduire)?|carte ?d['’ ]?identit[ée])", OptI)),
        };

        static bool Enabled(AppSettings s, string kind) => kind switch
        {
            "e-mail" => s.RedactEmails,
            "clé" or "secret" => s.RedactKeys,
            "carte" => s.RedactCards,
            "IBAN" => s.RedactIban,
            "téléphone" => s.RedactPhones,
            "identité" or "adresse IP" or "n° de sécu" => s.RedactIdentity,
            _ => true
        };

        // =====================================================================
        // Lecture de l'image
        // =====================================================================

        /// <summary>
        /// Lit l'image avec l'OCR de Windows, relit mot par mot les lignes qu'il a sautées (Windows tait toute ligne
        /// qui contient un vrai numéro de carte), puis recale chaque zone sur les pixels du texte.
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
            var known = full.SelectMany(l => l.Words).Select(w => w.Rect).ToList();
            var all = new List<OcrLine>(full);
            all.AddRange(await ReadSkippedLinesAsync(img, known));
            if (Trace != null)
                foreach (var l in all) Trace.Add("ocr : " + string.Join(" ", l.Words.Select(w => $"«{w.Text}»@{w.Rect.X:0}-{w.Rect.Right:0}")));
            Merge(Detect(all, s));
            if (Trace != null) foreach (var h in hits) Trace.Add($"zone {h.Kind} «{h.Text}» {h.Rect.X:0},{h.Rect.Y:0} {h.Rect.Width:0}×{h.Rect.Height:0}");

            if (hits.Count > 0)
            {
                var pixels = new InkMap(img);
                var read = all.SelectMany(l => l.Words).Select(w => w.Rect).ToList();
                foreach (var h in hits) h.Rect = pixels.ExtendUnread(pixels.Snap(h.Rect, read), read);
                // deux zones qui se touchent après recalage n'en font qu'une
                for (int i = 0; i < hits.Count; i++)
                    for (int j = hits.Count - 1; j > i; j--)
                        if (hits[i].Rect.IntersectsWith(hits[j].Rect)) { hits[i].Rect = Rect.Union(hits[i].Rect, hits[j].Rect); hits.RemoveAt(j); }
            }
            return hits;
        }

        /// <summary>Pour l'autotest : trace de la relecture des lignes sautées.</summary>
        internal static List<string> Trace;

        /// <summary>
        /// Repère les lignes de texte de l'image (profil des pixels d'encre, ligne par ligne) que l'OCR n'a pas
        /// rendues, et les relit par morceaux : aucun morceau ne contient alors un numéro complet.
        /// </summary>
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

        // =====================================================================
        // Règles (sans OCR : testables)
        // =====================================================================

        /// <summary>Cherche dans les lignes lues.</summary>
        public static List<SensitiveHit> Detect(IEnumerable<OcrLine> lines, AppSettings s)
        {
            var list = lines.Where(l => l.Words.Count > 0).ToList();
            var hits = new List<SensitiveHit>();
            foreach (var line in list) DetectLine(line, s, hits, labelsOnly: false);
            // Libellé et valeur dans deux colonnes (tableaux, fiches) : on relit chaque rangée d'un bout à l'autre.
            foreach (var row in Rows(list)) DetectLine(row, s, hits, labelsOnly: true);
            return hits;
        }

        /// <summary>Lignes alignées horizontalement réunies en une rangée, séparées par « | ».</summary>
        static IEnumerable<OcrLine> Rows(List<OcrLine> lines)
        {
            var boxes = lines.Select(l => (Line: l, Box: Box(l))).OrderBy(x => x.Box.Y).ToList();
            var used = new bool[boxes.Count];
            for (int i = 0; i < boxes.Count; i++)
            {
                if (used[i]) continue;
                var row = new List<(OcrLine Line, Rect Box)> { boxes[i] };
                double cy = boxes[i].Box.Y + boxes[i].Box.Height / 2, hgt = boxes[i].Box.Height;
                for (int j = i + 1; j < boxes.Count; j++)
                {
                    if (used[j]) continue;
                    double cy2 = boxes[j].Box.Y + boxes[j].Box.Height / 2;
                    if (Math.Abs(cy2 - cy) <= Math.Max(hgt, boxes[j].Box.Height) * 0.5 && !row.Any(r => r.Box.IntersectsWith(boxes[j].Box)))
                    {
                        row.Add(boxes[j]);
                        used[j] = true;
                    }
                }
                if (row.Count < 2) continue;
                var merged = new OcrLine();
                bool first = true;
                foreach (var part in row.OrderBy(r => r.Box.X))
                {
                    if (!first) merged.Words.Add(new OcrWord { Text = "|", Rect = new Rect(part.Box.X - 1, part.Box.Y, 0.5, part.Box.Height) });
                    merged.Words.AddRange(part.Line.Words);
                    first = false;
                }
                yield return merged;
            }
        }

        static Rect Box(OcrLine l)
        {
            var r = l.Words[0].Rect;
            foreach (var w in l.Words.Skip(1)) r.Union(w.Rect);
            return r;
        }

        static void DetectLine(OcrLine line, AppSettings s, List<SensitiveHit> hits, bool labelsOnly)
        {
            var words = line.Words;
            var sb = new StringBuilder();
            var spans = new List<(int Start, int End)>();
            foreach (var w in words)
            {
                if (sb.Length > 0) sb.Append(' ');
                spans.Add((sb.Length, sb.Length + w.Text.Length));
                sb.Append(w.Text);
            }
            string text = sb.ToString();
            string digits = DigitView(words);

            void AddWords(int first, int last, string kind)
            {
                if (!Enabled(s, kind) || first < 0 || last >= words.Count || last < first) return;
                var r = words[first].Rect;
                for (int i = first + 1; i <= last; i++) if (words[i].Text != "|") r.Union(words[i].Rect);
                double padX = Math.Max(3, r.Height * 0.3), padY = Math.Max(2, r.Height * 0.22);
                // la marge s'arrête avant le mot voisin (« mail » devant l'adresse, « ce » après le numéro)
                double left = r.Left - padX, right = r.Right + padX;
                if (first > 0 && words[first - 1].Text != "|" && words[first - 1].Rect.Right <= r.Left) left = Math.Max(left, Math.Min(r.Left, words[first - 1].Rect.Right + 1));
                if (last + 1 < words.Count && words[last + 1].Text != "|" && words[last + 1].Rect.Left >= r.Right) right = Math.Min(right, Math.Max(r.Right, words[last + 1].Rect.Left - 1));
                r = new Rect(left, r.Top - padY, right - left, r.Height + 2 * padY);
                string value = string.Join(" ", words.Skip(first).Take(last - first + 1).Select(w => w.Text));
                var same = hits.FirstOrDefault(h => h.Rect.IntersectsWith(r));
                if (same != null) { same.Rect = Rect.Union(same.Rect, r); return; }
                hits.Add(new SensitiveHit { Rect = r, Kind = kind, Text = value });
            }
            void Add(int start, int length, string kind)
            {
                int first = spans.FindIndex(sp => sp.End > start), last = spans.FindLastIndex(sp => sp.Start < start + length);
                AddWords(first, last, kind);
            }

            if (!labelsOnly)
            {
                foreach (Match m in Email.Matches(text)) Add(m.Index, m.Length, "e-mail");
                EmailMarkers(words, AddWords);
                foreach (var rx in Keys)
                    foreach (Match m in rx.Matches(text)) Add(m.Index, m.Length, "clé");
                foreach (Match m in Card.Matches(digits))
                    if (Luhn(Digits(m.Value))) Add(m.Index, m.Length, "carte");
                foreach (Match m in Iban.Matches(digits))
                {
                    string compact = m.Value.Replace(" ", "");
                    if (compact.Length >= 15 && (IbanValid(compact) || text.IndexOf("IBAN", StringComparison.OrdinalIgnoreCase) >= 0))
                        Add(m.Index, m.Length, "IBAN");
                }
                foreach (Match m in Nir.Matches(digits))
                    if (NirValid(m.Value)) Add(m.Index, m.Length, "n° de sécu");
                foreach (Match m in PhoneFr.Matches(digits)) Add(m.Index, m.Length, "téléphone");
                foreach (Match m in PhoneIntl.Matches(digits))
                    if (Digits(m.Value).Length >= 8) Add(m.Index, m.Length, "téléphone");
                foreach (Match m in Ipv4.Matches(digits)) Add(m.Index, m.Length, "adresse IP");
            }

            // Libellés : la valeur qui suit est masquée
            foreach (var (kind, rx) in Labels)
            {
                foreach (Match m in rx.Matches(text))
                {
                    int after = m.Index + m.Length;
                    int labelWord = spans.FindLastIndex(sp => sp.Start < after);
                    var (first, last) = ValueAfterLabel(words, labelWord, kind);
                    if (first >= 0) AddWords(first, last, kind);
                }
            }
        }

        /// <summary>
        /// Mots de la valeur qui suit un libellé : après « : », « = » ou « | » (quelques mots du libellé peuvent
        /// précéder : « Clé d'API client : »), ou directement si la valeur ressemble à une donnée (chiffres, @…).
        /// La valeur s'arrête au prochain séparateur (« · », « | », « — ») ou à la fin de la ligne.
        /// </summary>
        static (int First, int Last) ValueAfterLabel(List<OcrWord> words, int labelWord, string kind)
        {
            int i = labelWord;
            // le séparateur peut être collé au libellé (« Tél.: ») ou au mot suivant
            bool explicitSep = Regex.IsMatch(words[i].Text, @"[:=]$");
            int fillers = 0;
            for (int k = i + 1; k < words.Count && !explicitSep && fillers <= 2; k++)
            {
                string t = words[k].Text;
                if (t == ":" || t == "=" || t == "|" || t == "→" || t == "-" || t == "–") { explicitSep = true; i = k; break; }
                if (t.EndsWith(":") || t.EndsWith("=")) { explicitSep = true; i = k; break; }
                if (t.StartsWith(":") && t.Length > 1) { explicitSep = true; i = k - 1; break; } // « :valeur » collé
                if (t.Any(char.IsDigit) || t.Contains('@') || t.Contains('+')) break; // la valeur commence ici
                if (t.Length > 14) break;
                fillers++;
                if (fillers > 2) break;
            }
            int first = i + 1;
            if (first >= words.Count) return (-1, -1);
            if (!explicitSep)
            {
                // Sans séparateur, il faut que ça ressemble à une donnée (« Tél 06… », « mot de passe hunter2 »)
                first = labelWord + 1;
                if (first >= words.Count || !LooksLikeData(words[first].Text, kind)) return (-1, -1);
            }
            int last = first - 1;
            for (int k = first; k < words.Count && k < first + 8; k++)
            {
                string t = words[k].Text;
                if (t == "·" || t == "•" || t == "|" || t == "—" || t == "/" && kind != "identité") break;
                if (kind == "téléphone" && last >= first && !Regex.IsMatch(t, @"^[\d+().\-]+$") && !DigitLike(t)) break;
                if ((kind == "secret" || kind == "carte") && last >= first + 1) break; // un mot de passe tient en un ou deux mots
                last = k;
            }
            return last >= first ? (first, last) : (-1, -1);
        }

        static bool LooksLikeData(string t, string kind) =>
            t.Any(char.IsDigit) || t.Contains('@') || t.StartsWith("+") ||
            (kind == "secret" && t.Length >= 6 && t.Any(char.IsLetter) && t.Any(c => !char.IsLetter(c)));

        /// <summary>
        /// Repère « @ » : l'OCR coupe souvent une adresse (« compta @exemple. fr ») ; on réunit les morceaux
        /// collés autour du « @ » et des points.
        /// </summary>
        static void EmailMarkers(List<OcrWord> words, Action<int, int, string> add)
        {
            for (int i = 0; i < words.Count; i++)
            {
                string t = words[i].Text;
                bool at = t.Contains('@') || t is "(at)" or "[at]" or "arobase";
                if (!at) continue;
                int first = i, last = i;
                if ((t.StartsWith("@") || t is "(at)" or "[at]" or "arobase") && i > 0 && IsMailPart(words[i - 1].Text)) first = i - 1;
                while (last + 1 < words.Count)
                {
                    string cur = words[last].Text, next = words[last + 1].Text;
                    bool glue = cur.EndsWith("@") || cur.EndsWith(".") || next.StartsWith(".") || next.StartsWith("@") || cur is "(at)" or "[at]" or "arobase";
                    if (!glue || !IsMailPart(next.TrimStart('.', '@'))) break;
                    last++;
                }
                if (last == first && t.Trim('@').Length == 0) continue;
                add(first, last, "e-mail");
            }
        }

        static bool IsMailPart(string t) => t.Length > 0 && t.All(c => char.IsLetterOrDigit(c) || "._%+-@".IndexOf(c) >= 0);

        static string Digits(string s) => new string(s.Where(char.IsDigit).ToArray());

        static bool DigitLike(string w) => w.Length > 0 && w.All(c => char.IsDigit(c) || "IlO|o".IndexOf(c) >= 0);

        /// <summary>
        /// Texte de la ligne où les confusions classiques de l'OCR sont corrigées dans les groupes de chiffres
        /// (« Ill » → « 111 », « O » → « 0 »), caractère pour caractère : les positions restent les mêmes.
        /// </summary>
        static string DigitView(List<OcrWord> words)
        {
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

        /// <summary>N° de sécurité sociale : 13 chiffres (Corse : 2A/2B), clé = 97 − (nombre mod 97).</summary>
        public static bool NirValid(string value)
        {
            string v = value.Replace(" ", "").ToUpperInvariant();
            if (v.Length != 15) return false;
            string body = v.Substring(0, 13).Replace("2A", "19").Replace("2B", "18");
            if (!long.TryParse(body, NumberStyles.None, CultureInfo.InvariantCulture, out long n)) return false;
            if (!int.TryParse(v.Substring(13), NumberStyles.None, CultureInfo.InvariantCulture, out int key)) return false;
            return 97 - n % 97 == key;
        }

        // =====================================================================
        // Masquage
        // =====================================================================

        /// <summary>Pixellise ces zones de l'image (pavés plus grands que les lettres : le texte devient illisible).</summary>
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
                    var ir = new Int32Rect((int)r.X, (int)r.Y, Math.Max(1, (int)Math.Ceiling(r.Width)), Math.Max(1, (int)Math.Ceiling(r.Height)));
                    ir.Width = Math.Min(ir.Width, img.PixelWidth - ir.X);
                    ir.Height = Math.Min(ir.Height, img.PixelHeight - ir.Y);
                    var crop = new CroppedBitmap(img, ir);
                    double block = Math.Max(8, ir.Height / 1.3);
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
            "adresse IP" => "adresses IP",
            "n° de sécu" => "n° de sécu",
            "identité" => "infos d'identité",
            _ => kind
        };

        /// <summary>
        /// Pixels d'encre de l'image : une zone masquée est agrandie jusqu'aux bords réels du texte
        /// (lettres qui dépassent de la boîte de l'OCR, jambages, accents), sans déborder sur le mot voisin.
        /// </summary>
        sealed class InkMap
        {
            readonly byte[] _px;
            readonly int _w, _h;

            public InkMap(BitmapSource img)
            {
                _w = img.PixelWidth;
                _h = img.PixelHeight;
                _px = new byte[_w * _h * 4];
                new FormatConvertedBitmap(img, PixelFormats.Bgra32, null, 0).CopyPixels(_px, _w * 4, 0);
            }

            int Color(int x, int y) { int i = (y * _w + x) * 4; return _px[i] | _px[i + 1] << 8 | _px[i + 2] << 16; }

            static int Diff(int a, int b) => Math.Abs((a & 255) - (b & 255)) + Math.Abs((a >> 8 & 255) - (b >> 8 & 255)) + Math.Abs((a >> 16 & 255) - (b >> 16 & 255));

            public Rect Snap(Rect r, IReadOnlyList<Rect> read = null)
            {
                int x0 = Math.Clamp((int)Math.Floor(r.Left), 0, _w - 1), x1 = Math.Clamp((int)Math.Ceiling(r.Right), 0, _w - 1);
                int y0 = Math.Clamp((int)Math.Floor(r.Top), 0, _h - 1), y1 = Math.Clamp((int)Math.Ceiling(r.Bottom), 0, _h - 1);
                if (x1 - x0 < 2 || y1 - y0 < 2) return r;
                // Fond : couleur la plus fréquente sur le bord de la zone
                var counts = new Dictionary<int, int>();
                void Count(int x, int y) { int c = Color(x, y); counts[c] = counts.TryGetValue(c, out int n) ? n + 1 : 1; }
                for (int x = x0; x <= x1; x++) { Count(x, y0); Count(x, y1); }
                for (int y = y0; y <= y1; y++) { Count(x0, y); Count(x1, y); }
                int bg = counts.Aggregate((a, b) => a.Value >= b.Value ? a : b).Key;
                bool Ink(int x, int y) => Diff(Color(x, y), bg) > 80;
                bool ColHasInk(int x, int ya, int yb) { for (int y = ya; y <= yb; y++) if (Ink(x, y)) return true; return false; }
                bool RowHasInk(int y, int xa, int xb) { for (int x = xa; x <= xb; x++) if (Ink(x, y)) return true; return false; }

                int lineH = y1 - y0;
                // Verticalement : accents et jambages qui dépassent
                int maxV = (int)Math.Ceiling(lineH * 0.5);
                for (int k = 0; k < maxV && y0 > 0 && RowHasInk(y0 - 1, x0, x1); k++) y0--;
                for (int k = 0; k < maxV && y1 < _h - 1 && RowHasInk(y1 + 1, x0, x1); k++) y1++;
                // Horizontalement : on suit seulement l'encre collée (lettre qui dépasse de la boîte de l'OCR),
                // jamais au-delà d'une espace : le mot voisin reste lisible.
                int gapMax = Math.Max(1, (int)(lineH * 0.06)), maxH = lineH;
                // l'encre d'un mot voisin lu par l'OCR n'est jamais suivie
                var others = read?.Where(k => (k.Right < r.Left + 1 || k.Left > r.Right - 1) &&
                                              Math.Min(k.Bottom, r.Bottom) - Math.Max(k.Top, r.Top) >= Math.Min(k.Height, r.Height) * 0.4).ToList();
                bool Neighbor(int x) => others != null && others.Any(k => x >= k.Left && x <= k.Right);
                for (int moved = 0, gap = 0; x0 > 0 && moved < maxH; moved++)
                {
                    if (Neighbor(x0 - 1)) break;
                    if (ColHasInk(x0 - 1, y0, y1)) { gap = 0; x0--; continue; }
                    if (++gap > gapMax) break;
                    x0--;
                }
                for (int moved = 0, gap = 0; x1 < _w - 1 && moved < maxH; moved++)
                {
                    if (Neighbor(x1 + 1)) break;
                    if (ColHasInk(x1 + 1, y0, y1)) { gap = 0; x1++; continue; }
                    if (++gap > gapMax) break;
                    x1++;
                }
                var snapped = new Rect(x0 - 1, y0 - 1, x1 - x0 + 3, y1 - y0 + 3);
                snapped.Intersect(new Rect(0, 0, _w, _h));
                return Rect.Union(snapped, r) is var u && u.Width < r.Width + lineH * 8 ? u : r;
            }

            /// <summary>
            /// L'OCR de Windows saute parfois un groupe de chiffres (« Tél. : 01 45 67 89 10 » lu « Tél. 45 67 89 10 »).
            /// Un groupe de caractères collé à la valeur (à moins d'une espace) qu'aucun mot lu ne recouvre en fait
            /// partie : la zone l'englobe. On s'arrête au premier mot lu, le libellé reste donc lisible.
            /// </summary>
            public Rect ExtendUnread(Rect r, IReadOnlyList<Rect> read)
            {
                int x0 = Math.Clamp((int)Math.Floor(r.Left), 0, _w - 1), x1 = Math.Clamp((int)Math.Ceiling(r.Right), 0, _w - 1);
                int y0 = Math.Clamp((int)Math.Floor(r.Top), 0, _h - 1), y1 = Math.Clamp((int)Math.Ceiling(r.Bottom), 0, _h - 1);
                int lineH = y1 - y0;
                if (x1 - x0 < 2 || lineH < 6 || lineH > 80) return r; // une seule ligne de texte
                var counts = new Dictionary<int, int>();
                void Count(int x, int y) { int c = Color(x, y); counts[c] = counts.TryGetValue(c, out int n) ? n + 1 : 1; }
                for (int x = x0; x <= x1; x++) { Count(x, y0); Count(x, y1); }
                int bg = counts.Aggregate((a, b) => a.Value >= b.Value ? a : b).Key;
                bool Col(int x) { for (int y = y0 + 1; y < y1; y++) if (Diff(Color(x, y), bg) > 80) return true; return false; }
                bool IsRead(int a, int b) => read.Any(k => k.Right >= a - 1 && k.Left <= b + 1 &&
                                                           Math.Min(k.Bottom, y1) - Math.Max(k.Top, y0) >= Math.Min(k.Height, lineH) * 0.4);

                double textH = lineH / 1.4;                       // la zone a déjà sa marge
                int wordGap = (int)Math.Ceiling(textH * 0.8);     // une espace entre deux mots, guère plus
                int charGap = Math.Max(2, (int)(textH * 0.18));   // entre deux lettres d'un même mot
                int maxExtra = (int)(textH * 5);

                int Grow(int from, int dir)
                {
                    int edge = from;
                    for (int n = 0; n < 6; n++)
                    {
                        int x = edge + dir, gap = 0;
                        while (x > 0 && x < _w - 1 && gap <= wordGap && !Col(x)) { x += dir; gap++; }
                        if (gap > wordGap || x <= 0 || x >= _w - 1) break;
                        int near = x, far = x, g = 0;
                        while (x > 0 && x < _w - 1 && g <= charGap) { x += dir; if (Col(x)) { far = x; g = 0; } else g++; }
                        int a = Math.Min(near, far), b = Math.Max(near, far);
                        if (IsRead(a, b) || Math.Abs(far - from) > maxExtra) break;
                        edge = far;
                    }
                    return edge;
                }
                int left = Grow(x0, -1), right = Grow(x1, +1);
                if (left == x0 && right == x1) return r;
                return Rect.Union(r, new Rect(left - 1, r.Top, right - left + 3, r.Height));
            }
        }
    }
}
