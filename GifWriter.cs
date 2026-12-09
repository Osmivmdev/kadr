using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Kadr
{
    /// <summary>
    /// Encodeur GIF animé maison : palette exacte quand l'image a peu de couleurs (cas des interfaces),
    /// coupe médiane sinon, et seule la partie qui a changé est réécrite à chaque image (le reste est transparent).
    /// </summary>
    public sealed class GifWriter : IDisposable
    {
        readonly Stream _out;
        readonly int _w, _h;
        byte[] _prev;
        Pending _pending;
        public int FramesWritten { get; private set; }

        sealed class Pending
        {
            public long Time;
            public int X, Y, W, H;
            public byte[] Palette; // RGB
            public int TableBits;
            public int Transparent = -1;
            public byte[] Lzw;
        }

        public GifWriter(Stream output, int width, int height)
        {
            _out = output;
            _w = width;
            _h = height;
            var w = new BinaryWriter(_out);
            w.Write(new[] { (byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a' });
            w.Write((ushort)width);
            w.Write((ushort)height);
            w.Write((byte)0x70); // pas de palette globale, résolution 8 bits
            w.Write((byte)0);
            w.Write((byte)0);
            // Boucle infinie (extension NETSCAPE2.0)
            w.Write(new byte[] { 0x21, 0xFF, 0x0B });
            w.Write(System.Text.Encoding.ASCII.GetBytes("NETSCAPE2.0"));
            w.Write(new byte[] { 0x03, 0x01, 0x00, 0x00, 0x00 });
            w.Flush();
        }

        /// <summary>Ajoute une image BGRA (de haut en bas) affichée à partir de timeMs.</summary>
        public void AddFrame(byte[] bgra, long timeMs)
        {
            int x0 = 0, y0 = 0, x1 = _w - 1, y1 = _h - 1;
            if (_prev != null)
            {
                if (!ChangedBounds(bgra, out x0, out y0, out x1, out y1)) return; // rien n'a bougé : l'image précédente dure plus longtemps
            }
            int rw = x1 - x0 + 1, rh = y1 - y0 + 1;
            var frame = new Pending { Time = timeMs, X = x0, Y = y0, W = rw, H = rh };

            // Pixels de la zone, et ceux qui n'ont pas changé (rendus transparents)
            var colors = new int[rw * rh];
            var keep = _prev != null ? new bool[rw * rh] : null;
            for (int y = 0; y < rh; y++)
            {
                int src = ((y0 + y) * _w + x0) * 4;
                for (int x = 0; x < rw; x++, src += 4)
                {
                    int c = bgra[src + 2] << 16 | bgra[src + 1] << 8 | bgra[src];
                    colors[y * rw + x] = c;
                    if (keep != null && bgra[src] == _prev[src] && bgra[src + 1] == _prev[src + 1] && bgra[src + 2] == _prev[src + 2])
                        keep[y * rw + x] = true;
                }
            }
            bool useTransparency = keep != null && keep.Any(k => k);
            int maxColors = useTransparency ? 255 : 256;

            var indices = new byte[colors.Length];
            var exact = new Dictionary<int, int>();
            bool fits = true;
            for (int i = 0; i < colors.Length && fits; i++)
            {
                if (keep != null && keep[i]) continue;
                if (!exact.ContainsKey(colors[i]))
                {
                    if (exact.Count >= maxColors) fits = false;
                    else exact[colors[i]] = exact.Count;
                }
            }
            List<int> palette;
            if (fits)
            {
                palette = exact.OrderBy(kv => kv.Value).Select(kv => kv.Key).ToList();
                for (int i = 0; i < colors.Length; i++)
                    indices[i] = keep != null && keep[i] ? (byte)0 : (byte)exact[colors[i]];
            }
            else
            {
                var (pal, lut) = MedianCut(colors, keep, maxColors);
                palette = pal;
                for (int i = 0; i < colors.Length; i++)
                {
                    int c = colors[i];
                    indices[i] = keep != null && keep[i] ? (byte)0 : lut[(c >> 9 & 0x7C00) | (c >> 6 & 0x3E0) | (c >> 3 & 0x1F)];
                }
            }
            if (palette.Count == 0) palette.Add(0);
            if (useTransparency)
            {
                frame.Transparent = palette.Count;
                for (int i = 0; i < colors.Length; i++) if (keep[i]) indices[i] = (byte)frame.Transparent;
            }
            int count = palette.Count + (useTransparency ? 1 : 0);
            int bits = 1;
            while ((1 << bits) < count) bits++;
            frame.TableBits = bits;
            frame.Palette = new byte[(1 << bits) * 3];
            for (int i = 0; i < palette.Count; i++)
            {
                frame.Palette[i * 3] = (byte)(palette[i] >> 16);
                frame.Palette[i * 3 + 1] = (byte)(palette[i] >> 8);
                frame.Palette[i * 3 + 2] = (byte)palette[i];
            }
            frame.Lzw = Lzw(indices, Math.Max(2, bits));

            if (_pending != null) Write(_pending, timeMs);
            _pending = frame;
            _prev ??= new byte[bgra.Length];
            Buffer.BlockCopy(bgra, 0, _prev, 0, bgra.Length);
        }

        bool ChangedBounds(byte[] f, out int x0, out int y0, out int x1, out int y1)
        {
            x0 = _w; y0 = _h; x1 = -1; y1 = -1;
            int stride = _w * 4;
            for (int y = 0; y < _h; y++)
            {
                int row = y * stride;
                var a = new ReadOnlySpan<byte>(f, row, stride);
                var b = new ReadOnlySpan<byte>(_prev, row, stride);
                if (a.SequenceEqual(b)) continue;
                if (y < y0) y0 = y;
                y1 = y;
                int left = 0;
                while (left < _w && a.Slice(left * 4, 3).SequenceEqual(b.Slice(left * 4, 3))) left++;
                int right = _w - 1;
                while (right > left && a.Slice(right * 4, 3).SequenceEqual(b.Slice(right * 4, 3))) right--;
                if (left < x0) x0 = left;
                if (right > x1) x1 = right;
            }
            if (y1 < 0 || x1 < x0) return false;
            return true;
        }

        void Write(Pending p, long nextTime)
        {
            // Délais en centièmes de seconde, arrondis de façon cumulée : la durée totale ne dérive pas
            // (66 ms par image donnent 70, 60, 70… et non 70 à chaque fois).
            int delay = (int)Math.Max(2, Math.Round(nextTime / 10.0) - Math.Round(p.Time / 10.0));
            var w = new BinaryWriter(_out);
            // Extension de contrôle : ne pas effacer (1), délai, transparence
            w.Write(new byte[] { 0x21, 0xF9, 0x04 });
            w.Write((byte)((1 << 2) | (p.Transparent >= 0 ? 1 : 0)));
            w.Write((ushort)Math.Min(65535, delay));
            w.Write((byte)Math.Max(0, p.Transparent));
            w.Write((byte)0);
            // Descripteur d'image avec palette locale
            w.Write((byte)0x2C);
            w.Write((ushort)p.X);
            w.Write((ushort)p.Y);
            w.Write((ushort)p.W);
            w.Write((ushort)p.H);
            w.Write((byte)(0x80 | (p.TableBits - 1)));
            w.Write(p.Palette);
            w.Write(p.Lzw);
            w.Flush();
            FramesWritten++;
        }

        /// <summary>Termine le fichier ; la dernière image reste affichée jusqu'à endTimeMs.</summary>
        public void Finish(long endTimeMs)
        {
            // Au moins 2 centièmes : en dessous, les navigateurs affichent l'image 100 ms
            if (_pending != null) Write(_pending, Math.Max(endTimeMs, _pending.Time + 20));
            _pending = null;
            _out.WriteByte(0x3B);
            _out.Flush();
        }

        public void Dispose() => _out.Dispose();

        // ------------------------------------------------------------------ palette : coupe médiane sur 15 bits

        static (List<int> Palette, byte[] Lut) MedianCut(int[] colors, bool[] skip, int maxColors)
        {
            var hist = new int[32768];
            for (int i = 0; i < colors.Length; i++)
            {
                if (skip != null && skip[i]) continue;
                int c = colors[i];
                hist[(c >> 9 & 0x7C00) | (c >> 6 & 0x3E0) | (c >> 3 & 0x1F)]++;
            }
            var used = new List<int>();
            for (int i = 0; i < hist.Length; i++) if (hist[i] > 0) used.Add(i);
            var boxes = new List<List<int>> { used };
            while (boxes.Count < maxColors)
            {
                // la boîte la plus étendue et qui contient plus d'une couleur
                int bi = -1, bestRange = 0, axis = 0;
                for (int i = 0; i < boxes.Count; i++)
                {
                    if (boxes[i].Count < 2) continue;
                    for (int a = 0; a < 3; a++)
                    {
                        int min = 31, max = 0;
                        foreach (int c in boxes[i]) { int v = c >> (10 - a * 5) & 31; if (v < min) min = v; if (v > max) max = v; }
                        if (max - min > bestRange) { bestRange = max - min; bi = i; axis = a; }
                    }
                }
                if (bi < 0) break;
                var box = boxes[bi];
                int shift = 10 - axis * 5;
                box.Sort((p, q) => (p >> shift & 31).CompareTo(q >> shift & 31));
                long total = box.Sum(c => (long)hist[c]), acc = 0;
                int cut = 1;
                for (int i = 0; i < box.Count - 1; i++)
                {
                    acc += hist[box[i]];
                    if (acc * 2 >= total) { cut = i + 1; break; }
                    cut = i + 1;
                }
                boxes[bi] = box.GetRange(0, cut);
                boxes.Add(box.GetRange(cut, box.Count - cut));
            }
            var palette = new List<int>();
            var lut = new byte[32768];
            foreach (var box in boxes)
            {
                long r = 0, g = 0, b = 0, n = 0;
                foreach (int c in box)
                {
                    long h = hist[c];
                    r += ((c >> 10 & 31) * 255 / 31) * h;
                    g += ((c >> 5 & 31) * 255 / 31) * h;
                    b += ((c & 31) * 255 / 31) * h;
                    n += h;
                }
                if (n == 0) n = 1;
                byte index = (byte)palette.Count;
                palette.Add((int)(r / n) << 16 | (int)(g / n) << 8 | (int)(b / n));
                foreach (int c in box) lut[c] = index;
            }
            return (palette, lut);
        }

        // ------------------------------------------------------------------ compression LZW (variante GIF)

        static byte[] Lzw(byte[] indices, int minCodeSize)
        {
            var ms = new MemoryStream();
            ms.WriteByte((byte)minCodeSize);
            var bits = new BitPacker(ms);
            int clear = 1 << minCodeSize, eoi = clear + 1;
            int codeSize = minCodeSize + 1, next = eoi + 1, maxCode = (1 << codeSize) - 1;
            var dict = new Dictionary<int, int>(4096);

            bits.Write(clear, codeSize);
            if (indices.Length == 0) { bits.Write(eoi, codeSize); bits.Flush(); ms.WriteByte(0); return ms.ToArray(); }
            int prefix = indices[0];
            for (int i = 1; i < indices.Length; i++)
            {
                int k = indices[i];
                int key = prefix << 8 | k;
                if (dict.TryGetValue(key, out int code)) { prefix = code; continue; }
                bits.Write(prefix, codeSize);
                if (next > maxCode && codeSize < 12) { codeSize++; maxCode = (1 << codeSize) - 1; }
                if (next < 4096) dict[key] = next++;
                else
                {
                    bits.Write(clear, codeSize);
                    dict.Clear();
                    codeSize = minCodeSize + 1;
                    maxCode = (1 << codeSize) - 1;
                    next = eoi + 1;
                }
                prefix = k;
            }
            bits.Write(prefix, codeSize);
            if (next > maxCode && codeSize < 12) { codeSize++; }
            bits.Write(eoi, codeSize);
            bits.Flush();
            ms.WriteByte(0);
            return ms.ToArray();
        }

        /// <summary>Écrit des codes de longueur variable, bit de poids faible d'abord, en blocs de 255 octets.</summary>
        sealed class BitPacker
        {
            readonly Stream _s;
            readonly byte[] _block = new byte[255];
            int _count, _acc, _nbits;

            public BitPacker(Stream s) { _s = s; }

            public void Write(int code, int size)
            {
                _acc |= code << _nbits;
                _nbits += size;
                while (_nbits >= 8)
                {
                    Put((byte)_acc);
                    _acc >>= 8;
                    _nbits -= 8;
                }
            }

            void Put(byte b)
            {
                _block[_count++] = b;
                if (_count == 255) FlushBlock();
            }

            void FlushBlock()
            {
                if (_count == 0) return;
                _s.WriteByte((byte)_count);
                _s.Write(_block, 0, _count);
                _count = 0;
            }

            public void Flush()
            {
                if (_nbits > 0) { Put((byte)_acc); _acc = 0; _nbits = 0; }
                FlushBlock();
            }
        }
    }
}
