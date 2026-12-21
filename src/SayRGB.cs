// sayrgb: Lian Li HydroShift II LCD, TL LCD fans, wired and wireless controllers on Windows (WinUSB)
// Protokoll nach lian-li-linux (MIT, https://github.com/sgtaziz/lian-li-linux) und tinyuz (MIT).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace SayRGB
{
    static class Log
    {
        static readonly object L = new object();
        public static string FilePath;
        public static void W(string msg)
        {
            string line = DateTime.Now.ToString("HH:mm:ss.fff") + "  " + msg;
            lock (L)
            {
                try { Console.WriteLine(line); } catch { }
                if (FilePath != null)
                {
                    try
                    {
                        var fi = new FileInfo(FilePath);
                        if (fi.Exists && fi.Length > 2000000) fi.Delete();
                        File.AppendAllText(FilePath, line + Environment.NewLine);
                    }
                    catch { }
                }
            }
        }
    }

    // ------------------------------------------------------------------ WinUSB
    static class Native
    {
        public const uint DIGCF_PRESENT = 0x2, DIGCF_DEVICEINTERFACE = 0x10;
        [StructLayout(LayoutKind.Sequential)]
        public struct SP_DEVICE_INTERFACE_DATA { public uint cbSize; public Guid InterfaceClassGuid; public uint Flags; public IntPtr Reserved; }

        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr enumerator, IntPtr hwnd, uint flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid g, uint idx, ref SP_DEVICE_INTERFACE_DATA d);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA d, IntPtr detail, uint size, out uint req, IntPtr devinfo);
        [DllImport("setupapi.dll")]
        public static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);

        [DllImport("winusb.dll", SetLastError = true)]
        public static extern bool WinUsb_Initialize(SafeFileHandle h, out IntPtr ifh);
        [DllImport("winusb.dll", SetLastError = true)]
        public static extern bool WinUsb_Free(IntPtr ifh);
        [DllImport("winusb.dll", SetLastError = true)]
        public static extern bool WinUsb_WritePipe(IntPtr ifh, byte pipe, byte[] buf, uint len, out uint transferred, IntPtr ov);
        [DllImport("winusb.dll", SetLastError = true)]
        public static extern bool WinUsb_ReadPipe(IntPtr ifh, byte pipe, byte[] buf, uint len, out uint transferred, IntPtr ov);
        [DllImport("winusb.dll", SetLastError = true)]
        public static extern bool WinUsb_SetPipePolicy(IntPtr ifh, byte pipe, uint policy, uint len, ref uint value);
        [DllImport("winusb.dll", SetLastError = true)]
        public static extern bool WinUsb_ResetPipe(IntPtr ifh, byte pipe);
    }

    class UsbDev : IDisposable
    {
        public const byte EP_OUT = 0x01, EP_IN = 0x81;
        static readonly Guid[] Guids = {
            new Guid("88BAE032-5A81-49f0-BC3D-A4FF138216D6"),
            new Guid("1D4B2365-4749-48EA-B38A-7C6FDDDD7E26"),
            new Guid("A5DCBF10-6530-11D2-901F-00C04FB951ED"),
        };

        public readonly string Path;
        SafeFileHandle h;
        IntPtr w = IntPtr.Zero;
        uint curOutTo = 0, curInTo = 0;

        public static List<string> Find(ushort vid, ushort pid)
        {
            string key = string.Format("vid_{0:x4}&pid_{1:x4}", vid, pid);
            var found = new List<string>();
            foreach (Guid g0 in Guids)
            {
                Guid g = g0;
                IntPtr set = Native.SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, Native.DIGCF_PRESENT | Native.DIGCF_DEVICEINTERFACE);
                if (set == new IntPtr(-1)) continue;
                try
                {
                    for (uint i = 0; ; i++)
                    {
                        var d = new Native.SP_DEVICE_INTERFACE_DATA();
                        d.cbSize = (uint)Marshal.SizeOf(typeof(Native.SP_DEVICE_INTERFACE_DATA));
                        if (!Native.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref d)) break;
                        uint req;
                        Native.SetupDiGetDeviceInterfaceDetail(set, ref d, IntPtr.Zero, 0, out req, IntPtr.Zero);
                        if (req == 0) continue;
                        IntPtr buf = Marshal.AllocHGlobal((int)req);
                        try
                        {
                            Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                            if (!Native.SetupDiGetDeviceInterfaceDetail(set, ref d, buf, req, out req, IntPtr.Zero)) continue;
                            string p = Marshal.PtrToStringUni(new IntPtr(buf.ToInt64() + 4));
                            if (p != null && p.ToLowerInvariant().Contains(key))
                            {
                                bool dup = found.Any(x => SerialOf(x) == SerialOf(p));
                                if (!dup) found.Add(p);
                            }
                        }
                        finally { Marshal.FreeHGlobal(buf); }
                    }
                }
                finally { Native.SetupDiDestroyDeviceInfoList(set); }
            }
            found.Sort(StringComparer.OrdinalIgnoreCase);
            return found;
        }

        public static string SerialOf(string path)
        {
            // \\?\usb#vid_1cbe&pid_a018#48067b1556c24301#{guid}
            string[] parts = path.ToLowerInvariant().Split('#');
            return parts.Length >= 3 ? parts[1] + "#" + parts[2] : path.ToLowerInvariant();
        }

        public UsbDev(string path)
        {
            Path = path;
            h = Native.CreateFile(path, 0xC0000000, 0x3, IntPtr.Zero, 3, 0x40000080, IntPtr.Zero);
            if (h.IsInvalid) throw new IOException("Geraet laesst sich nicht oeffnen (Fehler " + Marshal.GetLastWin32Error() + "). Laeuft L-Connect noch?");
            if (!Native.WinUsb_Initialize(h, out w))
            {
                int e = Marshal.GetLastWin32Error();
                h.Dispose();
                throw new IOException("WinUsb_Initialize fehlgeschlagen (Fehler " + e + ")");
            }
        }

        void SetTimeout(byte pipe, int ms)
        {
            uint v = (uint)ms;
            if (pipe == EP_OUT) { if (curOutTo == v) return; curOutTo = v; }
            else { if (curInTo == v) return; curInTo = v; }
            Native.WinUsb_SetPipePolicy(w, pipe, 0x03, 4, ref v);
        }

        public void Write(byte[] data, int timeoutMs)
        {
            SetTimeout(EP_OUT, timeoutMs);
            uint n;
            if (!Native.WinUsb_WritePipe(w, EP_OUT, data, (uint)data.Length, out n, IntPtr.Zero))
                throw new IOException("USB-Schreibfehler " + Marshal.GetLastWin32Error());
            if (n != data.Length) throw new IOException("USB-Schreibvorgang unvollstaendig " + n + "/" + data.Length);
        }

        /// <returns>bytes read, or -1 on timeout/error</returns>
        public int Read(byte[] buf, int timeoutMs)
        {
            SetTimeout(EP_IN, timeoutMs);
            uint n;
            if (!Native.WinUsb_ReadPipe(w, EP_IN, buf, (uint)buf.Length, out n, IntPtr.Zero)) return -1;
            return (int)n;
        }

        public void Flush()
        {
            byte[] b = new byte[512];
            for (int i = 0; i < 4; i++) if (Read(b, 15) <= 0) break;
        }

        public void ResetPipes()
        {
            Native.WinUsb_ResetPipe(w, EP_OUT);
            Native.WinUsb_ResetPipe(w, EP_IN);
        }

        public void Dispose()
        {
            if (w != IntPtr.Zero) { Native.WinUsb_Free(w); w = IntPtr.Zero; }
            if (h != null) { h.Dispose(); h = null; }
        }
    }

    // ------------------------------------------------------------------ helpers
    static class B
    {
        public static byte[] BE32(uint v) { return new byte[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v }; }
        public static byte[] BE16(ushort v) { return new byte[] { (byte)(v >> 8), (byte)v }; }
        public static byte[] Cat(params byte[][] a)
        {
            var r = new byte[a.Sum(x => x.Length)];
            int o = 0;
            foreach (var x in a) { Buffer.BlockCopy(x, 0, r, o, x.Length); o += x.Length; }
            return r;
        }
        public static string Hex(byte[] b, int n)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < Math.Min(n, b.Length); i++) sb.Append(b[i].ToString("x2")).Append(' ');
            return sb.ToString();
        }
    }

    /// DES-CBC verschluesselte 512-Byte-Befehlskoepfe (VID 0x1CBE).
    class PacketBuilder
    {
        static readonly byte[] Key = Encoding.ASCII.GetBytes("slv3tuzx");
        readonly Stopwatch sw = Stopwatch.StartNew();
        uint last;

        public byte[] Build(byte cmd, byte[] p)
        {
            var plain = new byte[500];
            plain[0] = cmd; plain[2] = 0x1A; plain[3] = 0x6D;
            uint ts = (uint)sw.ElapsedMilliseconds;
            if (ts <= last) ts = last + 1;
            last = ts;
            Buffer.BlockCopy(BitConverter.GetBytes(ts), 0, plain, 4, 4);
            if (p != null) Buffer.BlockCopy(p, 0, plain, 8, Math.Min(p.Length, 492));
            byte[] enc;
            using (var des = DES.Create())
            {
                des.Mode = CipherMode.CBC; des.Padding = PaddingMode.PKCS7;
                des.Key = Key; des.IV = Key;
                using (var t = des.CreateEncryptor()) enc = t.TransformFinalBlock(plain, 0, 500);
            }
            var outp = new byte[512];
            Buffer.BlockCopy(enc, 0, outp, 0, 504);
            outp[510] = 0xa1; outp[511] = 0x1a;
            return outp;
        }
    }

    /// tinyuz-Encoder (nur Literale, gueltiger Strom fuer tuz_decompress)
    static class Tuz
    {
        public static byte[] Compress(byte[] data)
        {
            var code = new List<byte>();
            for (int i = 0; i < 4; i++) code.Add(0); // Woerterbuchgroesse, wird am Ende eingetragen
            int maxDist = 1;
            int typesIndex = 0, typeCount = 0;
            bool haveDataBack = false;
            Action<int> outType = bit =>
            {
                if (typeCount == 0) { typesIndex = code.Count; code.Add(0); }
                code[typesIndex] = (byte)(code[typesIndex] | (bit << typeCount));
                typeCount++;
                if (typeCount == 8) typeCount = 0;
            };
            Action<int, int> outLen = (v, packBit) =>
            {
                int count = 1, vv = v;
                while (true) { int m = 1 << (count * packBit); if (vv < m) break; vv -= m; count++; }
                int c = count;
                while (c-- > 0)
                {
                    for (int i = 0; i < packBit; i++) outType((vv >> (c * packBit + i)) & 1);
                    outType(c > 0 ? 1 : 0);
                }
            };
            Action<int> outDictPos = pos =>
            {
                int isOutLen = pos >= 128 ? 1 : 0;
                if (isOutLen == 1) pos -= 128;
                code.Add((byte)((pos & 127) | (isOutLen << 7)));
                if (isOutLen == 1) outLen(pos >> 7, 2);
            };
            const int Window = 4096, BigPos = (1 << 11) + (1 << 9) + (1 << 7) - 1;
            int p = 0;
            while (p < data.Length)
            {
                // laengste Wiederholung im Fenster suchen (gierig)
                int bestLen = 0, bestDist = 0;
                int maxLen = Math.Min(data.Length - p, 60000);
                for (int dist = 1; dist <= Math.Min(Window, p); dist++)
                {
                    int s = p - dist, l = 0;
                    while (l < maxLen && data[s + l] == data[p + l]) l++;
                    if (l > bestLen) { bestLen = l; bestDist = dist; if (l == maxLen) break; }
                }
                int minLen = bestDist > BigPos ? 4 : 3;
                if (bestLen >= minLen)
                {
                    outType(0);
                    int len = bestLen - 2;
                    if (bestDist > BigPos) len--;
                    outLen(len, 1);
                    if (haveDataBack) outType(0); // nicht "gleiche Position wie zuletzt"
                    outDictPos(bestDist);
                    if (bestDist > maxDist) maxDist = bestDist;
                    haveDataBack = false;
                    p += bestLen;
                }
                else
                {
                    outType(1); code.Add(data[p++]); haveDataBack = true;
                }
            }
            // stream end ctrl
            outType(0);
            outLen(3, 1);
            if (haveDataBack) outType(0);
            code.Add(0);
            for (int i = 0; i < 4; i++) code[i] = (byte)(maxDist >> (8 * i));
            return code.ToArray();
        }

        /// Referenz-Dekoder zum Selbsttest (Port von tuz_decompress_mem)
        public static byte[] Decompress(byte[] inp)
        {
            int pos = 4; int types = 0, tcount = 0;
            var outp = new List<byte>();
            Func<int, int> lowbits = bc =>
            {
                int count = tcount, result = types;
                if (count >= bc) { tcount = count - bc; types = result >> bc; return result; }
                int v = inp[pos++]; bc -= count; tcount = 8 - bc; types = v >> bc; return result | (v << count);
            };
            Func<int, int> unpackLen = rb =>
            {
                int v = 0;
                for (;;)
                {
                    int lb = lowbits(rb);
                    v = (v << (rb - 1)) + (lb & ((1 << (rb - 1)) - 1));
                    if ((lb & (1 << (rb - 1))) == 0) return v;
                    v += 1;
                }
            };
            int dictBack = 1; bool haveBack = false;
            for (;;)
            {
                if ((lowbits(1) & 1) == 0)
                {
                    int len = unpackLen(2); int dpos;
                    if (haveBack && (lowbits(1) & 1) != 0) dpos = dictBack;
                    else
                    {
                        dpos = inp[pos++];
                        if (dpos >= 128) dpos = ((dpos & 127) | (unpackLen(3) << 7)) + 128;
                        if (dpos > ((1 << 11) + (1 << 9) + (1 << 7) - 1)) len++;
                    }
                    haveBack = false;
                    if (dpos != 0)
                    {
                        int l = len + 2; dictBack = dpos; int s = outp.Count - dpos;
                        while (l-- > 0) outp.Add(outp[s++]);
                    }
                    else
                    {
                        dictBack = 1; tcount = 0;
                        if (len == 3) return outp.ToArray();
                        if (len != 2) throw new Exception("tuz ctrl " + len);
                    }
                }
                else { haveBack = true; outp.Add(inp[pos++]); }
            }
        }
    }

    static class Img
    {
        public static byte[] TransparentPng(int w, int h)
        {
            using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            using (var ms = new MemoryStream())
            {
                using (var g = Graphics.FromImage(bmp)) g.Clear(Color.Transparent);
                bmp.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
        }
        /// Temperatur-Ebene: transparentes PNG, Zahl mittig, kleines Label darunter.
        public static Bitmap Decode(byte[] jpg)
        {
            using (var ms = new MemoryStream(jpg)) using (var src = new Bitmap(ms))
                return src.Clone(new Rectangle(0, 0, src.Width, src.Height), PixelFormat.Format24bppRgb);
        }

        /// Mittig vergroessern (zoom > 1 schneidet den Rand ab) und optional drehen.
        public static byte[] Transform(byte[] jpg, double zoom, RotateFlipType rf)
        {
            using (var src = Decode(jpg))
            {
                Bitmap outBmp = src;
                if (Math.Abs(zoom - 1) > 0.001)
                {
                    outBmp = new Bitmap(src.Width, src.Height, PixelFormat.Format24bppRgb);
                    using (var g = Graphics.FromImage(outBmp))
                    {
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                        float w = (float)(src.Width / zoom), h = (float)(src.Height / zoom);
                        g.DrawImage(src, new RectangleF(0, 0, src.Width, src.Height), new RectangleF((src.Width - w) / 2, (src.Height - h) / 2, w, h), GraphicsUnit.Pixel);
                    }
                }
                try
                {
                    if (rf != RotateFlipType.RotateNoneFlipNone) outBmp.RotateFlip(rf);
                    return EncodeJpeg(outBmp, 90);
                }
                finally { if (outBmp != src) outBmp.Dispose(); }
            }
        }

        static ImageCodecInfo jpegCodec;
        public static byte[] EncodeJpeg(Bitmap bmp, long quality)
        {
            if (jpegCodec == null) jpegCodec = ImageCodecInfo.GetImageEncoders().First(e => e.FormatID == ImageFormat.Jpeg.Guid);
            var ps = new EncoderParameters(1);
            ps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
            using (var ms = new MemoryStream()) { bmp.Save(ms, jpegCodec, ps); return ms.ToArray(); }
        }

        /// x = x*(1-alpha) + y*alpha (beide 24bpp, gleiche Groesse)
        public static void Blend(Bitmap x, Bitmap y, double alpha)
        {
            var r = new Rectangle(0, 0, x.Width, x.Height);
            var dx = x.LockBits(r, ImageLockMode.ReadWrite, PixelFormat.Format24bppRgb);
            var dy = y.LockBits(r, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            int len = dx.Stride * x.Height;
            var bx = new byte[len]; var by = new byte[len];
            Marshal.Copy(dx.Scan0, bx, 0, len); Marshal.Copy(dy.Scan0, by, 0, len);
            int w = (int)(alpha * 256);
            for (int i = 0; i < len; i++) bx[i] = (byte)((bx[i] * (256 - w) + by[i] * w) >> 8);
            Marshal.Copy(bx, 0, dx.Scan0, len);
            x.UnlockBits(dx); y.UnlockBits(dy);
        }

        /// Eigene Schrift (auch OTF mit CFF-Umrissen, die GDI+ nicht kann), wird per WPF gezeichnet.
        public static string FontPath;
        public static double TempHeight = 0.30, TempWidth = 0.62, TempBold = 0; // Bold = Konturbreite relativ zur Displaygroesse
        static readonly Dictionary<string, Bitmap> textCache = new Dictionary<string, Bitmap>();

        /// Text mit FontPath als transparentes Bild (size x size), optisch zentriert.
        /// Hoehe der Ziffern = heightFrac * size, Breite hoechstens widthFrac * size.
        public static Bitmap RenderFontText(string text, int size, double heightFrac, double widthFrac, Color color, bool shadow)
        {
            string key = text + "|" + size + "|" + heightFrac + "|" + widthFrac + "|" + TempBold + "|" + color.ToArgb() + "|" + shadow;
            lock (textCache)
            {
                Bitmap cached;
                if (textCache.TryGetValue(key, out cached)) return cached;
            }
            Bitmap result = null; Exception err = null;
            var th = new Thread(() =>
            {
                try
                {
                    var gt = new System.Windows.Media.GlyphTypeface(new Uri(FontPath));
                    var idx = new List<ushort>(); var adv = new List<double>();
                    const double em = 100;
                    foreach (char ch in text)
                    {
                        ushort gi;
                        if (!gt.CharacterToGlyphMap.TryGetValue(ch, out gi)) continue;
                        idx.Add(gi); adv.Add(gt.AdvanceWidths[gi] * em);
                    }
                    if (idx.Count == 0) throw new Exception("Schrift hat keine Zeichen fuer '" + text + "'");
#pragma warning disable 618
                    var run = new System.Windows.Media.GlyphRun(gt, 0, false, em, idx, new System.Windows.Point(0, 0), adv, null, null, null, null, null, null);
#pragma warning restore 618
                    var geo = run.BuildGeometry();
                    var bb = geo.Bounds;
                    double scale = Math.Min(heightFrac * size / bb.Height, widthFrac * size / bb.Width);
                    // Kontur in Schriftfarbe macht die Ziffern dicker (Breite in Bildpunkten -> in Schrift-Einheiten)
                    System.Windows.Media.Pen boldPen = null;
                    if (TempBold > 0)
                        boldPen = new System.Windows.Media.Pen(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(color.A, color.R, color.G, color.B)), TempBold * size / scale) { LineJoin = System.Windows.Media.PenLineJoin.Round };
                    double ox = size / 2.0 - (bb.X + bb.Width / 2) * scale, oy = size / 2.0 - (bb.Y + bb.Height / 2) * scale;
                    var dv = new System.Windows.Media.DrawingVisual();
                    using (var dc = dv.RenderOpen())
                    {
                        if (shadow)
                        {
                            dc.PushTransform(new System.Windows.Media.MatrixTransform(scale, 0, 0, scale, ox + size * 0.008, oy + size * 0.008));
                            dc.DrawGeometry(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(200, 0, 0, 0)), null, geo);
                            dc.Pop();
                        }
                        dc.PushTransform(new System.Windows.Media.MatrixTransform(scale, 0, 0, scale, ox, oy));
                        dc.DrawGeometry(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(color.A, color.R, color.G, color.B)), boldPen, geo);
                        dc.Pop();
                    }
                    var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(size, size, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    rtb.Render(dv);
                    var px = new byte[size * size * 4];
                    rtb.CopyPixels(px, size * 4, 0);
                    var bmp = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
                    var bd = bmp.LockBits(new Rectangle(0, 0, size, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                    for (int y = 0; y < size; y++) Marshal.Copy(px, y * size * 4, bd.Scan0 + y * bd.Stride, size * 4);
                    bmp.UnlockBits(bd);
                    result = bmp;
                }
                catch (Exception e) { err = e; }
            });
            th.SetApartmentState(ApartmentState.STA);
            th.Start(); th.Join();
            if (err != null) throw err;
            lock (textCache) { if (textCache.Count > 200) textCache.Clear(); textCache[key] = result; }
            return result;
        }

        /// One reading for the pump: big number a bit above center, small label (CPU, GPU, WATER) below, moved sideways by dx for the swipe.
        public static void DrawReading(Graphics g, int size, string kind, int temp, float dx)
        {
            var col = Color.FromArgb(17, 17, 17);
            string label = kind == "cpu" ? "CPU" : kind == "gpu" ? "GPU" : "WATER";
            string num = temp > 0 ? temp.ToString() : "?";
            float up = size * 0.05f;
            if (FontPath != null)
            {
                try
                {
                    g.DrawImage(RenderFontText(num, size, TempHeight, TempWidth, col, false), dx, -up, size, size);
                    Bitmap lb = null;
                    double bold = TempBold; TempBold = 0;   // the small label stays crisp without the outline
                    try { lb = RenderFontText(label, size, 0.065, 0.30, col, false); } catch (Exception) { }
                    finally { TempBold = bold; }
                    float ly = (float)(size * (TempHeight / 2 + 0.075)) - up;
                    if (lb != null) { g.DrawImage(lb, dx, ly, size, size); return; }
                    DrawLabel(g, size, label, dx, size / 2f + ly, col);
                    return;
                }
                catch (Exception e) { Log.W("Schrift: " + e.Message + ", nehme Segoe UI"); FontPath = null; }
            }
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            using (var big = new Font("Segoe UI", size * 0.36f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var br = new SolidBrush(col))
                g.DrawString(num, big, br, size / 2f + dx, size / 2f - up, sf);
            DrawLabel(g, size, label, dx, size / 2f + size * 0.17f, col);
        }

        static void DrawLabel(Graphics g, int size, string label, float dx, float cy, Color col)
        {
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            using (var f = new Font("Segoe UI", size * 0.055f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var br = new SolidBrush(col))
                g.DrawString(label, f, br, size / 2f + dx, cy, sf);
        }

        /// Temperatur gross mittig zeichnen.
        public static void DrawTemp(Graphics g, int size, int temp, Color color, bool shadow)
        {
            if (FontPath != null)
            {
                try { g.DrawImage(RenderFontText(temp.ToString(), size, TempHeight, TempWidth, color, shadow), 0, 0, size, size); return; }
                catch (Exception e) { Log.W("Schrift: " + e.Message + ", nehme Segoe UI"); FontPath = null; }
            }
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            float c = size / 2f;
            string t = temp.ToString();
            using (var big = new Font("Segoe UI", size * 0.40f, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                if (shadow) using (var sb = new SolidBrush(Color.FromArgb(200, 0, 0, 0))) g.DrawString(t, big, sb, c + 4, c + 4, sf);
                using (var br = new SolidBrush(color)) g.DrawString(t, big, br, c, c, sf);
            }
        }

        public static byte[] TempOverlay(int size, int temp, string label)
        {
            using (var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    float cx = size / 2f, cy = size / 2f;
                    using (var big = new Font("Segoe UI", size * 0.25f, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var small = new Font("Segoe UI", size * 0.045f, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var shadow = new SolidBrush(Color.FromArgb(200, 0, 0, 0)))
                    {
                        string t = temp + "°";
                        float ty = string.IsNullOrEmpty(label) ? cy : cy - size * 0.02f;
                        g.DrawString(t, big, shadow, cx + 4, ty + 4, sf);
                        g.DrawString(t, big, Brushes.White, cx, ty, sf);
                        if (!string.IsNullOrEmpty(label))
                        {
                            g.DrawString(label, small, shadow, cx + 2, cy + size * 0.12f + 2, sf);
                            using (var grey = new SolidBrush(Color.FromArgb(230, 200, 200, 200)))
                                g.DrawString(label, small, grey, cx, cy + size * 0.12f, sf);
                        }
                    }
                }
                using (var ms = new MemoryStream()) { bmp.Save(ms, ImageFormat.Png); return ms.ToArray(); }
            }
        }

        public static byte[] SolidJpeg(int w, int h, Color c, long quality)
        {
            using (var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(bmp)) g.Clear(c);
                return Jpeg(bmp, quality);
            }
        }
        public static byte[] Jpeg(Bitmap bmp, long quality)
        {
            var enc = ImageCodecInfo.GetImageEncoders().First(e => e.FormatID == ImageFormat.Jpeg.Guid);
            var ps = new EncoderParameters(1);
            ps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
            using (var ms = new MemoryStream()) { bmp.Save(ms, enc, ps); return ms.ToArray(); }
        }
        public static byte[] LoadAsJpeg(string file, int size, long quality)
        {
            using (var src = Image.FromFile(file))
            using (var bmp = new Bitmap(size, size, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Black);
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    double s = Math.Max((double)size / src.Width, (double)size / src.Height);
                    int dw = (int)Math.Round(src.Width * s), dh = (int)Math.Round(src.Height * s);
                    g.DrawImage(src, (size - dw) / 2, (size - dh) / 2, dw, dh);
                }
                return Jpeg(bmp, quality);
            }
        }
    }

    // ------------------------------------------------------------------ LCD (HydroShift II / TL Flex)
    class Lcd : IDisposable
    {
        public readonly string Path;
        public readonly bool H2;
        public readonly int Size;
        public readonly string Name;
        UsbDev d;
        PacketBuilder pk = new PacketBuilder();
        readonly byte[] rbuf = new byte[512];
        public string Firmware;

        public Lcd(string path, bool h2, string name)
        {
            Path = path; H2 = h2; Size = h2 ? 480 : 400; Name = name;
            d = new UsbDev(path);
        }

        public void Dispose() { if (d != null) { d.Dispose(); d = null; } }

        public void Reopen()
        {
            Dispose();
            Thread.Sleep(150);
            d = new UsbDev(Path);
            pk = new PacketBuilder();
        }

        byte[] Exchange(byte[] pkt, int readTimeout)
        {
            d.Write(pkt, 2000);
            int n = d.Read(rbuf, readTimeout);
            d.Flush();
            if (n <= 0) return null;
            var r = new byte[n];
            Buffer.BlockCopy(rbuf, 0, r, 0, n);
            return r;
        }

        static bool ValidFirmware(byte[] r)
        {
            if (r == null || r.Length < 9 || r[0] != 0x0A) return false;
            int end = 8;
            while (end < Math.Min(40, r.Length) && r[end] != 0) end++;
            if (end == 8) return false;
            for (int i = 8; i < end; i++) if (r[i] < 0x20 || r[i] > 0x7E) return false;
            return true;
        }

        public string GetVer(int timeout = 2000)
        {
            var r = Exchange(pk.Build(0x0A, null), timeout);
            if (!ValidFirmware(r)) return null;
            int end = 8;
            while (end < Math.Min(40, r.Length) && r[end] != 0) end++;
            Firmware = Encoding.ASCII.GetString(r, 8, end - 8);
            return Firmware;
        }

        public void StopPlay()
        {
            d.Write(pk.Build(0x7B, null), 2000);
            d.Read(rbuf, 2000);
            d.Flush();
            Thread.Sleep(150);
        }

        void SetFrameRate(byte fps) { Exchange(pk.Build(0x0F, new[] { fps }), 2000); }

        void SyncClock(byte mode)
        {
            var n = DateTime.Now;
            Exchange(pk.Build(0x33, new byte[] { (byte)(n.Year >> 8), (byte)n.Year, (byte)n.Month, (byte)n.Day, (byte)n.Hour, (byte)n.Minute, (byte)n.Second, mode }), 2000);
        }

        void StopClock() { Exchange(pk.Build(0x34, new byte[] { 0 }), 2000); }

        /// Telemetrie der HydroShift II (0xFA): Wassertemperatur, Pumpen- und Luefter-RPM.
        public int? GetCoolant(out int pumpRpm)
        {
            pumpRpm = 0;
            if (!H2) return null;
            d.Write(pk.Build(0xFA, null), 2000);
            for (int i = 0; i < 3; i++)
            {
                int n = d.Read(rbuf, 300);
                if (n <= 0) break;
                if (rbuf[0] == 0xFA && n >= 32)
                {
                    pumpRpm = rbuf[20] << 8 | rbuf[21];
                    d.Flush();
                    return rbuf[13];
                }
            }
            d.Flush();
            return null;
        }

        /// Transparente PNG-Ebene ueber dem Video (Text, Anzeigen).
        public void SendOverlayPng(byte[] png)
        {
            d.Write(B.Cat(pk.Build(0x66, B.BE32((uint)png.Length)), png), 2000);
            for (int i = 0; i < 2; i++) { int n = d.Read(rbuf, 300); if (n <= 0 || rbuf[0] == 0x66) break; }
        }

        public void SetBrightness(int b) { Exchange(pk.Build(0x0E, new[] { (byte)Math.Max(0, Math.Min(100, b)) }), 2000); }

        void ClearLayers()
        {
            var png = Img.TransparentPng(Size, Size);
            Exchange(B.Cat(pk.Build(0x66, B.BE32((uint)png.Length)), png), 2000);
            var jpg = Img.SolidJpeg(Size, Size, Color.Black, 85);
            Exchange(B.Cat(pk.Build(0x65, B.BE32((uint)jpg.Length)), jpg), 2000);
        }

        void OpenFlexLayers()
        {
            var png = Img.TransparentPng(Size, Size);
            var jpg = Img.SolidJpeg(Size, Size, Color.Black, 95);
            var l3 = Img.TransparentPng(360, 360);
            var l3p = B.Cat(B.BE32((uint)l3.Length), B.BE16(0), B.BE16(0));
            d.Write(B.Cat(pk.Build(0x66, B.BE32((uint)png.Length)), png), 2000);
            d.Write(B.Cat(pk.Build(0x65, B.BE32((uint)jpg.Length)), jpg), 2000);
            d.Write(B.Cat(pk.Build(0x67, l3p), l3), 2000);
            for (int i = 0; i < 2; i++) if (d.Read(rbuf, 2000) <= 0) break;
            d.Flush();
        }

        public void Init()
        {
            d.Flush();
            if (H2)
            {
                StopPlay();
                GetVer();
                SetFrameRate(30);
                SyncClock(2);
                StopClock();
                ClearLayers();
            }
            else
            {
                GetVer();
                OpenFlexLayers();
            }
            Log.W(Name + ": bereit (Firmware " + (Firmware ?? "?") + ")");
        }

        int? QueryLevel()
        {
            d.Write(pk.Build(0x7A, null), 2000);
            int? level = null;
            for (int i = 0; i < 3; i++)
            {
                int n = d.Read(rbuf, 2000);
                if (n <= 0) break;
                if (rbuf[0] == 0x66 || rbuf[0] == 0x0F) continue;
                if (n > 8 && rbuf[0] != 0xFA && rbuf[0] != 0xFB && rbuf[0] != 0xFC) level = rbuf[8];
                break;
            }
            d.Flush();
            return level;
        }

        public void SendJpeg(byte[] jpg)
        {
            var r = Exchange(B.Cat(pk.Build(0x65, B.BE32((uint)jpg.Length)), jpg), 2000);
            if (r != null && r.Length > 8 && r[0] != 0x66 && r[0] != 0x0F && r[8] > 3)
            {
                for (int i = 0; ; i++)
                {
                    int? lv = QueryLevel();
                    if (lv == null || lv.Value <= 2) break;
                    if (i >= 60) throw new IOException("Puffer leert sich nicht (Display haengt)");
                    Thread.Sleep(50);
                }
            }
        }

        /// HydroShift-II-Pumpenring (24 LEDs) auf eine Farbe setzen.
        public bool SetRingColor(byte r, byte g, byte b)
        {
            var raw = new byte[24 * 3];
            for (int i = 0; i < 24; i++) { raw[i * 3] = r; raw[i * 3 + 1] = g; raw[i * 3 + 2] = b; }
            return SetRingFrames(raw, 1, 20);
        }

        /// Animation fuer den Pumpenring: raw = frames * 24 * RGB, Firmware spielt sie in Schleife.
        /// Das Panel verstummt nach dem Paket; danach Handle neu oeffnen und per GetVer wecken.
        public bool SetRingFrames(byte[] raw, int frames, byte intervalTicks)
        {
            if (!H2) return false;
            var comp = Tuz.Compress(raw);
            var payload = B.Cat(comp, B.BE16((ushort)frames), new byte[] { intervalTicks, 24 });
            var hdr = pk.Build(0xFC, B.Cat(new byte[4], B.BE32((uint)payload.Length)));
            // preamble
            d.Write(pk.Build(0x7B, null), 2000); d.Read(rbuf, 100);
            d.Write(pk.Build(0x34, new byte[] { 0 }), 2000); d.Read(rbuf, 100);
            d.Write(B.Cat(hdr, payload), 2000); d.Read(rbuf, 100);
            // reopen + wake
            var sw = Stopwatch.StartNew();
            Reopen();
            d.Flush();
            while (sw.ElapsedMilliseconds < 10000)
            {
                d.Write(pk.Build(0x0A, null), 2000);
                int n = d.Read(rbuf, 500);
                if (n > 0)
                {
                    var rr = new byte[n]; Buffer.BlockCopy(rbuf, 0, rr, 0, n);
                    if (ValidFirmware(rr)) { d.Flush(); Log.W(Name + ": Pumpenring gesetzt, Panel wieder wach nach " + sw.ElapsedMilliseconds + " ms"); return true; }
                }
                Thread.Sleep(250);
            }
            Log.W(Name + ": Pumpenring gesendet, Panel antwortet aber nicht mehr (ggf. Strom aus/an)");
            return false;
        }
    }

    // ------------------------------------------------------------------ TL Flex Lueftercontroller (43A8:0102)
    class Receiver : IDisposable
    {
        UsbDev d;
        readonly byte[] rx = new byte[64];
        public int FanCount = 0;
        public bool RightAttach;
        public string GroupMac = "";
        public byte[] FanTypes = new byte[4];

        public Receiver(string path) { d = new UsbDev(path); }
        public void Dispose() { if (d != null) { d.Dispose(); d = null; } }

        byte[] SR(byte[] tx, int timeout = 1000)
        {
            d.Write(tx, 1000);
            int n = d.Read(rx, timeout);
            if (n <= 0) throw new IOException("Controller antwortet nicht");
            var r = new byte[n]; Buffer.BlockCopy(rx, 0, r, 0, n);
            return r;
        }

        public void GetInfo()
        {
            var tx = new byte[64]; tx[0] = 0x12;
            var r = SR(tx);
            if (r[0] != 0x12 || r.Length < 42) throw new IOException("Unerwartete Antwort " + B.Hex(r, 16));
            int raw = r[20];
            if (raw >= 10) { FanCount = Math.Min(4, raw - 10); RightAttach = true; } else FanCount = Math.Min(4, raw);
            Buffer.BlockCopy(r, 25, FanTypes, 0, 4);
            var rpm = new List<string>();
            for (int i = 0; i < 4; i++) rpm.Add(((r[29 + i * 2] & 0x0F) << 8 | r[30 + i * 2]).ToString());
            GroupMac = string.Join(":", r.Skip(1).Take(6).Select(x => x.ToString("x2")));
            Log.W("Luefter-Controller: Gruppen-MAC " +string.Join(":", r.Skip(1).Take(6).Select(x => x.ToString("x2"))) + ", Master " + string.Join(":", r.Skip(7).Take(6).Select(x => x.ToString("x2"))) + ", Kanal " + r[13] + ", Typ " + r[19]);
            Log.W("Luefter-Controller: " + FanCount + " Luefter, Typen " + B.Hex(FanTypes, 4) + ", RPM " + string.Join("/", rpm) + ", PWM " + B.Hex(r.Skip(37).Take(4).ToArray(), 4));
        }

        void Ack(byte expect)
        {
            int n = d.Read(rx, 1000);
            if (n <= 0) throw new IOException("Kein ACK fuer 0x" + expect.ToString("x2"));
            if (rx[0] != expect) throw new IOException("ACK 0x" + rx[0].ToString("x2") + " statt 0x" + expect.ToString("x2"));
        }

        /// Alle Luefter-LEDs auf eine Farbe (wird im Controller gespeichert).
        public void SetColor(byte r, byte g, byte b)
        {
            if (FanCount <= 0) GetInfo();
            int leds = FanCount * 26;
            var raw = new byte[leds * 3];
            for (int i = 0; i < leds; i++) { raw[i * 3] = r; raw[i * 3 + 1] = g; raw[i * 3 + 2] = b; }
            SetFrames(raw, 1, 32);
        }

        /// Animation (frames * FanCount*26 LEDs * RGB) hochladen; Controller spielt sie in Schleife und speichert sie.
        public void SetFrames(byte[] raw, int frames, ushort intervalTicks)
        {
            if (FanCount <= 0) GetInfo();
            int leds = FanCount * 26;
            if (raw.Length != frames * leds * 3) throw new ArgumentException("Falsche Animationsgroesse");
            var comp = Tuz.Compress(raw);
            if (comp.Length > 12288) throw new IOException("Animation zu gross fuer den Controller (" + comp.Length + " Bytes)");
            uint effect = (uint)new Random().Next(2, 60000);
            var hdr = new byte[64];
            hdr[0] = 0x18;
            Buffer.BlockCopy(B.BE32(effect), 0, hdr, 16, 4);
            Buffer.BlockCopy(B.BE32((uint)comp.Length), 0, hdr, 22, 4);
            Buffer.BlockCopy(B.BE16((ushort)frames), 0, hdr, 27, 2);
            hdr[29] = (byte)leds;
            Buffer.BlockCopy(B.BE16(intervalTicks), 0, hdr, 34, 2); // 1 Tick = 0,625 ms
            d.Write(hdr, 1000); Ack(0x18);
            byte idx = 1;
            for (int off = 0; off < comp.Length; off += 60)
            {
                var p = new byte[64]; p[0] = 0x18; p[1] = idx++;
                int c = Math.Min(60, comp.Length - off);
                Buffer.BlockCopy(comp, off, p, 4, c);
                d.Write(p, 1000); Ack(0x18);
            }
            var apply = new byte[64]; apply[0] = 0x19;
            d.Write(apply, 1000); Ack(0x19);
            Log.W("Luefter-Controller: " + frames + " Bild(er) fuer " + leds + " LEDs gespeichert (" + comp.Length + " Bytes)");
        }
    }

    // ------------------------------------------------------------------ Funk (SL-Dongles 0416:8040 TX / 0416:8041 RX)
    class WirelessDevice
    {
        public byte[] Mac = new byte[6], MasterMac = new byte[6];
        public byte Channel, RxType, DeviceType, FanCount, CmdSeq;
        public byte[] FanTypes = new byte[4], EffectIndex = new byte[4];
        public bool SyncMb;
        public int Coolant, Rpm;
        public byte[] Pwm = new byte[4];   // current duty per fan slot, 0..255
        public bool IsAio { get { return DeviceType == 10 || DeviceType == 11; } }
        public int LedsPerFan
        {
            get
            {
                byte t = FanTypes.FirstOrDefault(x => x != 0);
                if (IsAio) return 24;
                if (DeviceType != 0) return 0;
                if (t >= 27 && t <= 35 || t >= 51 && t <= 58) return 26;
                if (t >= 20 && t <= 26) return 40;
                if (t >= 36 && t <= 39 || t >= 43 && t <= 50) return 44;
                if (t >= 59 && t <= 62) return 52;
                if (t >= 40 && t <= 42 || t == 126 || t == 127) return 24;
                if (t == 63) return 9;
                return 0;
            }
        }
        public string MacStr { get { return string.Join(":", Mac.Select(b => b.ToString("x2"))); } }
    }

    class Wireless : IDisposable
    {
        UsbDev tx, rx;
        public byte[] MasterMac = new byte[6];
        public byte MasterChannel = 8;
        public List<WirelessDevice> Devices = new List<WirelessDevice>();
        public bool Quiet;

        public Wireless()
        {
            var t = UsbDev.Find(0x0416, 0x8040); var r = UsbDev.Find(0x0416, 0x8041);
            if (t.Count == 0 || r.Count == 0) throw new IOException("Funk-Dongles nicht gefunden");
            tx = new UsbDev(t[0]); rx = new UsbDev(r[0]);
        }
        public void Dispose() { if (tx != null) tx.Dispose(); if (rx != null) rx.Dispose(); tx = rx = null; }

        static void Drain(UsbDev d) { var b = new byte[64]; for (int i = 0; i < 16; i++) if (d.Read(b, 5) <= 0) break; }

        public void FindMaster()
        {
            var chans = new List<int> { 8 };
            for (int c = 2; c <= 38; c += 2) if (c != 8) chans.Add(c);
            for (int c = 1; c <= 39; c += 2) chans.Add(c);
            var resp = new byte[64];
            foreach (int ch in chans)
            {
                for (int attempt = 0; attempt < (ch == 8 ? 3 : 1); attempt++)
                {
                    Drain(tx);
                    var cmd = new byte[64]; cmd[0] = 0x11; cmd[1] = (byte)ch;
                    tx.Write(cmd, 1000);
                    int n = tx.Read(resp, 500);
                    if (n >= 13 && resp[0] == 0x11 && resp.Skip(1).Take(6).Any(b => b != 0)
                        && ((uint)resp[7] << 24 | (uint)resp[8] << 16 | (uint)resp[9] << 8 | resp[10]) > 1)
                    {
                        Buffer.BlockCopy(resp, 1, MasterMac, 0, 6);
                        MasterChannel = (byte)ch;
                        Log.W("Funk-Sender: MAC " + string.Join(":", MasterMac.Select(b => b.ToString("x2"))) + ", Kanal " + ch);
                        return;
                    }
                }
            }
            throw new IOException("Funk-Sender antwortet auf keinem Kanal");
        }

        public void Discover()
        {
            Drain(rx);
            var cmd = new byte[64]; cmd[0] = 0x10; cmd[1] = 1;
            rx.Write(cmd, 1000);
            var all = new List<byte>(); var b = new byte[64];
            int n = rx.Read(b, 500);
            while (n > 0 && all.Count < 512)
            {
                all.AddRange(b.Take(n));
                n = rx.Read(b, 40);
            }
            var r = all.ToArray();
            if (r.Length < 4 || r[0] != 0x10) throw new IOException("Geraeteliste ungueltig: " + B.Hex(r, 8));
            int count = Math.Min((int)r[1], 10);
            Devices.Clear();
            for (int i = 0; i < count && 4 + i * 42 + 42 <= r.Length; i++)
            {
                int o = 4 + i * 42;
                if (r[o + 41] != 0x1C || r[o + 18] == 0xFF) continue;
                var d = new WirelessDevice();
                Buffer.BlockCopy(r, o, d.Mac, 0, 6);
                if (d.Mac.All(x => x == 0)) continue;
                Buffer.BlockCopy(r, o + 6, d.MasterMac, 0, 6);
                d.Channel = r[o + 12]; d.RxType = r[o + 13]; d.DeviceType = r[o + 18];
                int fc = r[o + 19]; d.FanCount = (byte)Math.Min(4, fc >= 10 ? fc - 10 : fc);
                Buffer.BlockCopy(r, o + 20, d.EffectIndex, 0, 4);
                Buffer.BlockCopy(r, o + 24, d.FanTypes, 0, 4);
                d.SyncMb = (r[o + 28] & 0x40) != 0;
                d.Coolant = r[o + 27];
                d.Rpm = (r[o + 28] & 0x0F) << 8 | r[o + 29];
                Buffer.BlockCopy(r, o + 36, d.Pwm, 0, 4);
                d.CmdSeq = r[o + 40];
                Devices.Add(d);
                if (!Quiet) Log.W(string.Format("Funk-Geraet {0}: Luefter-Typen {1}, Wasser {2} C, RPM {3}", d.MacStr, B.Hex(d.FanTypes, 4), d.Coolant, d.Rpm));
                if (!Quiet) Log.W(string.Format("Funk-Geraet {0}: Typ {1}{2}, {3} Luefter, Kanal {4}, Slot {5}, Master {6}, MB-Sync {7}, Effekt {8}",
                    d.MacStr, d.DeviceType, d.IsAio ? " (HydroShift II AIO)" : "", d.FanCount, d.Channel, d.RxType,
                    d.MasterMac.SequenceEqual(MasterMac) ? "dieser PC" : string.Join(":", d.MasterMac.Select(x => x.ToString("x2"))),
                    d.SyncMb ? "an" : "aus", B.Hex(d.EffectIndex, 4)));
            }
        }

        void SendRf(WirelessDevice d, byte[] rf)
        {
            byte ch = (d.Channel >= 1 && d.Channel <= 39) ? d.Channel : MasterChannel;
            for (int c = 0; c < 4; c++)
            {
                var p = new byte[64];
                p[0] = 0x10; p[1] = (byte)c; p[2] = ch; p[3] = d.RxType;
                Buffer.BlockCopy(rf, c * 60, p, 4, 60);
                tx.Write(p, 1000);
                Thread.Sleep(1);
            }
        }

        /// Fan speed over RF (ported from lian-li-linux, wireless/fan_speed.rs). duty 0..255 for every fan of the device.
        /// slot = 1-based place of the device among the devices bound to this PC, sorted by MAC.
        /// Wireless fans fall back to their factory speed (full) when this goes quiet, so it is sent every second.
        public void SendPwm(WirelessDevice d, byte duty)
        {
            if (d.IsAio) return;   // the pump is never touched
            var bound = Devices.Where(x => x.MasterMac.SequenceEqual(MasterMac))
                               .OrderBy(x => x.MacStr, StringComparer.Ordinal).ToList();
            int slot = bound.FindIndex(x => x.Mac.SequenceEqual(d.Mac)) + 1;
            if (slot <= 0) return;
            var rf = new byte[240];
            rf[0] = 0x12; rf[1] = 0x10;
            Buffer.BlockCopy(d.Mac, 0, rf, 2, 6);
            Buffer.BlockCopy(MasterMac, 0, rf, 8, 6);
            rf[14] = d.RxType; rf[15] = MasterChannel; rf[16] = (byte)slot;
            for (int i = 0; i < 4; i++) rf[17 + i] = i < d.FanCount ? duty : (byte)0;
            SendRf(d, rf);
        }

        /// RGB-Animation per Funk: raw = frames * leds * RGB.
        public void SendRgb(WirelessDevice d, byte[] raw, int frames, int leds, ushort intervalTicks)
        {
            var comp = Tuz.Compress(raw);
            if (comp.Length > 12288) throw new IOException("Animation zu gross (" + comp.Length + ")");
            // Effekt-Kennung wie im Original: FNV-1a ueber Daten + Timing, oberstes Bit gesetzt
            uint h = 0x811c9dc5;
            Action<byte> mix = x => { h = (h ^ x) * 0x01000193; };
            foreach (var x in comp) mix(x);
            mix((byte)(intervalTicks >> 8)); mix((byte)intervalTicks); mix(0);
            mix((byte)(frames >> 8)); mix((byte)frames); mix((byte)leds);
            mix(0); mix(0); mix(0); mix(0); mix(0);
            var eff = B.BE32(h); eff[0] |= 0x80;
            int chunks = (comp.Length + 219) / 220;
            for (int idx = 0; idx <= chunks; idx++)
            {
                var rf = new byte[240];
                rf[0] = 0x12; rf[1] = 0x20;
                Buffer.BlockCopy(d.Mac, 0, rf, 2, 6);
                Buffer.BlockCopy(MasterMac, 0, rf, 8, 6);
                Buffer.BlockCopy(eff, 0, rf, 14, 4);
                rf[18] = (byte)idx; rf[19] = (byte)(chunks + 1);
                if (idx == 0)
                {
                    Buffer.BlockCopy(B.BE32((uint)comp.Length), 0, rf, 20, 4);
                    Buffer.BlockCopy(B.BE16((ushort)frames), 0, rf, 25, 2);
                    rf[27] = (byte)leds;
                    Buffer.BlockCopy(B.BE16(intervalTicks), 0, rf, 32, 2);
                }
                else
                {
                    int off = (idx - 1) * 220, len = Math.Min(220, comp.Length - off);
                    Buffer.BlockCopy(comp, off, rf, 20, len);
                }
                int repeats = idx == 0 ? 2 : 1;
                for (int k = 0; k < repeats; k++) { SendRf(d, rf); Thread.Sleep(idx == 0 ? 10 : 6); }
            }
            Log.W("Funk-Geraet " + d.MacStr + ": " + frames + " Bild(er) fuer " + leds + " LEDs gesendet (" + comp.Length + " Bytes, Effekt " + B.Hex(eff, 4) + ")");
        }
    }

    // ------------------------------------------------------------------ Programm
    static partial class Program
    {
        const ushort VID_LCD = 0x1CBE, PID_H2 = 0xA021, PID_FLEX = 0xA018, VID_RX = 0x43A8, PID_RX = 0x0102;

        static List<Lcd> OpenLcds(bool wantH2, bool wantFlex)
        {
            var list = new List<Lcd>();
            if (wantH2)
                foreach (var p in UsbDev.Find(VID_LCD, PID_H2)) list.Add(new Lcd(p, true, "Pumpe"));
            if (wantFlex)
            {
                int i = 1;
                foreach (var p in UsbDev.Find(VID_LCD, PID_FLEX)) list.Add(new Lcd(p, false, "Luefter-LCD " + (i++)));
            }
            return list;
        }

        static bool ParseColor(string s, out byte r, out byte g, out byte b)
        {
            r = g = b = 0;
            s = s.TrimStart('#');
            if (s.Length != 6) return false;
            try
            {
                r = Convert.ToByte(s.Substring(0, 2), 16); g = Convert.ToByte(s.Substring(2, 2), 16); b = Convert.ToByte(s.Substring(4, 2), 16);
                return true;
            }
            catch { return false; }
        }

        static string Arg(string[] a, string name, string def)
        {
            for (int i = 0; i < a.Length - 1; i++) if (a[i].Equals(name, StringComparison.OrdinalIgnoreCase)) return a[i + 1];
            return def;
        }
        static bool Flag(string[] a, string name) { return a.Any(x => x.Equals(name, StringComparison.OrdinalIgnoreCase)); }

        [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);

        static int Main(string[] args)
        {
            timeBeginPeriod(1); // Sleep(1) soll wirklich ~1 ms dauern, nicht 15,6 ms
            Log.FilePath = System.IO.Path.Combine(RootDir, "sayrgb.log");
#if TRAY
            return TrayMain(args);
#else
            if (args.Length == 0) { Usage(); return 1; }
            string cmd = args[0].ToLowerInvariant();
            try
            {
                switch (cmd)
                {
                    case "selftest": return SelfTest();
                    case "tempvorschau": // tempvorschau <bild.jpg> <schrift> <temp> <ausgabe.png> [hoehe breite dicke]
                        Img.FontPath = args[2];
                        if (args.Length > 7) { Img.TempHeight = ParseD(args[5]); Img.TempWidth = ParseD(args[6]); Img.TempBold = ParseD(args[7]); }
                        using (var bmp = Img.Decode(File.ReadAllBytes(args[1])))
                        {
                            using (var g = Graphics.FromImage(bmp)) Img.DrawTemp(g, bmp.Width, int.Parse(args[3]), Color.FromArgb(17, 17, 17), false);
                            bmp.Save(args[4], ImageFormat.Png);
                        }
                        return 0;
                    case "readingpreview": // readingpreview <frame.jpg> <font|-> <out.png> [height width bold]: still and mid swipe, side by side
                        Img.FontPath = args[2] == "-" ? null : args[2];
                        if (args.Length > 6) { Img.TempHeight = ParseD(args[4]); Img.TempWidth = ParseD(args[5]); Img.TempBold = ParseD(args[6]); }
                        {
                            var src = File.ReadAllBytes(args[1]);
                            using (var x = Img.Decode(src)) using (var y = Img.Decode(src))
                            using (var o = new Bitmap(x.Width * 2 + 20, x.Height))
                            {
                                int s = x.Width;
                                using (var g = Graphics.FromImage(x)) Img.DrawReading(g, s, "cpu", 41, 0);
                                using (var g = Graphics.FromImage(y)) { Img.DrawReading(g, s, "cpu", 41, -0.4f * s); Img.DrawReading(g, s, "gpu", 32, 0.6f * s); }
                                using (var g = Graphics.FromImage(o)) { g.Clear(Color.Gray); g.DrawImage(x, 0, 0); g.DrawImage(y, s + 20, 0); }
                                o.Save(args[3], ImageFormat.Png);
                            }
                        }
                        return 0;
                    case "list": return List();
                    case "color": return ColorCmd(args);
                    case "spin": return Spin(args);
                    case "temp":
                        foreach (var l in OpenLcds(true, false))
                            using (l)
                            {
                                l.StopPlay();
                                for (int i = 0; i < 3; i++) { int rpm; var t = l.GetCoolant(out rpm); Log.W("Wasser: " + (t.HasValue ? t + " C" : "keine Antwort") + ", Pumpe " + rpm + " U/min"); Thread.Sleep(500); }
                            }
                        return 0;
                    case "cycletest":
                        {
                            coolant = 25;
                            var pc = new PumpCycle(LoadFrames(args[1], 480), LoadFrames(args[2], 480), 30, 15, 1.5);
                            var sw0 = Stopwatch.StartNew();
                            long[] ns = { 100, 450 + 22, 500, 600 };
                            for (int k = 0; k < ns.Length; k++) File.WriteAllBytes(Path.Combine(args[3], "cyc" + k + ".jpg"), pc.Frame(ns[k]));
                            sw0.Restart();
                            for (long n = 450; n < 495; n++) pc.Frame(n);
                            Log.W("Ueberblendung: " + (sw0.ElapsedMilliseconds / 45.0).ToString("0.0") + " ms/Bild");
                            return 0;
                        }
                    case "argb": // argb <zone> <leds> <RRGGBB>: Mainboard-ARGB-Anschluss testen
                        using (var tc = new System.Net.Sockets.TcpClient("127.0.0.1", 6742))
                        {
                            var s = tc.GetStream(); s.ReadTimeout = 5000;
                            Action<uint, uint, byte[]> snd = (dev, id, data) => { var h = B.Cat(Encoding.ASCII.GetBytes("ORGB"), BitConverter.GetBytes(dev), BitConverter.GetBytes(id), BitConverter.GetBytes((uint)data.Length), data); s.Write(h, 0, h.Length); };
                            Func<byte[]> rcv = () => { var h = new byte[16]; int n = 0; while (n < 16) n += s.Read(h, n, 16 - n); var bb = new byte[BitConverter.ToUInt32(h, 12)]; n = 0; while (n < bb.Length) n += s.Read(bb, n, bb.Length - n); return bb; };
                            snd(0, 50, Encoding.ASCII.GetBytes("SayRGB-argb\0"));
                            snd(0, 0, new byte[0]);
                            uint cnt = BitConverter.ToUInt32(rcv(), 0); int mb = -1;
                            for (uint i = 0; i < cnt && mb < 0; i++) { snd(i, 1, new byte[0]); var bb = rcv(); if (BitConverter.ToInt32(bb, 4) == 0) mb = (int)i; }
                            if (mb < 0) { Log.W("Kein Mainboard in OpenRGB"); return 1; }
                            int zone = int.Parse(args[1]), nl = int.Parse(args[2]); byte cR, cG, cB; ParseColor(args[3], out cR, out cG, out cB); var col = new[] { cR, cG, cB };
                            snd((uint)mb, 1000, B.Cat(BitConverter.GetBytes(zone), BitConverter.GetBytes(nl)));   // RESIZEZONE
                            Thread.Sleep(300);
                            snd((uint)mb, 1100, new byte[0]);                                                      // Direct
                            var cols = new byte[nl * 4];
                            for (int k = 0; k < nl; k++) { cols[4 * k] = col[0]; cols[4 * k + 1] = col[1]; cols[4 * k + 2] = col[2]; }
                            var body = B.Cat(BitConverter.GetBytes((uint)zone), BitConverter.GetBytes((ushort)nl), cols);
                            snd((uint)mb, 1051, B.Cat(BitConverter.GetBytes((uint)(body.Length + 4)), body));     // UPDATEZONELEDS
                            Thread.Sleep(300);
                            Log.W("Mainboard #" + mb + ", Zone " + zone + ": " + nl + " LEDs auf " + args[3]);
                        }
                        return 0;
                    case "orgb":
                        using (var tc = new System.Net.Sockets.TcpClient("127.0.0.1", 6742))
                        {
                            var s = tc.GetStream(); s.ReadTimeout = 5000;
                            Action<uint, uint, byte[]> snd = (dev, id, data) => { var h = B.Cat(Encoding.ASCII.GetBytes("ORGB"), BitConverter.GetBytes(dev), BitConverter.GetBytes(id), BitConverter.GetBytes((uint)data.Length), data); s.Write(h, 0, h.Length); };
                            Func<byte[]> rcv = () => { var h = new byte[16]; int n = 0; while (n < 16) n += s.Read(h, n, 16 - n); var bb = new byte[BitConverter.ToUInt32(h, 12)]; n = 0; while (n < bb.Length) n += s.Read(bb, n, bb.Length - n); return bb; };
                            snd(0, 50, Encoding.ASCII.GetBytes("SayRGB-list\0"));
                            snd(0, 0, new byte[0]);
                            uint cnt = BitConverter.ToUInt32(rcv(), 0);
                            for (uint i = 0; i < cnt; i++)
                            {
                                snd(i, 1, new byte[0]); var bb = rcv(); int o = 4;
                                int type = BitConverter.ToInt32(bb, o); o += 4;
                                Func<string> str = () => { int l = BitConverter.ToUInt16(bb, o); string r = l > 0 ? Encoding.ASCII.GetString(bb, o + 2, l - 1) : ""; o += 2 + l; return r; };
                                string name = str(); str(); str(); str(); str();
                                int nm = BitConverter.ToUInt16(bb, o); o += 2 + 4; var modes = new List<string>();
                                for (int m = 0; m < nm; m++) { modes.Add(str()); o += 36; int nc = BitConverter.ToUInt16(bb, o); o += 2 + 4 * nc; }
                                int nz = BitConverter.ToUInt16(bb, o); o += 2; var zones = new List<string>();
                                for (int z = 0; z < nz; z++) { string zn = str(); o += 4; uint lmin = BitConverter.ToUInt32(bb, o); o += 4; uint lmax = BitConverter.ToUInt32(bb, o); o += 4; uint lc = BitConverter.ToUInt32(bb, o); o += 4; int ml = BitConverter.ToUInt16(bb, o); o += 2 + ml; zones.Add(zn + " (" + lc + " LEDs, max " + lmax + ")"); }
                                Log.W(string.Format("OpenRGB #{0}: {1} (Typ {2})", i, name, type));
                                Log.W("    Zonen: " + string.Join(" | ", zones));
                                Log.W("    Modi: " + string.Join(", ", modes));
                            }
                        }
                        return 0;
                    case "rxinfo":
                        foreach (var p in UsbDev.Find(VID_RX, PID_RX)) using (var rc = new Receiver(p)) rc.GetInfo();
                        return 0;
                    case "wlist":
                        using (var w = new Wireless()) { w.FindMaster(); w.Discover(); w.Discover(); }
                        return 0;
                    case "image": return ImageCmd(args);
                    case "play": return Play(args);
                    case "status": return StatusCmd(args);
                    case "config": return ConfigCmd();
                    case "set": return SetCmd(args);
                    case "unset": return UnsetCmd(args);
                    case "apply": return ApplyCmd();
                    case "stop": return StopCmd();
                    case "run": return Play(Cfg.ToArgs(Cfg.Load()));
                    case "video": return VideoCmd(args);
                    case "demo": return DemoCmd(args);
                    case "sensors": return SensorsCmd();
                    case "install": return InstallCmd(args);
                    case "uninstall": return UninstallCmd();
                    case "ui": return UiCmd();
                    case "brightness": return BrightnessCmd(args);
                    default: Usage(); return 1;
                }
            }
            catch (Exception e) { Log.W("FEHLER: " + e.Message); return 2; }
#endif
        }

        static void Usage()
        {
            Console.WriteLine("sayrgb " + Version + "   Lian Li screens, fans and light. Without L-Connect.");
            Console.WriteLine();
            Console.WriteLine("  status [--json]        what is connected and running, all settings");
            Console.WriteLine("  config                 print config.ini");
            Console.WriteLine("  set <key> <value>      change a setting, then: apply");
            Console.WriteLine("  unset <key>            remove a setting");
            Console.WriteLine("  apply                  restart playback with the new settings");
            Console.WriteLine("  stop                   stop the tray");
            Console.WriteLine("  ui                     open the UI");
            Console.WriteLine("  video <file> [name]    turn a video or gif into frames for pump and fans");
            Console.WriteLine("  sensors                CPU and GPU temperature");
            Console.WriteLine("  install [--admin]      start at logon (--admin unlocks the CPU temperature)");
            Console.WriteLine("  uninstall              remove the autostart");
            Console.WriteLine("  list                   talk to every Lian Li device once");
            Console.WriteLine("  color RRGGBB           one color everywhere");
            Console.WriteLine("  spin [--color FFFFFF --spots 6 --period 12.5 --base 0.2 --width 12]");
            Console.WriteLine("  image <file>           one still image on all screens");
            Console.WriteLine("  brightness 0..100      screen brightness");
            Console.WriteLine("  orgb                   list what OpenRGB can control");
            Console.WriteLine();
            Console.WriteLine("Agents: read AGENTS.md");
        }
        static int SelfTest()
        {
            var rnd = new Random(1);
            for (int t = 0; t < 120; t++)
            {
                var data = new byte[rnd.Next(1, 6000)];
                if (t % 3 == 0) rnd.NextBytes(data);
                else { int per = rnd.Next(1, 300); var pat = new byte[per]; rnd.NextBytes(pat); for (int i = 0; i < data.Length; i++) data[i] = (rnd.Next(50) == 0) ? (byte)rnd.Next(256) : pat[i % per]; }
                if (t == 1) data = SpinFrames(3, 26, 33, 6, 0.2, 12, 255, 255, 255, false);
                var back = Tuz.Decompress(Tuz.Compress(data));
                if (!back.SequenceEqual(data)) { Log.W("tinyuz Selbsttest FEHLGESCHLAGEN bei Laenge " + data.Length); return 1; }
            }
            Log.W("tinyuz Selbsttest OK. Beispiel 3 Bytes: " + B.Hex(Tuz.Compress(new byte[] { 0, 0, 255 }), 16));
            var h = new PacketBuilder().Build(0x0A, null);
            Log.W("DES-Kopf: " + h.Length + " Bytes, Ende " + B.Hex(h.Skip(504).ToArray(), 8));
            return 0;
        }

        static int List()
        {
            foreach (var p in UsbDev.Find(VID_LCD, PID_H2)) Log.W("Pumpe (HydroShift II LCD): " + p);
            foreach (var p in UsbDev.Find(VID_LCD, PID_FLEX)) Log.W("Luefter-LCD (TL Flex):     " + p);
            foreach (var p in UsbDev.Find(VID_RX, PID_RX)) Log.W("Luefter-Controller:        " + p);
            foreach (var l in OpenLcds(true, true))
            {
                using (l) { var fw = l.GetVer(); Log.W(l.Name + " Firmware: " + (fw ?? "(keine Antwort)")); }
            }
            foreach (var p in UsbDev.Find(VID_RX, PID_RX))
                using (var r = new Receiver(p)) r.GetInfo();
            return 0;
        }

        static int ColorCmd(string[] a)
        {
            byte r, g, b;
            if (a.Length < 2 || !ParseColor(a[1], out r, out g, out b)) { Log.W("Farbe als RRGGBB angeben, z.B. 0000FF"); return 1; }
            ApplyColor(r, g, b, !Flag(a, "--no-fans"), !Flag(a, "--no-pump"));
            return 0;
        }

        static void ApplyColor(byte r, byte g, byte b, bool fans, bool pump)
        {
            if (fans)
            {
                var rxs = UsbDev.Find(VID_RX, PID_RX);
                if (rxs.Count == 0) Log.W("Kein Luefter-Controller gefunden");
                foreach (var p in rxs)
                {
                    try { using (var rc = new Receiver(p)) { rc.GetInfo(); rc.SetColor(r, g, b); } }
                    catch (Exception e) { Log.W("Luefter-Controller: " + e.Message); }
                }
            }
            if (pump)
            {
                foreach (var l in OpenLcds(true, false))
                {
                    try { using (l) l.SetRingColor(r, g, b); }
                    catch (Exception e) { Log.W("Pumpenring: " + e.Message); }
                }
            }
        }

        /// Rundlauf: gedimmter Grundton + N Lichtpunkte, die um jeden LED-Ring laufen.
        /// Eine Schleife = Weg von einem Lichtpunkt zum naechsten, danach sieht alles wieder gleich aus.
        static byte[] SpinFrames(int rings, int ledsPerRing, int frames, int spots, double baseLevel, double widthDeg,
                                 byte cr, byte cg, byte cb, bool reverse, int loops = 1, double pulseMin = 1)
        {
            // loops: Abstaende pro Schleife. pulseMin < 1: Helligkeit atmet einmal pro Schleife zwischen pulseMin und 1.
            var raw = new byte[frames * rings * ledsPerRing * 3];
            double spacing = 360.0 / spots;
            int o = 0;
            for (int f = 0; f < frames; f++)
            {
                double phase = spacing * loops * f / frames;
                double pulse = pulseMin + (1 - pulseMin) * (0.5 + 0.5 * Math.Cos(2 * Math.PI * f / frames));
                for (int ring = 0; ring < rings; ring++)
                    for (int i = 0; i < ledsPerRing; i++)
                    {
                        double ang = 360.0 * i / ledsPerRing;
                        if (reverse) ang = -ang;
                        double x = ((ang - phase) % spacing + spacing) % spacing;
                        double dd = Math.Min(x, spacing - x);
                        double v = pulse * baseLevel + pulse * (1 - baseLevel) * Math.Exp(-(dd / widthDeg) * (dd / widthDeg));
                        raw[o++] = (byte)Math.Round(cr * v);
                        raw[o++] = (byte)Math.Round(cg * v);
                        raw[o++] = (byte)Math.Round(cb * v);
                    }
            }
            return raw;
        }

        static int Spin(string[] a)
        {
            var ic = System.Globalization.CultureInfo.InvariantCulture;
            byte cr, cg, cb;
            if (!ParseColor(Arg(a, "--color", "FFFFFF"), out cr, out cg, out cb)) { cr = cg = cb = 255; }
            if (Dim < 1) { cr = (byte)Math.Round(cr * Dim); cg = (byte)Math.Round(cg * Dim); cb = (byte)Math.Round(cb * Dim); }
            bool wirelessOnly = Flag(a, "--wireless-only");
            int spots = int.Parse(Arg(a, "--spots", "6"));
            double period = double.Parse(Arg(a, "--period", "12.5"), ic);     // Sekunden pro Umdrehung
            double baseLevel = double.Parse(Arg(a, "--base", "0.2"), ic);     // Grundhelligkeit 0..1
            double width = double.Parse(Arg(a, "--width", "12"), ic);         // Breite der Lichtpunkte in Grad
            int frames = int.Parse(Arg(a, "--frames", "33"));
            double loopTicks = period / spots / 0.000625;
            int ticks = (int)Math.Round(loopTicks / frames);
            if (ticks < 1 || ticks > 255) { Log.W("Ungueltige Kombination aus --period/--frames (Tick " + ticks + ")"); return 1; }
            Log.W(string.Format(ic, "Rundlauf: {0} Punkte, {1} s/Umdrehung, {2} Bilder a {3} Ticks ({4:0.0} ms)", spots, period, frames, ticks, ticks * 0.625));

            var wiredGroups = new List<string>();
            foreach (var p in UsbDev.Find(VID_RX, PID_RX))
            {
                try { using (var rc = new Receiver(p)) { rc.GetInfo(); wiredGroups.Add(rc.GroupMac); } }
                catch (Exception e) { Log.W("Luefter-Controller: " + e.Message); }
            }
            if (!Flag(a, "--no-fans") && !wirelessOnly)
                foreach (var p in UsbDev.Find(VID_RX, PID_RX))
                {
                    try
                    {
                        using (var rc = new Receiver(p))
                        {
                            rc.GetInfo();
                            rc.SetFrames(SpinFrames(rc.FanCount, 26, frames, spots, baseLevel, width, cr, cg, cb, Flag(a, "--reverse-fans")), frames, (ushort)ticks);
                        }
                    }
                    catch (Exception e) { Log.W("Luefter-Controller: " + e.Message); }
                }
            // Pumpenring, optional leicht pulsierend: eine Schleife = 2 Abstaende (6 Punkte / 12,5 s ergibt gut 4 s, wie der RAM)
            double pumpPulse = double.Parse(Arg(a, "--pump-pulse", "1"), ic);
            int pumpLoops = pumpPulse < 1 ? 2 : 1, pumpFrames = frames * pumpLoops;
            var pumpRaw = SpinFrames(1, 24, pumpFrames, spots, baseLevel, width, cr, cg, cb, Flag(a, "--reverse-pump"), pumpLoops, pumpPulse);
            if (pumpPulse < 1) Log.W(string.Format(ic, "Pumpenring: pulsiert {0:0} bis 100 %, {1:0.0} s", pumpPulse * 100, period / spots * pumpLoops));
            if (!Flag(a, "--no-pump") && !wirelessOnly)
                foreach (var l in OpenLcds(true, false))
                {
                    try { using (l) l.SetRingFrames(pumpRaw, pumpFrames, (byte)ticks); }
                    catch (Exception e) { Log.W("Pumpenring: " + e.Message); }
                }
            // Funk-Luefter (z.B. Radiator), die nicht schon per Kabel-Controller versorgt sind
            if (!Flag(a, "--no-wireless") && UsbDev.Find(0x0416, 0x8040).Count > 0)
            {
                try
                {
                    using (var w = new Wireless())
                    {
                        w.FindMaster(); w.Discover();
                        foreach (var d in w.Devices)
                        {
                            if (!d.MasterMac.SequenceEqual(w.MasterMac)) { Log.W("Funk-Geraet " + d.MacStr + " gehoert zu anderem Sender, uebersprungen"); continue; }
                            // AIO per Funk mitschicken, sonst laeuft dort der bunte Werkseffekt weiter
                            if (d.IsAio) { if (!Flag(a, "--no-pump")) w.SendRgb(d, pumpRaw, pumpFrames, 24, (ushort)ticks); continue; }
                            if (wiredGroups.Contains(d.MacStr) || d.LedsPerFan == 0 || d.FanCount == 0) continue;
                            w.SendRgb(d, SpinFrames(d.FanCount, d.LedsPerFan, frames, spots, baseLevel, width, cr, cg, cb, Flag(a, "--reverse-radiator")),
                                      frames, d.FanCount * d.LedsPerFan, (ushort)ticks);
                        }
                        Thread.Sleep(1500);
                        w.Discover();
                    }
                }
                catch (Exception e) { Log.W("Funk: " + e.Message); }
            }
            return 0;
        }

        static int ImageCmd(string[] a)
        {
            if (a.Length < 2 || !File.Exists(a[1])) { Log.W("Bilddatei angeben"); return 1; }
            bool fansOnly = Flag(a, "--fans-only"), pumpOnly = Flag(a, "--pump-only");
            foreach (var l in OpenLcds(!fansOnly, !pumpOnly))
            {
                using (l)
                {
                    try
                    {
                        l.Init();
                        var jpg = Img.LoadAsJpeg(a[1], l.Size, l.H2 ? 85 : 92);
                        l.SendJpeg(jpg);
                        Log.W(l.Name + ": Bild gesendet (" + jpg.Length + " Bytes)");
                    }
                    catch (Exception e) { Log.W(l.Name + ": " + e.Message); }
                }
            }
            return 0;
        }

        static int BrightnessCmd(string[] a)
        {
            int v;
            if (a.Length < 2 || !int.TryParse(a[1], out v)) return 1;
            foreach (var l in OpenLcds(true, true)) using (l) { l.SetBrightness(v); Log.W(l.Name + ": Helligkeit " + v); }
            return 0;
        }

        static List<byte[]> LoadFrames(string dir, int size)
        {
            var files = Directory.GetFiles(dir, "*.jpg").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
            var frames = new List<byte[]>();
            foreach (var f in files)
            {
                var bytes = File.ReadAllBytes(f);
                frames.Add(bytes);
            }
            return frames;
        }

        static volatile bool stopping;

        static double ParseD(string s) { return double.Parse(s, System.Globalization.CultureInfo.InvariantCulture); }

        static int Play(string[] a)
        {
            bool created;
            using (var mutex = new Mutex(true, "Global\\SayRGBPlay", out created))
            {
                if (!created) { Log.W("Laeuft bereits."); return 0; }
                string pumpDir = Arg(a, "--pump", null), fanDir = Arg(a, "--fans", null), color = Arg(a, "--color", null);
                double fps = double.Parse(Arg(a, "--fps", "30"), System.Globalization.CultureInfo.InvariantCulture);
                int bright = int.Parse(Arg(a, "--brightness", "-1"));
                // night: everything at 2 %, show: as configured (screens back to full if no brightness is set)
                Dim = Arg(a, "--mode", "show").Equals("night", StringComparison.OrdinalIgnoreCase) ? ParseD(Arg(a, "--night-level", "0.02")) : 1;
                bright = Dim < 1 ? Math.Max(1, (int)Math.Round(100 * Dim)) : (bright >= 0 ? bright : 100);
                if (Dim < 1) Log.W("Nachtmodus: alles auf " + (int)Math.Round(100 * Dim) + " %");
                spinArgs = a;
                Console.CancelKeyPress += (s, e) => { e.Cancel = true; stopping = true; };

                Thread.Sleep(int.Parse(Arg(a, "--delay", "0")) * 1000);
                byte r, g, b;
                if (Flag(a, "--spin")) Spin(a);
                else if (color != null && ParseColor(color, out r, out g, out b)) ApplyColor((byte)Math.Round(r * Dim), (byte)Math.Round(g * Dim), (byte)Math.Round(b * Dim), true, true);

                Img.FontPath = Arg(a, "--font", null);
                Img.TempHeight = ParseD(Arg(a, "--temp-size", "0.30"));
                Img.TempWidth = ParseD(Arg(a, "--temp-width", "0.62"));
                Img.TempBold = ParseD(Arg(a, "--temp-bold", "0"));
                if (Img.FontPath != null && !File.Exists(Img.FontPath)) { Log.W("Schrift nicht gefunden: " + Img.FontPath); Img.FontPath = null; }
                // fan-curve: SayRGB drives the wireless fans by temperature (the pump stays untouched)
                string curve = Arg(a, "--fan-curve", null);
                if (curve != null && !curve.Equals("off", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        FanCurve = ParseCurve(curve);
                        FanSource = Arg(a, "--fan-source", "water").ToLowerInvariant();
                        StartPcTempReader();
                        Log.W("Luefterkurve (" + FanSource + "): " + string.Join("  ", FanCurve.Select(p => p[0] + " C = " + p[1] + " %")));
                    }
                    catch (Exception e) { FanCurve = null; Log.W("fan-curve ungueltig (" + e.Message + "), Luefter bleiben wie sie sind"); }
                }
                if (Flag(a, "--temp") || Flag(a, "--spin") || FanCurve != null) StartTempReader(); // also notices a dongle plugged in later
                if (Arg(a, "--ram-pulse", null) != null) // one or more OpenRGB device names, separated by ;
                    foreach (var dn in Arg(a, "--ram-pulse", "").Split(';').Select(x => x.Trim()).Where(x => x.Length > 0))
                        StartRamPulse(dn, ParseD(Arg(a, "--ram-period", "4")), ParseD(Arg(a, "--ram-min", "0.25")), 30);
                if (Arg(a, "--sync", null) != null) // OpenRGB devices that follow the case look, separated by ;
                    foreach (var dn in Arg(a, "--sync", "").Split(';').Select(x => x.Trim()).Where(x => x.Length > 0))
                        StartSync(dn, a);
                if (Arg(a, "--argb-pulse", null) != null) // z.B. --argb-pulse 0:120  (Zone:LEDs)
                {
                    var zp = Arg(a, "--argb-pulse", "0:120").Split(':');
                    StartArgbPulse(int.Parse(zp[0]), int.Parse(zp[1]), ParseD(Arg(a, "--ram-period", "4")), ParseD(Arg(a, "--ram-min", "0.25")), ParseD(Arg(a, "--argb-level", "1")));
                }
                var threads = new List<Thread>();
                if (pumpDir != null)
                {
                    double pz = ParseD(Arg(a, "--pump-zoom", Arg(a, "--zoom", "1")));
                    Func<List<byte[]>, List<byte[]>> zoomP = l => Math.Abs(pz - 1) < 0.001 ? l : l.AsParallel().AsOrdered().Select(f => Img.Transform(f, pz, RotateFlipType.RotateNoneFlipNone)).ToList();
                    var frames = zoomP(LoadFrames(pumpDir, 480));
                    Log.W("Pumpe: " + frames.Count + " Bilder geladen aus " + pumpDir + ", Zoom " + pz);
                    string altDir = Arg(a, "--pump-alt", null);
                    PumpCycle cycle = null;
                    if (altDir != null)
                    {
                        var alt = zoomP(LoadFrames(altDir, 480));
                        double hold = double.Parse(Arg(a, "--cycle", "15"), System.Globalization.CultureInfo.InvariantCulture);
                        double fade = double.Parse(Arg(a, "--fade", "1.5"), System.Globalization.CultureInfo.InvariantCulture);
                        cycle = new PumpCycle(frames, alt, fps, hold, fade);
                        string show = Arg(a, "--temp-show", null);
                        if (show != null)
                        {
                            cycle.Show = show.ToLowerInvariant().Split(';', ',').Select(x => x.Trim()).Where(x => x == "cpu" || x == "gpu" || x == "water").ToArray();
                            if (cycle.Show.Contains("cpu") || cycle.Show.Contains("gpu")) StartPcTempReader();
                            Log.W("Pumpe: zeigt " + string.Join(", ", cycle.Show));
                        }
                        Log.W("Pumpe: Wechsel alle " + hold + " s mit " + alt.Count + " Bildern aus " + altDir + ", Ueberblendung " + fade + " s");
                    }
                    foreach (var p in UsbDev.Find(VID_LCD, PID_H2)) threads.Add(StartPlayer(p, true, "Pumpe", frames, fps, bright, cycle));
                }
                if (fanDir != null)
                {
                    // mehrere Ordner mit ; getrennt = je ein Ordner pro Luefter-LCD (in Erkennungsreihenfolge)
                    var dirs = fanDir.Split(';').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
                    var sets = dirs.Select(x => LoadFrames(x, 400)).ToList();
                    int rot = int.Parse(Arg(a, "--fan-rotate", "0")) % 360;
                    double fz = ParseD(Arg(a, "--fan-zoom", Arg(a, "--zoom", "1")));
                    if (rot != 0 || Math.Abs(fz - 1) > 0.001)
                    {
                        var rf = rot == 90 ? RotateFlipType.Rotate90FlipNone : rot == 180 ? RotateFlipType.Rotate180FlipNone : rot == 270 ? RotateFlipType.Rotate270FlipNone : RotateFlipType.RotateNoneFlipNone;
                        var done = new Dictionary<string, List<byte[]>>();
                        for (int s = 0; s < sets.Count; s++)
                        {
                            if (done.ContainsKey(dirs[s])) { sets[s] = done[dirs[s]]; continue; }
                            sets[s] = sets[s].AsParallel().AsOrdered().Select(f => Img.Transform(f, fz, rf)).ToList();
                            done[dirs[s]] = sets[s];
                        }
                        Log.W("Luefter-Videos: gedreht " + rot + " Grad, Zoom " + fz);
                    }
                    int i = 1;
                    foreach (var p in UsbDev.Find(VID_LCD, PID_FLEX))
                    {
                        int k = Math.Min(i - 1, dirs.Count - 1);
                        Log.W("Luefter-LCD " + i + ": " + sets[k].Count + " Bilder aus " + dirs[k]);
                        threads.Add(StartPlayer(p, false, "Luefter-LCD " + (i++), sets[k], fps, bright));
                    }
                }
                if (threads.Count == 0) { Log.W("Keine Displays gefunden."); return 1; }
                foreach (var t in threads) t.Join();
                return 0;
            }
        }

        /// Pumpe: Video A (DG-Logo) und Video B (leer + Temperatur) im Wechsel, weich ueberblendet.
        class PumpCycle
        {
            readonly List<byte[]> a, b;
            readonly double fps, hold, fade;
            readonly Dictionary<int, byte[]> tempCache = new Dictionary<int, byte[]>();
            int cacheTemp = int.MinValue;
            public PumpCycle(List<byte[]> a, List<byte[]> b, double fps, double hold, double fade)
            { this.a = a; this.b = b; this.fps = fps; this.hold = hold; this.fade = fade; }

            public int StartFrame { get { return (int)Math.Ceiling(fade * fps); } }

            double Alpha(long n)
            {
                double u = (n / fps) % (2 * hold), x;
                if (u < fade) x = 1 - u / fade;            // B -> A
                else if (u < hold) x = 0;
                else if (u < hold + fade) x = (u - hold) / fade; // A -> B
                else x = 1;
                return x * x * (3 - 2 * x);                 // weich (smoothstep)
            }

            /// temp-show: which values the B video shows one after another (cpu, gpu, water), each with a small label.
            /// Empty = old behavior: water temperature only, no label.
            public string[] Show = new string[0];
            const double Swipe = 0.6;   // seconds for one swipe between two values

            static int Value(string k)
            {
                switch (k) { case "cpu": return cpuTemp; case "gpu": return gpuTemp; default: return coolant; }
            }

            /// which value is shown at frame n, and how far the swipe is (0 = still, 0..1 = moving to the next value)
            void Slot(long n, out int item, out double swipe)
            {
                item = 0; swipe = 0;
                if (Show.Length < 2) return;
                double u = (n / fps) % (2 * hold);
                double tb = u >= hold ? u - hold : u + hold;        // time since B started to fade in
                double slot = (hold + fade) / Show.Length;
                item = Math.Min(Show.Length - 1, (int)(tb / slot));
                double into = tb - (item + 1) * slot + Swipe;          // swipe ends exactly at the slot border
                if (item < Show.Length - 1 && into > 0) { double x = into / Swipe; swipe = x * x * (3 - 2 * x); }
            }

            byte[] TempFrame(int i, long n)
            {
                if (Show.Length == 0)
                {
                    int t = coolant;
                    if (t <= 0) return b[i];
                    if (t != cacheTemp) { tempCache.Clear(); cacheTemp = t; }
                    byte[] f;
                    if (!tempCache.TryGetValue(i, out f))
                    {
                        using (var bmp = Img.Decode(b[i]))
                        {
                            using (var g = Graphics.FromImage(bmp)) Img.DrawTemp(g, bmp.Width, t, Color.FromArgb(17, 17, 17), false);
                            f = Img.EncodeJpeg(bmp, 90);
                        }
                        tempCache[i] = f;
                    }
                    return f;
                }
                int item; double sw;
                Slot(n, out item, out sw);
                int key = Show.Select(Value).Aggregate(17, (h, v) => h * 31 + v);
                if (key != cacheTemp) { tempCache.Clear(); cacheTemp = key; }
                byte[] r;
                int ck = item * 100000 + i;
                if (sw == 0 && tempCache.TryGetValue(ck, out r)) return r;
                using (var bmp = Img.Decode(b[i]))
                {
                    using (var g = Graphics.FromImage(bmp))
                    {
                        int s = bmp.Width;
                        Img.DrawReading(g, s, Show[item], Value(Show[item]), (float)(-sw * s));
                        if (sw > 0) Img.DrawReading(g, s, Show[item + 1], Value(Show[item + 1]), (float)((1 - sw) * s));
                    }
                    r = Img.EncodeJpeg(bmp, 90);
                }
                if (sw == 0) tempCache[ck] = r;
                return r;
            }

            public byte[] Frame(long n)
            {
                int i = (int)(n % Math.Min(a.Count, b.Count));
                double al = Alpha(n);
                if (al <= 0.001) return a[i];
                var bf = TempFrame(i, n);
                if (al >= 0.999) return bf;
                using (var x = Img.Decode(a[i])) using (var y = Img.Decode(bf))
                {
                    Img.Blend(x, y, al);
                    return Img.EncodeJpeg(x, 90);
                }
            }
        }

        static readonly Stopwatch pulseClock = Stopwatch.StartNew(); // gemeinsamer Takt fuer RAM + Mainboard-ARGB

        /// Mainboard-ARGB-Anschluss (OpenRGB-Zone) weiss pulsieren lassen, im selben Takt wie der RAM.
        static void StartArgbPulse(int zone, int leds, double period, double min, double level)
        {
            var t = new Thread(() =>
            {
                bool logged = false;
                while (!stopping)
                {
                    try
                    {
                        using (var tc = new System.Net.Sockets.TcpClient("127.0.0.1", 6742))
                        {
                            var s = tc.GetStream(); s.ReadTimeout = 5000;
                            Action<uint, uint, byte[]> snd = (dev, id, data) => { var h = B.Cat(Encoding.ASCII.GetBytes("ORGB"), BitConverter.GetBytes(dev), BitConverter.GetBytes(id), BitConverter.GetBytes((uint)data.Length), data); s.Write(h, 0, h.Length); };
                            Func<byte[]> rcv = () =>
                            {
                                var h = new byte[16]; int n = 0;
                                while (n < 16) { int k = s.Read(h, n, 16 - n); if (k <= 0) throw new IOException("Verbindung zu"); n += k; }
                                var bb = new byte[BitConverter.ToUInt32(h, 12)]; n = 0;
                                while (n < bb.Length) { int k = s.Read(bb, n, bb.Length - n); if (k <= 0) throw new IOException("Verbindung zu"); n += k; }
                                return bb;
                            };
                            snd(0, 50, Encoding.ASCII.GetBytes("SayRGB-ARGB\0"));
                            snd(0, 0, new byte[0]);
                            uint cnt = BitConverter.ToUInt32(rcv(), 0); int mb = -1;
                            for (uint i = 0; i < cnt && mb < 0; i++) { snd(i, 1, new byte[0]); var bb = rcv(); if (BitConverter.ToInt32(bb, 4) == 0) mb = (int)i; }
                            if (mb < 0) throw new Exception("kein Mainboard im OpenRGB-Dienst");
                            snd((uint)mb, 1000, B.Cat(BitConverter.GetBytes(zone), BitConverter.GetBytes(leds))); // LED-Zahl setzen
                            Thread.Sleep(300);
                            snd((uint)mb, 1100, new byte[0]); // Direct
                            if (!logged) { Log.W("Mainboard-ARGB Zone " + zone + ": " + leds + " LEDs pulsieren weiss, " + period + " s, min " + (int)(min * 100) + " %"); logged = true; }
                            var cols = new byte[leds * 4];
                            int last = -1;
                            while (!stopping)
                            {
                                double ph = (pulseClock.Elapsed.TotalSeconds % period) / period;
                                double v = min + (1 - min) * (0.5 - 0.5 * Math.Cos(2 * Math.PI * ph));
                                int c = (int)Math.Round(255 * v * Dim * level);
                                if (c != last)
                                {
                                    last = c;
                                    for (int k = 0; k < leds; k++) { cols[4 * k] = (byte)c; cols[4 * k + 1] = (byte)c; cols[4 * k + 2] = (byte)c; }
                                    var body = B.Cat(BitConverter.GetBytes((uint)zone), BitConverter.GetBytes((ushort)leds), cols);
                                    snd((uint)mb, 1051, B.Cat(BitConverter.GetBytes((uint)(body.Length + 4)), body));
                                }
                                Thread.Sleep(25);
                            }
                        }
                    }
                    catch (Exception e) { Log.W("Mainboard-ARGB: " + e.Message + ", neuer Versuch in 10 s"); for (int i = 0; i < 100 && !stopping; i++) Thread.Sleep(100); }
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        /// RAM (oder anderes OpenRGB-Geraet) weiss pulsieren lassen, ohne ganz auszugehen.
        /// Spricht den OpenRGB-Dienst ueber sein SDK an (127.0.0.1:6742, Protokoll 0).
        static void StartRamPulse(string match, double period, double min, double fps)
        {
            var t = new Thread(() =>
            {
                bool logged = false, logged2 = false;
                while (!stopping)
                {
                    try
                    {
                        using (var tc = new System.Net.Sockets.TcpClient("127.0.0.1", 6742))
                        {
                            var s = tc.GetStream(); s.ReadTimeout = 5000;
                            Action<uint, uint, byte[]> send = (dev, id, data) =>
                            {
                                var h = B.Cat(Encoding.ASCII.GetBytes("ORGB"), BitConverter.GetBytes(dev), BitConverter.GetBytes(id), BitConverter.GetBytes((uint)data.Length), data);
                                s.Write(h, 0, h.Length);
                            };
                            Func<byte[]> recv = () =>
                            {
                                var h = new byte[16]; int n = 0;
                                while (n < 16) { int k = s.Read(h, n, 16 - n); if (k <= 0) throw new IOException("Verbindung zu"); n += k; }
                                var b = new byte[BitConverter.ToUInt32(h, 12)]; n = 0;
                                while (n < b.Length) { int k = s.Read(b, n, b.Length - n); if (k <= 0) throw new IOException("Verbindung zu"); n += k; }
                                return b;
                            };
                            send(0, 50, Encoding.ASCII.GetBytes("SayRGB\0"));
                            send(0, 0, new byte[0]);
                            uint count = BitConverter.ToUInt32(recv(), 0);
                            int devIdx = -1, leds = 0, directIdx = -1;
                            string directName = "Direct";
                            var directVals = new uint[9]; // value, flags, speed_min, speed_max, colors_min, colors_max, speed, direction, color_mode
                            for (uint i = 0; i < count && devIdx < 0; i++)
                            {
                                send(i, 1, new byte[0]);
                                var b = recv();
                                int o = 8;
                                Func<string> str = () => { int l = BitConverter.ToUInt16(b, o); string r = l > 0 ? Encoding.ASCII.GetString(b, o + 2, l - 1) : ""; o += 2 + l; return r; };
                                string name = str();
                                if (name.IndexOf(match, StringComparison.OrdinalIgnoreCase) < 0) continue;
                                str(); str(); str(); str(); // Beschreibung, Version, Seriennr., Ort
                                int nm = BitConverter.ToUInt16(b, o); o += 2 + 4;
                                for (int m = 0; m < nm; m++)
                                {
                                    string mn = str();
                                    if (directIdx < 0 && mn.Equals("Direct", StringComparison.OrdinalIgnoreCase))
                                    {
                                        directIdx = m; directName = mn;
                                        for (int q = 0; q < 9; q++) directVals[q] = BitConverter.ToUInt32(b, o + 4 * q);
                                    }
                                    o += 36; int nc = BitConverter.ToUInt16(b, o); o += 2 + 4 * nc;
                                }
                                int nz = BitConverter.ToUInt16(b, o); o += 2;
                                for (int z = 0; z < nz; z++)
                                {
                                    str(); o += 16;
                                    int ml = BitConverter.ToUInt16(b, o); o += 2 + ml;
                                }
                                int nl = BitConverter.ToUInt16(b, o); o += 2;
                                for (int k = 0; k < nl; k++) { str(); o += 4; }
                                leds = BitConverter.ToUInt16(b, o);
                                devIdx = (int)i;
                                if (!logged) Log.W("RAM: " + name + " (" + leds + " LEDs) pulsiert weiss, " + period + " s, min " + (int)(min * 100) + " %");
                                logged = true;
                            }
                            if (devIdx < 0) throw new Exception("kein Geraet '" + match + "' im OpenRGB-Dienst");
                            send((uint)devIdx, 1100, new byte[0]); // Direct-Modus
                            // Farbe EINMAL auf Weiss setzen. Danach nur noch die Helligkeit aendern:
                            // OpenRGB schreibt beim Kingston Fury jede LED einzeln mit 10 ms Pause (~0,4 s pro Bild),
                            // die Helligkeit ist dagegen ein einziges Register (~30 ms) -> fluessig.
                            {
                                var pkt = new byte[4 + 2 + 4 * leds];
                                BitConverter.GetBytes((uint)pkt.Length).CopyTo(pkt, 0);
                                BitConverter.GetBytes((ushort)leds).CopyTo(pkt, 4);
                                for (int k = 0; k < leds; k++) { pkt[6 + 4 * k] = 255; pkt[7 + 4 * k] = 255; pkt[8 + 4 * k] = 255; }
                                send((uint)devIdx, 1050, pkt);
                            }
                            bool useBrightness = directIdx >= 0;
                            if (useBrightness)
                            {
                                send(0, 40, BitConverter.GetBytes((uint)3)); // SDK-Protokoll 3: Modus mit Helligkeit
                                uint srv = BitConverter.ToUInt32(recv(), 0);
                                if (srv < 3) useBrightness = false;
                            }
                            if (!logged2) { Log.W("RAM: " + (useBrightness ? "fluessig ueber Helligkeitsregister" : "ueber Farbwerte (langsam)")); logged2 = true; }
                            var nameBytes = Encoding.ASCII.GetBytes(directName + "\0");
                            var sw = pulseClock;
                            int lastLevel = -1;
                            while (!stopping)
                            {
                                double ph = (sw.Elapsed.TotalSeconds % period) / period;
                                double v = min + (1 - min) * (0.5 - 0.5 * Math.Cos(2 * Math.PI * ph));
                                if (useBrightness)
                                {
                                    int level = Math.Max(1, (int)Math.Round(100 * v * Dim));
                                    if (level != lastLevel)
                                    {
                                        lastLevel = level;
                                        var dv = directVals;
                                        var body = B.Cat(BitConverter.GetBytes(directIdx), BitConverter.GetBytes((ushort)nameBytes.Length), nameBytes,
                                            BitConverter.GetBytes(dv[0]), BitConverter.GetBytes(dv[1]), BitConverter.GetBytes(dv[2]), BitConverter.GetBytes(dv[3]),
                                            BitConverter.GetBytes(0u), BitConverter.GetBytes(100u),            // brightness min/max
                                            BitConverter.GetBytes(dv[4]), BitConverter.GetBytes(dv[5]), BitConverter.GetBytes(dv[6]),
                                            BitConverter.GetBytes((uint)level),                                 // brightness
                                            BitConverter.GetBytes(dv[7]), BitConverter.GetBytes(dv[8]), BitConverter.GetBytes((ushort)0));
                                        send((uint)devIdx, 1101, B.Cat(BitConverter.GetBytes((uint)(body.Length + 4)), body));
                                    }
                                    Thread.Sleep(15);
                                }
                                else
                                {
                                    byte c = (byte)Math.Round(255 * v * Dim);
                                    var pkt = new byte[4 + 2 + 4 * leds];
                                    BitConverter.GetBytes((uint)pkt.Length).CopyTo(pkt, 0);
                                    BitConverter.GetBytes((ushort)leds).CopyTo(pkt, 4);
                                    for (int k = 0; k < leds; k++) { pkt[6 + 4 * k] = c; pkt[7 + 4 * k] = c; pkt[8 + 4 * k] = c; }
                                    send((uint)devIdx, 1050, pkt);
                                    Thread.Sleep((int)(1000 / fps));
                                }
                            }
                        }
                    }
                    catch (Exception e) { Log.W("RAM: " + e.Message + ", neuer Versuch in 10 s"); for (int i = 0; i < 100 && !stopping; i++) Thread.Sleep(100); }
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        /// sync: an OpenRGB device (keyboard, mouse pad, strip) follows the case look. With spin the same
        /// spots run left to right across it (whole width = one turn, so every key sees a spot as often as
        /// every fan LED), without spin it shows the solid color. Uses the key matrix when OpenRGB has one.
        static void StartSync(string match, string[] a)
        {
            bool spin = Flag(a, "--spin");
            byte cr, cg, cb;
            if (!ParseColor(Arg(a, "--color", "FFFFFF"), out cr, out cg, out cb)) cr = cg = cb = 255;
            int spots = Math.Max(1, int.Parse(Arg(a, "--spots", "6")));
            double period = ParseD(Arg(a, "--period", "12.5")), baseLevel = ParseD(Arg(a, "--base", "0.2")), widthDeg = ParseD(Arg(a, "--width", "12"));
            // night mode: keys stay readable with their own level (sync-night), the rest of the case stays at night-level
            double dim = Dim < 1 ? Math.Min(1, ParseD(Arg(a, "--sync-night", Dim.ToString(System.Globalization.CultureInfo.InvariantCulture)))) : 1;
            var t = new Thread(() =>
            {
                bool logged = false;
                while (!stopping)
                {
                    try
                    {
                        using (var tc = new System.Net.Sockets.TcpClient("127.0.0.1", 6742))
                        {
                            var s = tc.GetStream(); s.ReadTimeout = 5000;
                            Action<uint, uint, byte[]> send = (dev, id, data) =>
                            {
                                var h = B.Cat(Encoding.ASCII.GetBytes("ORGB"), BitConverter.GetBytes(dev), BitConverter.GetBytes(id), BitConverter.GetBytes((uint)data.Length), data);
                                s.Write(h, 0, h.Length);
                            };
                            Func<byte[]> recv = () =>
                            {
                                var h = new byte[16]; int n = 0;
                                while (n < 16) { int k = s.Read(h, n, 16 - n); if (k <= 0) throw new IOException("Verbindung zu"); n += k; }
                                var b = new byte[BitConverter.ToUInt32(h, 12)]; n = 0;
                                while (n < b.Length) { int k = s.Read(b, n, b.Length - n); if (k <= 0) throw new IOException("Verbindung zu"); n += k; }
                                return b;
                            };
                            send(0, 50, Encoding.ASCII.GetBytes("SayRGB-sync\0"));
                            send(0, 0, new byte[0]);
                            uint count = BitConverter.ToUInt32(recv(), 0);
                            int devIdx = -1, leds = 0;
                            double[] pos = null; // 0..1 from left to right, per LED
                            string devName = "";
                            for (uint i = 0; i < count && devIdx < 0; i++)
                            {
                                send(i, 1, new byte[0]);
                                var b = recv();
                                int o = 8;
                                Func<string> str = () => { int l = BitConverter.ToUInt16(b, o); string r = l > 0 ? Encoding.ASCII.GetString(b, o + 2, l - 1) : ""; o += 2 + l; return r; };
                                string name = str();
                                if (name.IndexOf(match, StringComparison.OrdinalIgnoreCase) < 0) continue;
                                str(); str(); str(); str();
                                int nm = BitConverter.ToUInt16(b, o); o += 2 + 4;
                                for (int m = 0; m < nm; m++) { str(); o += 36; int nc = BitConverter.ToUInt16(b, o); o += 2 + 4 * nc; }
                                int nz = BitConverter.ToUInt16(b, o); o += 2;
                                var cells = new List<double[]>(); // { led, x 0..1 }
                                int zoneStart = 0;
                                for (int z = 0; z < nz; z++)
                                {
                                    str(); o += 12;
                                    int lc = (int)BitConverter.ToUInt32(b, o); o += 4;
                                    int ml = BitConverter.ToUInt16(b, o); o += 2;
                                    if (ml >= 8)
                                    {
                                        int mh = (int)BitConverter.ToUInt32(b, o), mw = (int)BitConverter.ToUInt32(b, o + 4);
                                        for (int y = 0; y < mh; y++)
                                            for (int x = 0; x < mw; x++)
                                            {
                                                uint led = BitConverter.ToUInt32(b, o + 8 + 4 * (y * mw + x));
                                                if (led != 0xFFFFFFFF) cells.Add(new[] { zoneStart + (double)led, (x + 0.5) / mw });
                                            }
                                    }
                                    o += ml; zoneStart += lc;
                                }
                                int nl = BitConverter.ToUInt16(b, o); o += 2;
                                for (int k = 0; k < nl; k++) { str(); o += 4; }
                                leds = BitConverter.ToUInt16(b, o);
                                pos = new double[leds];
                                for (int k = 0; k < leds; k++) pos[k] = (k + 0.5) / leds; // no matrix: LED order
                                foreach (var c in cells) if (c[0] < leds) pos[(int)c[0]] = c[1];
                                devIdx = (int)i; devName = name;
                                if (!logged) Log.W("Sync: " + name + " (" + leds + " LEDs" + (cells.Count > 0 ? ", Tastenraster" : "") + ") folgt dem Case, " + (spin ? "Rundlauf" : "feste Farbe"));
                                logged = true;
                            }
                            if (devIdx < 0) throw new Exception("kein Geraet '" + match + "' im OpenRGB-Dienst");
                            send((uint)devIdx, 1100, new byte[0]); // Direct
                            var pkt = new byte[4 + 2 + 4 * leds];
                            BitConverter.GetBytes((uint)pkt.Length).CopyTo(pkt, 0);
                            BitConverter.GetBytes((ushort)leds).CopyTo(pkt, 4);
                            double spacing = 360.0 / spots;
                            while (!stopping)
                            {
                                double phase = 360.0 * (pulseClock.Elapsed.TotalSeconds % period) / period;
                                for (int k = 0; k < leds; k++)
                                {
                                    double v = 1;
                                    if (spin)
                                    {
                                        double x = ((360.0 * pos[k] - phase) % spacing + spacing) % spacing;
                                        double dd = Math.Min(x, spacing - x);
                                        v = baseLevel + (1 - baseLevel) * Math.Exp(-(dd / widthDeg) * (dd / widthDeg));
                                    }
                                    v *= dim;
                                    pkt[6 + 4 * k] = (byte)Math.Round(cr * v); pkt[7 + 4 * k] = (byte)Math.Round(cg * v); pkt[8 + 4 * k] = (byte)Math.Round(cb * v);
                                }
                                send((uint)devIdx, 1050, pkt);
                                Thread.Sleep(spin ? 33 : 2000); // solid: refresh now and then, in case the device was replugged
                            }
                        }
                    }
                    catch (Exception e) { Log.W("Sync " + match + ": " + e.Message + ", neuer Versuch in 10 s"); for (int i = 0; i < 100 && !stopping; i++) Thread.Sleep(100); }
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        static volatile int coolant = -1;
        static double Dim = 1;        // night mode factor for all light
        static string[] spinArgs;     // play options, resent to wireless devices when the dongle appears

        /// Liest die Wassertemperatur der AIO alle 3 s ueber den Funk-Empfaenger.
        static volatile int cpuTemp = -1, gpuTemp = -1;

        // ---- fan curve: temperature -> fan speed in %, for all wireless fans (never the pump)
        static volatile double[][] FanCurve; // points { temp, percent }, sorted by temp
        static volatile string FanSource = "water"; // water, cpu, gpu or max (hottest of all)
        static volatile int fanNowPct = -1;  // percent sent last, -1 = SayRGB does not drive the fans
        static double fanNow = 100;          // percent sent last
        static int fanLogged = -1;

        public class FanGroup { public string Name; public int Rpm, Fans; }
        public static volatile FanGroup[] FanGroups = new FanGroup[0];   // wireless fan groups bound to this PC, read every 3 s

        static string FanTypeName(byte t)
        {
            if (t >= 28 && t <= 31) return "TL";
            if (t == 51 || t == 52 || t == 55 || t == 56) return "TL LCD";
            if (t >= 51 && t <= 58) return "TL V3";
            if (t >= 20 && t <= 26) return "SL";
            if (t >= 36 && t <= 50) return "SL-INF";
            return "fan";
        }

        /// speed profiles for the tray and the status page: id, name, water curve. "off" hands the fans back (factory speed).
        public static readonly string[][] FanPresets =
        {
            new[] { "silent",      "Silent",      "30:15;34:25;38:45;42:75;46:100" },
            new[] { "balanced",    "Balanced",    "28:20;32:30;36:50;40:75;44:100" },
            new[] { "performance", "Performance", "26:35;30:50;34:70;38:90;40:100" },
            new[] { "full",        "Full",        "0:100" },
        };

        public static string FanPresetOf(string curve)
        {
            if (curve == null || curve.Trim().Length == 0 || curve.Trim().Equals("off", StringComparison.OrdinalIgnoreCase)) return "off";
            string c = curve.Replace(" ", "");
            var p = FanPresets.FirstOrDefault(x => x[2] == c);
            return p != null ? p[0] : "custom";
        }

        /// change the fan curve while running, without a restart (the screens keep playing)
        public static void SetFanCurveLive(string curve, string source)
        {
            if (curve == null || FanPresetOf(curve) == "off") { FanCurve = null; fanNowPct = -1; Log.W("Luefter: SayRGB gibt die Steuerung ab"); return; }
            var c = ParseCurve(curve);
            if (source != null) FanSource = source.ToLowerInvariant();
            StartPcTempReader();
            FanCurve = c;
            StartTempReader();
            Log.W("Luefterkurve (" + FanSource + "): " + string.Join("  ", c.Select(p => p[0] + " C = " + p[1] + " %")));
        }

        public static int FanPercent { get { return fanNowPct; } }
        public static string FanSourceName { get { return FanSource; } }

        /// "28:20;32:30;36:50;40:75;44:100" -> points. Below the first point its speed, above the last one its speed.
        static double[][] ParseCurve(string s)
        {
            var pts = s.Split(';', ',').Select(x => x.Trim()).Where(x => x.Length > 0)
                       .Select(x => x.Split(':')).Select(p => new[] { ParseD(p[0]), ParseD(p[1]) })
                       .OrderBy(p => p[0]).ToArray();
            if (pts.Length == 0) throw new ArgumentException("fan-curve ist leer");
            return pts;
        }

        static int FanTemp()
        {
            switch (FanSource)
            {
                case "cpu": return cpuTemp;
                case "gpu": return gpuTemp;
                case "max": return Math.Max(coolant, Math.Max(cpuTemp, gpuTemp));
                default: return coolant > 0 ? coolant : cpuTemp;   // water, CPU if the AIO does not answer
            }
        }

        static double CurveAt(double t)
        {
            var c = FanCurve;
            if (t <= c[0][0]) return c[0][1];
            for (int i = 1; i < c.Length; i++)
                if (t <= c[i][0]) return c[i - 1][1] + (c[i][1] - c[i - 1][1]) * (t - c[i - 1][0]) / (c[i][0] - c[i - 1][0]);
            return c[c.Length - 1][1];
        }

        static void DriveFans(Wireless w)
        {
            int t = FanTemp();
            // no temperature: full speed, safe. Up at once, down slowly (2 % per second) so the fans do not pump.
            double want = t > 0 ? CurveAt(t) : 100;
            fanNow = want >= fanNow ? want : Math.Max(want, fanNow - 2);
            double pct = Math.Max(12, Math.Min(100, fanNow));       // fans need at least 11 %
            byte duty = (byte)Math.Round(pct * 2.55);
            foreach (var d in w.Devices.Where(x => !x.IsAio && x.FanCount > 0 && x.MasterMac.SequenceEqual(w.MasterMac)))
            {
                try { w.SendPwm(d, duty); } catch (Exception e) { Log.W("Luefter " + d.MacStr + ": " + e.Message); }
            }
            int p = (int)Math.Round(pct);
            fanNowPct = p;
            if (Math.Abs(p - fanLogged) >= 5 || (p == 100) != (fanLogged == 100))
            {
                fanLogged = p;
                Log.W("Luefter: " + p + " % bei " + (t > 0 ? t + " C (" + FanSource + ")" : "unbekannter Temperatur") + ", RPM " +
                      string.Join("/", w.Devices.Where(x => !x.IsAio && x.FanCount > 0).Select(x => x.Rpm)));
            }
        }

        static bool pcTempRunning;
        static bool tempReaderRunning;

        /// CPU and GPU temperature for the pump screen, every 2 seconds (CPU needs the tray with admin rights)
        static void StartPcTempReader()
        {
            if (pcTempRunning) return;
            pcTempRunning = true;
            new Thread(() =>
            {
                while (true)
                {
                    try { var c = Sensors.Cpu(); cpuTemp = c.HasValue ? (int)Math.Round(c.Value) : -1; } catch { cpuTemp = -1; }
                    try { var g = Sensors.Gpu(); gpuTemp = g.HasValue ? g.Value : -1; } catch { gpuTemp = -1; }
                    Thread.Sleep(2000);
                }
            }) { IsBackground = true }.Start();
        }

        static void StartTempReader()
        {
            if (tempReaderRunning) return;
            tempReaderRunning = true;
            var t = new Thread(() =>
            {
                bool missing = false; string lastErr = null;
                while (!stopping)
                {
                    try
                    {
                        // dongle came back: send the light to the wireless devices once, then read on
                        if (missing && spinArgs != null && Flag(spinArgs, "--spin") && UsbDev.Find(0x0416, 0x8040).Count > 0)
                        {
                            Log.W("Funk-Dongle eingesteckt, sende Licht");
                            Thread.Sleep(2000);
                            Spin(spinArgs.Concat(new[] { "--wireless-only" }).ToArray());
                        }
                        missing = true;
                        using (var w = new Wireless())
                        {
                            missing = false; lastErr = null;
                            w.Quiet = true;
                            w.FindMaster();
                            for (int tick = 0; !stopping; tick++)
                            {
                                // read every 3 s, fan speed every second (wireless fans go back to full speed when it stays quiet)
                                if (tick % 3 == 0)
                                {
                                    w.Discover();
                                    var aio = w.Devices.FirstOrDefault(x => x.IsAio && x.Coolant > 0);
                                    if (aio != null && aio.Coolant != coolant) { Log.W("Wassertemperatur: " + aio.Coolant + " C"); coolant = aio.Coolant; }
                                    FanGroups = w.Devices.Where(x => !x.IsAio && x.FanCount > 0 && x.MasterMac.SequenceEqual(w.MasterMac))
                                                 .OrderBy(x => x.MacStr, StringComparer.Ordinal)
                                                 .Select(x => new FanGroup { Name = x.FanCount + "x " + FanTypeName(x.FanTypes.FirstOrDefault(b => b != 0)), Rpm = x.Rpm, Fans = x.FanCount })
                                                 .ToArray();
                                }
                                if (FanCurve != null) DriveFans(w);
                                Thread.Sleep(FanCurve != null ? 1000 : 3000);
                                if (FanCurve == null) tick += 2;
                            }
                        }
                    }
                    catch (Exception e)
                    {
                        if (e.Message != lastErr) { Log.W("Funk: " + e.Message + ", pruefe alle 10 s"); lastErr = e.Message; }
                        for (int i = 0; i < 100 && !stopping; i++) Thread.Sleep(100);
                    }
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        static Thread StartPlayer(string path, bool h2, string name, List<byte[]> frames, double fps, int bright)
        {
            return StartPlayer(path, h2, name, frames, fps, bright, null);
        }

        static Thread StartPlayer(string path, bool h2, string name, List<byte[]> frames, double fps, int bright, PumpCycle cycle)
        {
            var t = new Thread(() =>
            {
                if (cycle == null && frames.Count == 0) { Log.W(name + ": keine Bilder"); return; }
                long frameTicks = (long)(Stopwatch.Frequency / fps);
                while (!stopping)
                {
                    Lcd l = null;
                    try
                    {
                        l = new Lcd(path, h2, name);
                        l.Init();
                        if (bright >= 0) l.SetBrightness(bright);
                        var sw = Stopwatch.StartNew();
                        long next = 0;
                        int idx = 0, sent = 0, shownTemp = -1;
                        long lastOverlay = 0, n = cycle != null ? cycle.StartFrame : 0;
                        while (!stopping)
                        {
                            if (cycle == null && h2 && coolant > 0 && (coolant != shownTemp || sw.ElapsedMilliseconds - lastOverlay > 20000))
                            {
                                shownTemp = coolant;
                                l.SendOverlayPng(Img.TempOverlay(480, shownTemp, ""));
                                lastOverlay = sw.ElapsedMilliseconds;
                            }
                            if (cycle != null) l.SendJpeg(cycle.Frame(n++));
                            else { l.SendJpeg(frames[idx]); idx = (idx + 1) % frames.Count; }
                            sent++;
                            if (sent == 300) Log.W(name + ": laeuft (" + (sent * 1000.0 / sw.ElapsedMilliseconds).ToString("0.0") + " fps)");
                            next += frameTicks;
                            long wait = next - sw.ElapsedTicks;
                            if (wait > 0) Thread.Sleep((int)(wait * 1000 / Stopwatch.Frequency));
                            else if (wait < -frameTicks * 10) next = sw.ElapsedTicks;
                        }
                    }
                    catch (Exception e)
                    {
                        Log.W(name + ": " + e.Message + ", neuer Versuch in 5 s");
                    }
                    finally { if (l != null) l.Dispose(); }
                    for (int i = 0; i < 50 && !stopping; i++) Thread.Sleep(100);
                }
            });
            t.IsBackground = false;
            t.Start();
            return t;
        }
    }
}
