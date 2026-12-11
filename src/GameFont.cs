using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using BepInEx;

namespace DereliktVR
{
    // Loads the game's own UI pixel font (Resurrekt 6px) for the native waiting window, from
    // the player's installed copy of the game: the mod ships no game files. Unity is not
    // running yet when the window is shown, so the font is read straight from the game's
    // data: DERELIKT_Data/data.unity3d is a UnityFS bundle (LZ4HC blocks) holding the
    // serialized files, and a Font object stores its TrueType file as a plain byte array, so
    // a scan for an sfnt header whose name table says "Resurrekt 6px" finds it without
    // parsing Unity's object layout. The result is cached in BepInEx/cache/DereliktVR-font
    // and re-extracted only when the game's data changes. The font is installed privately to
    // this process (AddFontMemResourceEx), never system-wide.
    internal static class GameFont
    {
        public const string Face = "Resurrekt 6px";
        // The font is drawn on a 6-unit grid per em: em heights that are multiples of 6 px
        // land every font pixel on whole screen pixels.
        public const int GridPerEm = 6;

        static Task<bool> _load;

        public static void BeginLoad()
        {
            if (_load == null)
                _load = Task.Run(Load);
        }

        // True when the font is installed and usable under Face.
        public static bool WaitLoaded(int milliseconds)
        {
            try
            {
                return _load != null && _load.Wait(milliseconds) && _load.Result;
            }
            catch (Exception)
            {
                return false;
            }
        }

        static bool Load()
        {
            try
            {
                string dataDir = Path.Combine(Paths.GameRootPath, Path.GetFileNameWithoutExtension(Paths.ExecutablePath) + "_Data");
                string bundle = Path.Combine(dataDir, "data.unity3d");
                string cacheDir = Path.Combine(Paths.CachePath, "DereliktVR-font");
                string cached = Path.Combine(cacheDir, "Resurrekt-6px.ttf");
                string stampFile = cached + ".stamp";
                string stamp = Stamp(bundle, dataDir);

                byte[] ttf = null;
                if (File.Exists(cached) && File.Exists(stampFile) && File.ReadAllText(stampFile) == stamp)
                    ttf = File.ReadAllBytes(cached);

                if (ttf == null)
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    ttf = File.Exists(bundle) ? FromBundle(bundle) : FromLooseFiles(dataDir);
                    if (ttf == null)
                    {
                        Plugin.Log.LogInfo("The game's font " + Face + " was not found in its data; the waiting window uses Segoe UI.");
                        return false;
                    }

                    Directory.CreateDirectory(cacheDir);
                    File.WriteAllBytes(cached, ttf);
                    File.WriteAllText(stampFile, stamp);
                    Plugin.Log.LogInfo("Read the game's font " + Face + " from its data in " + clock.ElapsedMilliseconds + " ms.");
                }

                uint count = 0;
                IntPtr handle = AddFontMemResourceEx(ttf, (uint)ttf.Length, IntPtr.Zero, ref count);
                return handle != IntPtr.Zero && count > 0;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Could not load the game's font: " + ex.Message);
                return false;
            }
        }

        static string Stamp(string bundle, string dataDir)
        {
            var info = new FileInfo(File.Exists(bundle) ? bundle : Path.Combine(dataDir, "globalgamemanagers"));
            return info.Exists ? info.Length + ":" + info.LastWriteTimeUtc.Ticks : "none";
        }

