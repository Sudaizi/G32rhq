// Build the read-only CAP1 library and the matching UDP ID map, independent of the desktop app.
using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace Fusion
{
    internal static class PackPatterns
    {
        private const int LibraryBytes = 0x330000, MaxPoints = 12474;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        private static uint Crc(byte[] data, int start, int end)
        {
            uint c = UInt32.MaxValue;
            for (int i = start; i < end; ++i)
            {
                c ^= data[i];
                for (int j = 0; j < 8; ++j)
                    c = (c & 1) == 0 ? c >> 1 : (c >> 1) ^ 0xedb88320u;
            }
            return ~c;
        }

        private static bool Same(double x, double y)
        {
            return BitConverter.DoubleToInt64Bits(x) == BitConverter.DoubleToInt64Bits(y);
        }

        private static void Var(BinaryWriter w, long n)
        {
            uint u = checked((uint)n);
            while (u >= 128)
            {
                w.Write((byte)((u & 127) | 128));
                u >>= 7;
            }
            w.Write((byte)u);
        }

        private static void Signed(BinaryWriter w, long n)
        {
            Var(w, checked(n >= 0 ? 2 * n : -2 * n - 1));
        }

        private static void Block(BinaryWriter w, MotionPattern p)
        {
            int n = p.Time.Length, k = 0;
            if (n < 1 || n > MaxPoints || p.Duration > 60000 || p.Time[0] != 0)
                throw new InvalidDataException("Unsupported point count or duration");
            long scale = 1;
            foreach (double t in p.Time)
            {
                while (Math.Truncate(t * scale) != t * scale)
                {
                    if (++k > 50) throw new InvalidDataException("Unsupported timestamp precision");
                    scale <<= 1;
                }
            }
            w.Write((ushort)n);
            w.Write((byte)k);
            w.Write((byte)0);
            long prev = 0;
            double x = 0, y = 0;
            for (int i = 0; i < n; ++i)
            {
                double t = p.Time[i], a = p.X[i], b = p.Y[i];
                if (!(Math.Abs(a) <= 1000000 && Math.Abs(b) <= 1000000) || (i > 0 && t <= p.Time[i - 1]))
                    throw new InvalidDataException("Invalid coordinate or timestamp");
                long tick = checked((long)Math.Round(t * 10000.0));
                long exact = checked((long)(t * scale));
                long prediction = checked(tick / 10000 * scale +
                    (long)((ulong)(tick % 10000) * (ulong)scale / 10000));
                if (!Same(exact / (double)scale, t)) throw new InvalidDataException("Timestamp precision lost");
                Var(w, tick - prev);
                Signed(w, exact - prediction);
                prev = tick;

                int dx = (int)Math.Round(a - x), dy = (int)Math.Round(b - y);
                if (dx >= -3 && dx <= 3 && dy >= -3 && dy <= 28 && Same(x + dx, a) && Same(y + dy, b))
                    w.Write((byte)(((dx + 3) << 5) | (dy + 3)));
                else
                {
                    double mx = Math.Round((a - x) * 1e6), my = Math.Round((b - y) * 1e6);
                    if (Math.Abs(mx) <= Int32.MaxValue && Math.Abs(my) <= Int32.MaxValue &&
                        Same(x + mx / 1e6, a) && Same(y + my / 1e6, b))
                    {
                        w.Write((byte)254);
                        Signed(w, (long)mx);
                        Signed(w, (long)my);
                    }
                    else
                    {
                        w.Write((byte)255);
                        w.Write(a);
                        w.Write(b);
                    }
                }
                x = a;
                y = b;
            }
        }

        private static void Align(BinaryWriter writer)
        {
            while ((writer.BaseStream.Position & 3) != 0) writer.Write((byte)0);
        }

        private static bool Output(string path, byte[] data, bool check)
        {
            if (File.Exists(path))
            {
                byte[] old = File.ReadAllBytes(path);
                if (old.Length == data.Length)
                {
                    int i = 0;
                    while (i < data.Length && old[i] == data[i]) ++i;
                    if (i == data.Length) return false;
                }
            }
            if (check) throw new InvalidDataException("Out of date: " + path);
            string temp = path + ".tmp";
            File.WriteAllBytes(temp, data);
            if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
            return true;
        }

        private static int Main(string[] args)
        {
            bool check = args.Length == 2 && args[1] == "--check";
            if ((!check && args.Length != 1) || args[0] == "--check") {
                Console.Error.WriteLine("PackPatterns <pattern-folder> [--check]");
                return 2;
            }
            try
            {
                var culture = CultureInfo.InvariantCulture;
                string root = Path.GetFullPath(args[0]).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
                string[] files = Directory.GetFiles(root, "*.json", SearchOption.AllDirectories);
                Array.Sort(files, StringComparer.Ordinal);
                if (files.Length == 0 || files.Length > 65535) throw new InvalidDataException("Invalid library size");
                var csv = new StringBuilder();
                using (var memory = new MemoryStream())
                using (var w = new BinaryWriter(memory))
                {
                    int count = files.Length, longest = 0, total = 0;
                    int[] names = new int[count];
                    memory.Position = 32 + count * 16;
                    for (int i = 0; i < count; ++i)
                    {
                        files[i] = files[i].Substring(root.Length + 1).Replace('\\', '/');
                        byte[] path = Utf8.GetBytes(files[i]);
                        if (path.Length > 255 || files[i].IndexOfAny(new[]{'\n','\r','"'}) >= 0)
                            throw new InvalidDataException("Invalid path: " + files[i]);
                        names[i] = (int)memory.Position;
                        w.Write(path);
                        w.Write((byte)0);
                    }
                    Align(w);
                    int start = (int)memory.Position;
                    for (int i = 0; i < count; ++i)
                    {
                        int pos = (int)memory.Position;
                        MotionPattern p = MotionPattern.Parse(File.ReadAllText(Path.Combine(root, files[i]), Utf8));
                        if (p == null) throw new InvalidDataException("Empty pattern: " + files[i]);
                        try { Block(w, p); }
                        catch (Exception e) { throw new InvalidDataException(files[i] + ": " + e.Message, e); }
                        int end = (int)memory.Position;
                        uint crc = Crc(memory.GetBuffer(), pos, end);
                        memory.Position = 32 + 16 * i;
                        w.Write(names[i]); w.Write(pos); w.Write(end - pos); w.Write(crc);
                        memory.Position = end;
                        Align(w);
                        if (memory.Position > LibraryBytes) throw new InvalidDataException("Library exceeds 3264 KiB");
                        longest = Math.Max(longest, p.Time.Length);
                        total += p.Time.Length;
                        csv.AppendFormat(culture, "{0},\"{1}\",{2},{3:R},{4},{5:X8}\r\n",
                                         i, files[i], p.Time.Length, p.Duration, end - pos, crc);
                    }
                    uint version = Crc(memory.GetBuffer(), 32, start);
                    memory.Position = 0;
                    w.Write(Utf8.GetBytes("CAP1")); w.Write(count); w.Write((int)memory.Length);
                    w.Write(start); w.Write(version); w.Write(longest); w.Write(0); w.Write(0);
                    bool changed = Output("firmware/patterns/patterns.bin", memory.ToArray(), check);
                    if (changed) File.SetLastWriteTimeUtc("firmware/patterns/pattern_data.s", DateTime.UtcNow);
                    csv.Replace("\r\n", "," + version.ToString("X8", culture) + "\r\n");
                    csv.Insert(0, "\ufeffid,path,points,duration_ms,bytes,block_crc32,index_crc32\r\n");
                    Output("docs/pattern-index.csv", Utf8.GetBytes(csv.ToString()), check);
                    Console.WriteLine("CAP1 {0} files, {1} points, {2} bytes, index {3:X8}", count,total,memory.Length,version);
                }
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
        }
    }
}
