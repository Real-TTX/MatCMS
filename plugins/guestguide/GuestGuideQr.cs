using System.Text;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// A QR code encoder (ISO/IEC 18004): byte mode, error correction level M, versions 1–20, the mask with the lowest penalty. Written here because the PDF
/// is made on the server and the plugin brings no library (the back offices' qrcode.min.js runs in a browser only). Follows the structure of Project
/// Nayuki's reference implementation (MIT): function patterns, data with Reed–Solomon blocks interleaved, zig-zag placement, mask, format and version bits.
/// </summary>
public sealed class QrCode
{
    public int Version { get; }
    public int Size { get; }
    public int Mask { get; private set; }
    private readonly bool[,] _modules;   // [y, x], true = dark
    private readonly bool[,] _function;

    public bool this[int x, int y] => _modules[y, x];

    // error correction level M, index = version (0 unused)
    private static readonly int[] EccPerBlock = { -1, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26 };
    private static readonly int[] Blocks = { -1, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16 };
    public const int MaxVersion = 20;
    private const int FormatLevelBitsM = 0;

    private QrCode(int version)
    {
        Version = version;
        Size = version * 4 + 17;
        _modules = new bool[Size, Size];
        _function = new bool[Size, Size];
    }

    /// <summary>Encodes text (UTF-8) in the smallest version that holds it. Throws when it is too long for version 20 (~660 bytes).</summary>
    public static QrCode Encode(string text, int forceMask = -1)
    {
        var data = Encoding.UTF8.GetBytes(text ?? "");
        var version = 1;
        for (; version <= MaxVersion; version++)
        {
            var countBits = version <= 9 ? 8 : 16;
            if (4 + countBits + data.Length * 8 <= DataCodewords(version) * 8) break;
        }
        if (version > MaxVersion) throw new ArgumentException("Der Text ist zu lang für einen QR-Code.", nameof(text));

        // the bit stream: mode (byte = 0100), count, data, terminator, padding
        var bits = new List<bool>();
        void Append(int value, int length) { for (var i = length - 1; i >= 0; i--) bits.Add(((value >> i) & 1) != 0); }
        Append(4, 4);
        Append(data.Length, version <= 9 ? 8 : 16);
        foreach (var b in data) Append(b, 8);
        var capacity = DataCodewords(version) * 8;
        Append(0, Math.Min(4, capacity - bits.Count));
        Append(0, (8 - bits.Count % 8) % 8);
        for (var pad = 0xEC; bits.Count < capacity; pad ^= 0xEC ^ 0x11) Append(pad, 8);
        var codewords = new byte[bits.Count / 8];
        for (var i = 0; i < bits.Count; i++) if (bits[i]) codewords[i >> 3] |= (byte)(1 << (7 - (i & 7)));

        var qr = new QrCode(version);
        qr.DrawFunctionPatterns();
        qr.DrawCodewords(qr.AddEccAndInterleave(codewords));
        var best = forceMask;
        if (best < 0)
        {
            var lowest = int.MaxValue;
            for (var m = 0; m < 8; m++)
            {
                qr.ApplyMask(m);
                qr.DrawFormatBits(m);
                var penalty = qr.Penalty();
                if (penalty < lowest) { best = m; lowest = penalty; }
                qr.ApplyMask(m);                                                  // XOR again = undo
            }
        }
        qr.ApplyMask(best);
        qr.DrawFormatBits(best);
        qr.Mask = best;
        return qr;
    }

    // ---- sizes --------------------------------------------------------------------------------------------------------

    private static int RawDataModules(int ver)
    {
        var result = (16 * ver + 128) * ver + 64;
        if (ver >= 2)
        {
            var align = ver / 7 + 2;
            result -= (25 * align - 10) * align - 55;
            if (ver >= 7) result -= 36;
        }
        return result;
    }

    private static int DataCodewords(int ver) => RawDataModules(ver) / 8 - EccPerBlock[ver] * Blocks[ver];

    // ---- function patterns --------------------------------------------------------------------------------------------

    private void Set(int x, int y, bool dark) { _modules[y, x] = dark; _function[y, x] = true; }

    private void DrawFunctionPatterns()
    {
        for (var i = 0; i < Size; i++) { Set(6, i, i % 2 == 0); Set(i, 6, i % 2 == 0); }
        DrawFinder(3, 3);
        DrawFinder(Size - 4, 3);
        DrawFinder(3, Size - 4);
        var pos = AlignmentPositions();
        var n = pos.Length;
        for (var i = 0; i < n; i++)
            for (var j = 0; j < n; j++)
                if (!(i == 0 && j == 0 || i == 0 && j == n - 1 || i == n - 1 && j == 0)) DrawAlignment(pos[i], pos[j]);
        DrawFormatBits(0);
        DrawVersion();
    }