        // A build without bundle compression keeps the serialized files loose.
        static byte[] FromLooseFiles(string dataDir)
        {
            if (!Directory.Exists(dataDir))
                return null;
            byte[] best = null;
            foreach (string path in Directory.GetFiles(dataDir))
            {
                string name = Path.GetFileName(path);
                if (name.EndsWith(".resS", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".resource", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(".dat", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!(name.EndsWith(".assets", StringComparison.OrdinalIgnoreCase) || name.StartsWith("level", StringComparison.OrdinalIgnoreCase)
                    || name == "globalgamemanagers"))
                    continue;
                best = Better(best, FindFont(File.ReadAllBytes(path)));
            }

            return best;
        }

        static byte[] FromBundle(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new BinaryReader(stream);

            if (ReadCString(reader) != "UnityFS")
                return null;
            uint version = BigU32(reader);
            ReadCString(reader); // "5.x.x"
            ReadCString(reader); // engine revision
            BigU64(reader); // total size
            int infoCompressed = (int)BigU32(reader);
            int infoSize = (int)BigU32(reader);
            uint flags = BigU32(reader);
            if (version >= 7)
                Align16(stream);

            byte[] infoRaw;
            if ((flags & 0x80) != 0)
            {
                // Block info at the end of the file.
                long back = stream.Position;
                stream.Position = stream.Length - infoCompressed;
                infoRaw = reader.ReadBytes(infoCompressed);
                stream.Position = back;
            }
            else
            {
                infoRaw = reader.ReadBytes(infoCompressed);
            }

            byte[] info = Decompress(infoRaw, infoSize, (int)(flags & 0x3F));
            if ((flags & 0x200) != 0)
                Align16(stream);
            long dataStart = stream.Position;

            int p = 16; // Uncompressed data hash.
            int blockCount = BigI32(info, ref p);
            var blocks = new Block[blockCount];
            long uncompressed = 0;
            long compressed = dataStart;
            for (int i = 0; i < blockCount; i++)
            {
                uint usize = (uint)BigI32(info, ref p);
                uint csize = (uint)BigI32(info, ref p);
                int blockFlags = (info[p] << 8) | info[p + 1];
                p += 2;
                blocks[i] = new Block { USize = (int)usize, CSize = (int)csize, Flags = blockFlags, UOffset = uncompressed, COffset = compressed };
                uncompressed += usize;
                compressed += csize;
            }

            int nodeCount = BigI32(info, ref p);
            var nodes = new List<(long Offset, long Size, string Name)>();
            for (int i = 0; i < nodeCount; i++)
            {
                long offset = BigI64(info, ref p);
                long size = BigI64(info, ref p);
                p += 4; // flags
                int end = Array.IndexOf(info, (byte)0, p);
                string name = Encoding.UTF8.GetString(info, p, end - p);
                p = end + 1;
                nodes.Add((offset, size, name));
            }

            byte[] best = null;
            int cachedIndex = -1;
            byte[] cachedBlock = null;
            foreach (var node in nodes)
            {
                // Streamed texture, mesh and audio data never holds a Font object.
                if (node.Name.EndsWith(".resS", StringComparison.OrdinalIgnoreCase) || node.Name.EndsWith(".resource", StringComparison.OrdinalIgnoreCase)
                    || node.Size <= 0 || node.Size > int.MaxValue)
                    continue;

                byte[] buffer = new byte[node.Size];
                long nodeEnd = node.Offset + node.Size;
                int first = FindBlock(blocks, node.Offset);
                for (int b = first; b >= 0 && b < blocks.Length && blocks[b].UOffset < nodeEnd; b++)
                {
                    if (b != cachedIndex)
                    {
                        stream.Position = blocks[b].COffset;
                        byte[] raw = reader.ReadBytes(blocks[b].CSize);
                        cachedBlock = Decompress(raw, blocks[b].USize, blocks[b].Flags & 0x3F);
                        cachedIndex = b;
                    }

                    long from = Math.Max(node.Offset, blocks[b].UOffset);
                    long to = Math.Min(nodeEnd, blocks[b].UOffset + blocks[b].USize);
                    Buffer.BlockCopy(cachedBlock, (int)(from - blocks[b].UOffset), buffer, (int)(from - node.Offset), (int)(to - from));
                }

                best = Better(best, FindFont(buffer));
            }

            return best;
        }

        struct Block
        {
            public int USize;
            public int CSize;
            public int Flags;
            public long UOffset;
            public long COffset;
        }

        static int FindBlock(Block[] blocks, long offset)
        {
            int lo = 0, hi = blocks.Length - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                if (offset < blocks[mid].UOffset)
                    hi = mid - 1;
                else if (offset >= blocks[mid].UOffset + blocks[mid].USize)
                    lo = mid + 1;
                else
                    return mid;
            }

            return -1;
        }

        // The game embeds two copies; keep the larger (more glyphs).
        static byte[] Better(byte[] a, byte[] b)
        {
            if (b == null)
                return a;
            return a == null || b.Length > a.Length ? b : a;
        }

        // A Font object's m_FontData is an int32 length followed by the TrueType file.
        static byte[] FindFont(byte[] data)
        {
            byte[] best = null;
            for (int i = 4; i + 12 < data.Length; i++)
            {
                if (data[i] != 0 || data[i + 1] != 1 || data[i + 2] != 0 || data[i + 3] != 0)
                    continue;
                int tables = (data[i + 4] << 8) | data[i + 5];
                if (tables < 5 || tables > 48)
                    continue;
                int length = BitConverter.ToInt32(data, i - 4);
                if (length < 1024 || length > 4 * 1024 * 1024 || i + length > data.Length)
                    continue;
                if (!IsFace(data, i, length, tables))
                    continue;
                byte[] font = new byte[length];
                Buffer.BlockCopy(data, i, font, 0, length);
                best = Better(best, font);
                i += length - 1;
            }

            return best;
        }

        static bool IsFace(byte[] d, int start, int length, int tables)
        {
            try
            {
                for (int t = 0; t < tables; t++)
                {
                    int entry = start + 12 + 16 * t;
                    if (entry + 16 > start + length)
                        return false;
                    if (d[entry] != (byte)'n' || d[entry + 1] != (byte)'a' || d[entry + 2] != (byte)'m' || d[entry + 3] != (byte)'e')
                        continue;
                    int table = start + BigI32At(d, entry + 8);
                    int count = BigU16At(d, table + 2);
                    int strings = table + BigU16At(d, table + 4);
                    for (int r = 0; r < count; r++)
                    {
                        int rec = table + 6 + 12 * r;
                        int platform = BigU16At(d, rec);
                        int nameId = BigU16At(d, rec + 6);
                        int len = BigU16At(d, rec + 8);
                        int off = strings + BigU16At(d, rec + 10);
                        if (nameId != 1 || off + len > start + length)
                            continue;
                        string family = platform == 0 || platform == 3
                            ? Encoding.BigEndianUnicode.GetString(d, off, len)
                            : Encoding.Latin1.GetString(d, off, len);
                        if (string.Equals(family.Trim(), Face, StringComparison.OrdinalIgnoreCase))
                            return true;
                    }

                    return false;
                }
            }
            catch (IndexOutOfRangeException)
            {
            }

            return false;
        }

        static byte[] Decompress(byte[] src, int size, int kind)
        {
            if (kind == 0)
                return src;
            if (kind != 2 && kind != 3)
                throw new NotSupportedException("bundle compression " + kind);
            return Lz4(src, size);
        }

        // LZ4 block format, as used by UnityFS for LZ4 and LZ4HC.
        static byte[] Lz4(byte[] src, int size)
        {
            byte[] dst = new byte[size];
            int s = 0, o = 0;
            while (s < src.Length)
            {
                int token = src[s++];
                int literal = token >> 4;
                if (literal == 15)
                {
                    int b;
                    do { b = src[s++]; literal += b; } while (b == 255);
                }

                Buffer.BlockCopy(src, s, dst, o, literal);
                s += literal;
                o += literal;
                if (s >= src.Length)
                    break;

                int offset = src[s] | (src[s + 1] << 8);
                s += 2;
                int match = token & 15;
                if (match == 15)
                {
                    int b;
                    do { b = src[s++]; match += b; } while (b == 255);
                }

                match += 4;
                int from = o - offset;
                if (from < 0)
                    throw new InvalidDataException("LZ4 offset out of range");
                for (int k = 0; k < match; k++)
                    dst[o++] = dst[from + k];
            }

            if (o != size)
                throw new InvalidDataException("LZ4 size mismatch");
            return dst;
        }

        static string ReadCString(BinaryReader reader)
        {
            var bytes = new List<byte>();
            byte b;
            while ((b = reader.ReadByte()) != 0)
                bytes.Add(b);
            return Encoding.ASCII.GetString(bytes.ToArray());
        }

        static void Align16(Stream stream)
        {
            stream.Position = (stream.Position + 15) & ~15L;
        }

        static uint BigU32(BinaryReader r)
        {
            byte[] b = r.ReadBytes(4);
            return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
        }

        static ulong BigU64(BinaryReader r)
        {
            return ((ulong)BigU32(r) << 32) | BigU32(r);
        }

        static int BigI32(byte[] d, ref int p)
        {
            int v = BigI32At(d, p);
            p += 4;
            return v;
        }

        static long BigI64(byte[] d, ref int p)
        {
            long hi = (uint)BigI32(d, ref p);
            long lo = (uint)BigI32(d, ref p);
            return (hi << 32) | lo;
        }

        static int BigI32At(byte[] d, int p)
        {
            return d[p] << 24 | d[p + 1] << 16 | d[p + 2] << 8 | d[p + 3];
        }

        static int BigU16At(byte[] d, int p)
        {
            return d[p] << 8 | d[p + 1];
        }

        [DllImport("gdi32.dll")]
        static extern IntPtr AddFontMemResourceEx(byte[] font, uint size, IntPtr reserved, ref uint fonts);
    }
}
