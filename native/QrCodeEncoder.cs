using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Rialto
{
    /// <summary>
    /// Zero-dependency ISO/IEC 18004 QR Code encoder (Byte mode, EC Level M, Versions 1..15)
    /// Renders directly to a crisp WPF BitmapSource.
    /// </summary>
    public static class QrCodeEncoder
    {
        // Total data codewords & EC codewords per block for EC Level M, Versions 1..15
        // Format: { totalDataCodewords, ecCodewordsPerBlock, numBlocksGroup1, dataPerBlockG1, numBlocksGroup2, dataPerBlockG2 }
        private static readonly int[,] VersionTableM = new int[,]
        {
            { 0, 0, 0, 0, 0, 0 }, // unused 0
            { 16, 10, 1, 16, 0, 0 },   // V1
            { 28, 16, 1, 28, 0, 0 },   // V2
            { 44, 26, 1, 44, 0, 0 },   // V3
            { 64, 18, 2, 32, 0, 0 },   // V4
            { 86, 24, 2, 43, 0, 0 },   // V5
            { 108, 16, 4, 27, 0, 0 },  // V6
            { 124, 18, 4, 31, 0, 0 },  // V7
            { 154, 22, 2, 38, 2, 39 }, // V8
            { 182, 22, 3, 36, 2, 37 }, // V9
            { 216, 26, 4, 43, 1, 44 }, // V10
            { 254, 30, 1, 50, 4, 51 }, // V11
            { 290, 22, 6, 36, 2, 37 }, // V12
            { 334, 22, 8, 37, 1, 38 }, // V13
            { 365, 24, 4, 40, 5, 41 }, // V14
            { 415, 24, 5, 41, 5, 42 }  // V15
        };

        private static readonly int[][] AlignCoords = new int[][]
        {
            new int[0],
            new int[0],
            new[] { 6, 18 },
            new[] { 6, 22 },
            new[] { 6, 26 },
            new[] { 6, 30 },
            new[] { 6, 34 },
            new[] { 6, 22, 38 },
            new[] { 6, 24, 42 },
            new[] { 6, 26, 46 },
            new[] { 6, 28, 50 },
            new[] { 6, 30, 54 },
            new[] { 6, 32, 58 },
            new[] { 6, 34, 62 },
            new[] { 6, 26, 46, 66 },
            new[] { 6, 26, 48, 70 }
        };

        private static readonly int[] GfExp = new int[512];
        private static readonly int[] GfLog = new int[256];

        static QrCodeEncoder()
        {
            int x = 1;
            for (int i = 0; i < 255; i++)
            {
                GfExp[i] = x;
                GfLog[x] = i;
                x <<= 1;
                if ((x & 0x100) != 0) x ^= 0x11D;
            }
            for (int i = 255; i < 512; i++) GfExp[i] = GfExp[i - 255];
        }

        private static int GfMul(int a, int b)
        {
            if (a == 0 || b == 0) return 0;
            return GfExp[GfLog[a] + GfLog[b]];
        }

        private static byte[] RsComputeRemainder(byte[] data, int ecLen)
        {
            int[] gen = new int[] { 1 };
            for (int i = 0; i < ecLen; i++)
            {
                int[] next = new int[gen.Length + 1];
                int factor = GfExp[i];
                for (int j = 0; j < gen.Length; j++)
                {
                    next[j] ^= gen[j];
                    next[j + 1] ^= GfMul(gen[j], factor);
                }
                gen = next;
            }
            byte[] rem = new byte[ecLen];
            for (int i = 0; i < data.Length; i++)
            {
                int factor = data[i] ^ rem[0];
                Array.Copy(rem, 1, rem, 0, ecLen - 1);
                rem[ecLen - 1] = 0;
                if (factor != 0)
                {
                    for (int j = 0; j < ecLen; j++)
                        rem[j] ^= (byte)GfMul(gen[j + 1], factor);
                }
            }
            return rem;
        }

        public static bool[,] EncodeMatrix(string text)
        {
            byte[] payload = Encoding.UTF8.GetBytes(text ?? "");
            int ver = -1;
            for (int v = 1; v <= 15; v++)
            {
                int ccBits = v <= 9 ? 8 : 16;
                int capBits = VersionTableM[v, 0] * 8;
                if (4 + ccBits + payload.Length * 8 <= capBits)
                {
                    ver = v;
                    break;
                }
            }
            if (ver < 0) throw new InvalidOperationException("QR payload too long: " + payload.Length);

            int totalData = VersionTableM[ver, 0];
            int ecLen = VersionTableM[ver, 1];
            int b1Count = VersionTableM[ver, 2];
            int b1Len = VersionTableM[ver, 3];
            int b2Count = VersionTableM[ver, 4];
            int b2Len = VersionTableM[ver, 5];

            // Build bit buffer
            var bits = new List<bool>(totalData * 8);
            AppendBits(bits, 0x4, 4); // Byte mode
            AppendBits(bits, payload.Length, ver <= 9 ? 8 : 16);
            for (int i = 0; i < payload.Length; i++) AppendBits(bits, payload[i], 8);
            int maxBits = totalData * 8;
            int term = Math.Min(4, maxBits - bits.Count);
            for (int i = 0; i < term; i++) bits.Add(false);
            while (bits.Count % 8 != 0) bits.Add(false);
            byte[] padBytes = { 0xEC, 0x11 };
            int pi = 0;
            while (bits.Count < maxBits)
            {
                AppendBits(bits, padBytes[pi % 2], 8);
                pi++;
            }

            byte[] dataCw = new byte[totalData];
            for (int i = 0; i < totalData; i++)
            {
                int val = 0;
                for (int b = 0; b < 8; b++) val = (val << 1) | (bits[i * 8 + b] ? 1 : 0);
                dataCw[i] = (byte)val;
            }

            // Split into RS blocks and interleave
            var dataBlocks = new List<byte[]>();
            var ecBlocks = new List<byte[]>();
            int offset = 0;
            for (int i = 0; i < b1Count; i++)
            {
                byte[] blk = new byte[b1Len];
                Array.Copy(dataCw, offset, blk, 0, b1Len);
                offset += b1Len;
                dataBlocks.Add(blk);
                ecBlocks.Add(RsComputeRemainder(blk, ecLen));
            }
            for (int i = 0; i < b2Count; i++)
            {
                byte[] blk = new byte[b2Len];
                Array.Copy(dataCw, offset, blk, 0, b2Len);
                offset += b2Len;
                dataBlocks.Add(blk);
                ecBlocks.Add(RsComputeRemainder(blk, ecLen));
            }

            var finalCw = new List<byte>();
            int maxDataBlock = Math.Max(b1Len, b2Len);
            for (int i = 0; i < maxDataBlock; i++)
                for (int b = 0; b < dataBlocks.Count; b++)
                    if (i < dataBlocks[b].Length) finalCw.Add(dataBlocks[b][i]);
            for (int i = 0; i < ecLen; i++)
                for (int b = 0; b < ecBlocks.Count; b++)
                    finalCw.Add(ecBlocks[b][i]);

            int size = ver * 4 + 17;
            bool[,] modules = new bool[size, size];
            bool[,] isFunc = new bool[size, size];

            DrawFunctionPatterns(ver, size, modules, isFunc);
            DrawCodewords(size, modules, isFunc, finalCw);

            // Evaluate masks 0..7 and pick lowest penalty
            int bestMask = 0;
            int bestPenalty = int.MaxValue;
            bool[,] bestGrid = null;
            for (int m = 0; m < 8; m++)
            {
                bool[,] cand = (bool[,])modules.Clone();
                ApplyMask(size, cand, isFunc, m);
                DrawFormatBits(size, cand, m);
                int pen = ComputePenalty(size, cand);
                if (pen < bestPenalty)
                {
                    bestPenalty = pen;
                    bestMask = m;
                    bestGrid = cand;
                }
            }
            return bestGrid;
        }

        private static void AppendBits(List<bool> bits, int val, int len)
        {
            for (int i = len - 1; i >= 0; i--) bits.Add(((val >> i) & 1) != 0);
        }

        private static void SetFunc(bool[,] m, bool[,] f, int x, int y, bool dark)
        {
            m[y, x] = dark;
            f[y, x] = true;
        }

        private static void DrawFinder(bool[,] m, bool[,] f, int cx, int cy, int size)
        {
            for (int dy = -4; dy <= 4; dy++)
            {
                for (int dx = -4; dx <= 4; dx++)
                {
                    int x = cx + dx, y = cy + dy;
                    if (x < 0 || y < 0 || x >= size || y >= size) continue;
                    int d = Math.Max(Math.Abs(dx), Math.Abs(dy));
                    bool dark = (d != 2 && d != 4);
                    SetFunc(m, f, x, y, dark);
                }
            }
        }

        private static void DrawAlign(bool[,] m, bool[,] f, int cx, int cy)
        {
            for (int dy = -2; dy <= 2; dy++)
                for (int dx = -2; dx <= 2; dx++)
                    SetFunc(m, f, cx + dx, cy + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
        }

        private static void DrawFunctionPatterns(int ver, int size, bool[,] m, bool[,] f)
        {
            // Timing patterns
            for (int i = 0; i < size; i++)
            {
                SetFunc(m, f, 6, i, i % 2 == 0);
                SetFunc(m, f, i, 6, i % 2 == 0);
            }
            // Finders
            DrawFinder(m, f, 3, 3, size);
            DrawFinder(m, f, size - 4, 3, size);
            DrawFinder(m, f, 3, size - 4, size);

            // Alignment patterns
            int[] ac = AlignCoords[ver];
            for (int i = 0; i < ac.Length; i++)
            {
                for (int j = 0; j < ac.Length; j++)
                {
                    if ((i == 0 && j == 0) || (i == 0 && j == ac.Length - 1) || (i == ac.Length - 1 && j == 0))
                        continue;
                    DrawAlign(m, f, ac[i], ac[j]);
                }
            }

            // Reserve format areas
            for (int i = 0; i <= 5; i++) SetFunc(m, f, 8, i, false);
            SetFunc(m, f, 8, 7, false);
            SetFunc(m, f, 8, 8, false);
            SetFunc(m, f, 7, 8, false);
            for (int i = 0; i <= 5; i++) SetFunc(m, f, i, 8, false);
            for (int i = 0; i < 8; i++) SetFunc(m, f, size - 1 - i, 8, false);
            for (int i = 0; i < 7; i++) SetFunc(m, f, 8, size - 1 - i, false);
            SetFunc(m, f, 8, size - 8, true); // dark module

            // Version info (ver >= 7)
            if (ver >= 7)
            {
                int rem = ver;
                for (int i = 0; i < 12; i++) rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
                int bits = (ver << 12) | rem;
                for (int i = 0; i < 18; i++)
                {
                    bool bit = ((bits >> i) & 1) != 0;
                    int a = size - 11 + i % 3;
                    int b = i / 3;
                    SetFunc(m, f, a, b, bit);
                    SetFunc(m, f, b, a, bit);
                }
            }
        }

        private static void DrawFormatBits(int size, bool[,] m, int mask)
        {
            // EC Level M = format indicator 00 (0)
            int data = (0 << 3) | mask;
            int rem = data;
            for (int i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
            int bits = ((data << 10) | rem) ^ 0x5412;

            for (int i = 0; i <= 5; i++) m[i, 8] = ((bits >> i) & 1) != 0;
            m[7, 8] = ((bits >> 6) & 1) != 0;
            m[8, 8] = ((bits >> 7) & 1) != 0;
            m[8, 7] = ((bits >> 8) & 1) != 0;
            for (int i = 9; i < 15; i++) m[8, 14 - i] = ((bits >> i) & 1) != 0;

            for (int i = 0; i < 8; i++) m[8, size - 1 - i] = ((bits >> i) & 1) != 0;
            for (int i = 8; i < 15; i++) m[size - 15 + i, 8] = ((bits >> i) & 1) != 0;
            m[size - 8, 8] = true;
        }

        private static void DrawCodewords(int size, bool[,] m, bool[,] f, List<byte> cw)
        {
            int bitIdx = 0;
            int totalBits = cw.Count * 8;
            for (int right = size - 1; right >= 1; right -= 2)
            {
                if (right == 6) right = 5;
                for (int vert = 0; vert < size; vert++)
                {
                    for (int j = 0; j < 2; j++)
                    {
                        int x = right - j;
                        bool upward = ((right + 1) & 2) == 0;
                        int y = upward ? size - 1 - vert : vert;
                        if (!f[y, x] && bitIdx < totalBits)
                        {
                            m[y, x] = ((cw[bitIdx >> 3] >> (7 - (bitIdx & 7))) & 1) != 0;
                            bitIdx++;
                        }
                    }
                }
            }
        }

        private static void ApplyMask(int size, bool[,] m, bool[,] f, int mask)
        {
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    if (f[y, x]) continue;
                    bool inv = false;
                    switch (mask)
                    {
                        case 0: inv = (x + y) % 2 == 0; break;
                        case 1: inv = y % 2 == 0; break;
                        case 2: inv = x % 3 == 0; break;
                        case 3: inv = (x + y) % 3 == 0; break;
                        case 4: inv = (x / 3 + y / 2) % 2 == 0; break;
                        case 5: inv = (x * y) % 2 + (x * y) % 3 == 0; break;
                        case 6: inv = ((x * y) % 2 + (x * y) % 3) % 2 == 0; break;
                        case 7: inv = ((x + y) % 2 + (x * y) % 3) % 2 == 0; break;
                    }
                    if (inv) m[y, x] = !m[y, x];
                }
            }
        }

        private static int ComputePenalty(int size, bool[,] m)
        {
            int pen = 0;
            // Runs in rows & cols
            for (int y = 0; y < size; y++)
            {
                int runR = 1, runC = 1;
                for (int x = 1; x < size; x++)
                {
                    if (m[y, x] == m[y, x - 1]) { runR++; if (runR == 5) pen += 3; else if (runR > 5) pen++; }
                    else runR = 1;
                    if (m[x, y] == m[x - 1, y]) { runC++; if (runC == 5) pen += 3; else if (runC > 5) pen++; }
                    else runC = 1;
                }
            }
            // 2x2 blocks
            for (int y = 0; y < size - 1; y++)
                for (int x = 0; x < size - 1; x++)
                    if (m[y, x] == m[y, x + 1] && m[y, x] == m[y + 1, x] && m[y, x] == m[y + 1, x + 1])
                        pen += 3;
            return pen;
        }

        public static BitmapSource RenderToBitmap(string text, int scale = 6, int quietZone = 2)
        {
            bool[,] mat = EncodeMatrix(text);
            int n = mat.GetLength(0);
            int dim = (n + quietZone * 2) * scale;
            int stride = dim * 4;
            byte[] pixels = new byte[stride * dim];

            // Fill white background
            for (int i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = 255;
                pixels[i + 1] = 255;
                pixels[i + 2] = 255;
                pixels[i + 3] = 255;
            }

            // Draw dark obsidian modules (#0B0D14)
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    if (!mat[y, x]) continue;
                    int px0 = (x + quietZone) * scale;
                    int py0 = (y + quietZone) * scale;
                    for (int dy = 0; dy < scale; dy++)
                    {
                        int row = (py0 + dy) * stride;
                        for (int dx = 0; dx < scale; dx++)
                        {
                            int idx = row + (px0 + dx) * 4;
                            pixels[idx] = 20;     // B
                            pixels[idx + 1] = 13; // G
                            pixels[idx + 2] = 11; // R
                            pixels[idx + 3] = 255;
                        }
                    }
                }
            }

            var bmp = BitmapSource.Create(dim, dim, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            bmp.Freeze();
            return bmp;
        }
    }
}