    private void DrawFinder(int x, int y)
    {
        for (var dy = -4; dy <= 4; dy++)
            for (var dx = -4; dx <= 4; dx++)
            {
                var dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                int xx = x + dx, yy = y + dy;
                if (xx >= 0 && xx < Size && yy >= 0 && yy < Size) Set(xx, yy, dist != 2 && dist != 4);
            }
    }

    private void DrawAlignment(int x, int y)
    {
        for (var dy = -2; dy <= 2; dy++)
            for (var dx = -2; dx <= 2; dx++) Set(x + dx, y + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
    }

    private int[] AlignmentPositions()
    {
        if (Version == 1) return Array.Empty<int>();
        var n = Version / 7 + 2;
        var step = (Version * 8 + n * 3 + 5) / (n * 4 - 4) * 2;
        var result = new int[n];
        result[0] = 6;
        for (int i = n - 1, pos = Size - 7; i >= 1; i--, pos -= step) result[i] = pos;
        return result;
    }

    private static bool Bit(int value, int i) => ((value >> i) & 1) != 0;

    private void DrawFormatBits(int mask)
    {
        var data = FormatLevelBitsM << 3 | mask;
        var rem = data;
        for (var i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        var bits = (data << 10 | rem) ^ 0x5412;
        for (var i = 0; i <= 5; i++) Set(8, i, Bit(bits, i));
        Set(8, 7, Bit(bits, 6));
        Set(8, 8, Bit(bits, 7));
        Set(7, 8, Bit(bits, 8));
        for (var i = 9; i < 15; i++) Set(14 - i, 8, Bit(bits, i));
        for (var i = 0; i < 8; i++) Set(Size - 1 - i, 8, Bit(bits, i));
        for (var i = 8; i < 15; i++) Set(8, Size - 15 + i, Bit(bits, i));
        Set(8, Size - 8, true);
    }

    private void DrawVersion()
    {
        if (Version < 7) return;
        var rem = Version;
        for (var i = 0; i < 12; i++) rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
        var bits = Version << 12 | rem;
        for (var i = 0; i < 18; i++)
        {
            var bit = Bit(bits, i);
            int a = Size - 11 + i % 3, b = i / 3;
            Set(a, b, bit);
            Set(b, a, bit);
        }
    }

    // ---- data ---------------------------------------------------------------------------------------------------------

    private byte[] AddEccAndInterleave(byte[] data)
    {
        var numBlocks = Blocks[Version];
        var eccLen = EccPerBlock[Version];
        var raw = RawDataModules(Version) / 8;
        var numShort = numBlocks - raw % numBlocks;
        var shortLen = raw / numBlocks;
        var divisor = RsDivisor(eccLen);
        var blocks = new List<byte[]>();
        for (int i = 0, k = 0; i < numBlocks; i++)
        {
            var datLen = shortLen - eccLen + (i < numShort ? 0 : 1);
            var dat = data.AsSpan(k, datLen).ToArray();
            k += datLen;
            var ecc = RsRemainder(dat, divisor);
            var block = new byte[shortLen + 1];
            dat.CopyTo(block, 0);
            // a short block leaves one gap before its ECC bytes, so all blocks line up for the interleaving
            ecc.CopyTo(block, i < numShort ? datLen + 1 : datLen);
            blocks.Add(block);
        }
        var result = new List<byte>(raw);
        for (var i = 0; i < shortLen + 1; i++)
            for (var j = 0; j < blocks.Count; j++)
                if (i != shortLen - eccLen || j >= numShort) result.Add(blocks[j][i]);
        return result.ToArray();
    }

    private static byte[] RsDivisor(int degree)
    {
        var result = new byte[degree];
        result[degree - 1] = 1;
        var root = 1;
        for (var i = 0; i < degree; i++)
        {
            for (var j = 0; j < result.Length; j++)
            {
                result[j] = (byte)Multiply(result[j], root);
                if (j + 1 < result.Length) result[j] ^= result[j + 1];
            }
            root = Multiply(root, 0x02);
        }
        return result;
    }

    private static byte[] RsRemainder(byte[] data, byte[] divisor)
    {
        var result = new byte[divisor.Length];
        foreach (var b in data)
        {
            var factor = b ^ result[0];
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[^1] = 0;
            for (var i = 0; i < result.Length; i++) result[i] ^= (byte)Multiply(divisor[i], factor);
        }
        return result;
    }

    private static int Multiply(int x, int y)
    {
        var z = 0;
        for (var i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }
        return z & 0xFF;
    }

    private void DrawCodewords(byte[] data)
    {
        var i = 0;
        for (var right = Size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (var vert = 0; vert < Size; vert++)
                for (var j = 0; j < 2; j++)
                {
                    var x = right - j;
                    var upward = ((right + 1) & 2) == 0;
                    var y = upward ? Size - 1 - vert : vert;
                    if (!_function[y, x] && i < data.Length * 8)
                    {
                        _modules[y, x] = ((data[i >> 3] >> (7 - (i & 7))) & 1) != 0;
                        i++;
                    }
                }
        }
    }

    private void ApplyMask(int mask)
    {
        for (var y = 0; y < Size; y++)
            for (var x = 0; x < Size; x++)
            {
                if (_function[y, x]) continue;
                var invert = mask switch
                {
                    0 => (x + y) % 2 == 0,
                    1 => y % 2 == 0,
                    2 => x % 3 == 0,
                    3 => (x + y) % 3 == 0,
                    4 => (x / 3 + y / 2) % 2 == 0,
                    5 => x * y % 2 + x * y % 3 == 0,
                    6 => (x * y % 2 + x * y % 3) % 2 == 0,
                    _ => ((x + y) % 2 + x * y % 3) % 2 == 0
                };
                if (invert) _modules[y, x] = !_modules[y, x];
            }
    }

    /// <summary>The standard's penalty score (runs, 2×2 blocks, finder-like patterns, balance) — only chooses the mask; any mask reads.</summary>
    private int Penalty()
    {
        var result = 0;
        for (var pass = 0; pass < 2; pass++)
            for (var a = 0; a < Size; a++)
            {
                var run = 1;
                for (var b = 1; b < Size; b++)
                {
                    bool cur = pass == 0 ? _modules[a, b] : _modules[b, a], prev = pass == 0 ? _modules[a, b - 1] : _modules[b - 1, a];
                    if (cur == prev) { run++; if (run == 5) result += 3; else if (run > 5) result++; }
                    else run = 1;
                }
                // 1:1:3:1:1 with four light modules on one side
                for (var b = 0; b + 10 < Size; b++)
                {
                    bool M(int k) => pass == 0 ? _modules[a, b + k] : _modules[b + k, a];
                    var core = M(0) && !M(1) && M(2) && M(3) && M(4) && !M(5) && M(6);
                    if (core && !M(7) && !M(8) && !M(9) && !M(10)) result += 40;
                    var core2 = M(4) && !M(5) && M(6) && M(7) && M(8) && !M(9) && M(10);
                    if (core2 && !M(0) && !M(1) && !M(2) && !M(3)) result += 40;
                }
            }
        for (var y = 0; y + 1 < Size; y++)
            for (var x = 0; x + 1 < Size; x++)
            {
                var c = _modules[y, x];
                if (c == _modules[y, x + 1] && c == _modules[y + 1, x] && c == _modules[y + 1, x + 1]) result += 3;
            }
        var dark = 0;
        foreach (var m in _modules) if (m) dark++;
        var total = Size * Size;
        var k2 = (Math.Abs(dark * 20 - total * 10) + total - 1) / total - 1;
        return result + Math.Max(0, k2) * 10;
    }

    // ---- output -------------------------------------------------------------------------------------------------------

    /// <summary>The code as SVG (one path, a quiet zone of 4 modules), black on white, scalable.</summary>
    public string ToSvg(int border = 4)
    {
        var sb = new StringBuilder();
        var dim = Size + border * 2;
        sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"100%\" viewBox=\"0 0 ").Append(dim).Append(' ').Append(dim)
          .Append("\" shape-rendering=\"crispEdges\" role=\"img\"><rect width=\"100%\" height=\"100%\" fill=\"#fff\"/><path fill=\"#000\" d=\"");
        for (var y = 0; y < Size; y++)
            for (var x = 0; x < Size; x++)
                if (_modules[y, x]) sb.Append('M').Append(x + border).Append(',').Append(y + border).Append("h1v1h-1z");
        return sb.Append("\"/></svg>").ToString();
    }
}
