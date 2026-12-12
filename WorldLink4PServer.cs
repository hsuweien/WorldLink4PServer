using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace WorldLink4PServer
{
    internal static class Program
    {
        public static int HttpPort = 20100;
        public static int RelayPort = 20101;
        public static string PublicHost = "";
        public static string PublicUrl = "";
        public static string GameAssetsDir = "";
        public static bool Bridge4P = true;
        public static int MaxPlayersPerRoom = 4;
        public static bool Verbose = false;

        private static readonly object LogLock = new object();

        public static void Log(string level, string msg)
        {
            lock (LogLock)
            {
                Console.WriteLine(string.Format("[{0:HH:mm:ss.fff}] [{1}] {2}", DateTime.Now, level, msg));
            }
        }

        private static void LoadConfig(string path)
        {
            if (!File.Exists(path)) return;
            foreach (string rawLine in File.ReadAllLines(path, Encoding.UTF8))
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim();
                string val = line.Substring(eq + 1).Trim().Trim('"');
                int intVal;
                bool boolVal;
                if (string.Equals(key, "HttpPort", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, out intVal))
                    HttpPort = intVal;
                else if (string.Equals(key, "RelayPort", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, out intVal))
                    RelayPort = intVal;
                else if (string.Equals(key, "PublicHost", StringComparison.OrdinalIgnoreCase))
                    PublicHost = val;
                else if (string.Equals(key, "PublicUrl", StringComparison.OrdinalIgnoreCase))
                    PublicUrl = val.TrimEnd('/');
                else if (string.Equals(key, "GameAssetsDir", StringComparison.OrdinalIgnoreCase))
                    GameAssetsDir = val;
                else if (string.Equals(key, "Bridge4P", StringComparison.OrdinalIgnoreCase) && bool.TryParse(val, out boolVal))
                    Bridge4P = boolVal;
                else if (string.Equals(key, "MaxPlayersPerRoom", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, out intVal))
                    MaxPlayersPerRoom = ClampMaxPlayers(intVal);
                else if (string.Equals(key, "Verbose", StringComparison.OrdinalIgnoreCase) && bool.TryParse(val, out boolVal))
                    Verbose = boolVal;
            }
        }

        private static int ClampMaxPlayers(int v)
        {
            if (v < 2) return 2;
            if (v > 4) return 4;
            return v;
        }

        private static void LoadEnv()
        {
            int intVal;
            bool boolVal;
            string v = Environment.GetEnvironmentVariable("HTTP_PORT");
            if (!string.IsNullOrEmpty(v) && int.TryParse(v, out intVal)) HttpPort = intVal;
            v = Environment.GetEnvironmentVariable("RELAY_PORT");
            if (!string.IsNullOrEmpty(v) && int.TryParse(v, out intVal)) RelayPort = intVal;
            v = Environment.GetEnvironmentVariable("PUBLIC_HOST");
            if (!string.IsNullOrEmpty(v)) PublicHost = v.Trim();
            v = Environment.GetEnvironmentVariable("PUBLIC_URL");
            if (!string.IsNullOrEmpty(v)) PublicUrl = v.Trim().TrimEnd('/');
            v = Environment.GetEnvironmentVariable("GAME_ASSETS_DIR");
            if (!string.IsNullOrEmpty(v)) GameAssetsDir = v.Trim();
            v = Environment.GetEnvironmentVariable("BRIDGE_4P");
            if (!string.IsNullOrEmpty(v) && bool.TryParse(v, out boolVal)) Bridge4P = boolVal;
            v = Environment.GetEnvironmentVariable("MAX_PLAYERS");
            if (!string.IsNullOrEmpty(v) && int.TryParse(v, out intVal)) MaxPlayersPerRoom = ClampMaxPlayers(intVal);
            v = Environment.GetEnvironmentVariable("VERBOSE");
            if (!string.IsNullOrEmpty(v) && bool.TryParse(v, out boolVal)) Verbose = boolVal;
        }

        private static void ParseArgs(string[] args)
        {
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                int intVal;
                if (a == "--http-port" && i + 1 < args.Length) int.TryParse(args[++i], out HttpPort);
                else if (a == "--relay-port" && i + 1 < args.Length) int.TryParse(args[++i], out RelayPort);
                else if (a == "--host" && i + 1 < args.Length) PublicHost = args[++i];
                else if (a == "--max-players" && i + 1 < args.Length && int.TryParse(args[++i], out intVal)) MaxPlayersPerRoom = ClampMaxPlayers(intVal);
                else if (a == "--no-bridge") Bridge4P = false;
                else if (a == "--verbose") Verbose = true;
            }
        }

        public static void Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            string cfgPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "server.config.txt");
            LoadConfig(cfgPath);
            LoadEnv();
            ParseArgs(args);

            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }
            MusicDatabase.Load();
            MusicDatabase.StartAutoSync();

            Log("INFO", "==============================================");
            Log("INFO", " WorldLink4PServer v1.6 (Cross-Platform 4P)");
            Log("INFO", " HTTP Lobby & Web UI : port " + HttpPort);
            Log("INFO", " TCP Relay           : port " + RelayPort);
            Log("INFO", " Public Host Override: " + (string.IsNullOrEmpty(PublicHost) ? "(auto from HTTP Host header)" : PublicHost));
            Log("INFO", " 4-Player Auto-Bridge: " + (Bridge4P ? "ENABLED" : "DISABLED") + " (Max " + MaxPlayersPerRoom + " players/room)");
            Log("INFO", " Music Database      : " + MusicDatabase.Count + " songs (arcade-songs.zetaraku.dev)");
            Log("INFO", " Auto-Match New Songs: enabled (cover image comparison)");
            Log("INFO", " Score History (24h) : enabled");
            Log("INFO", "==============================================");

            LobbyState lobby = new LobbyState();
            RelayServer relay = new RelayServer(RelayPort, lobby);
            HttpLobbyServer http = new HttpLobbyServer(HttpPort, RelayPort, PublicHost, lobby, relay);

            Thread relayThread = new Thread(relay.Start) { IsBackground = true, Name = "RelayAccept" };
            Thread httpThread = new Thread(http.Start) { IsBackground = true, Name = "HttpAccept" };
            Thread cleanupThread = new Thread(() =>
            {
                while (true)
                {
                    Thread.Sleep(5000);
                    lobby.CleanupExpired();
                }
            }) { IsBackground = true, Name = "Cleanup" };

            relayThread.Start();
            httpThread.Start();
            cleanupThread.Start();

            Log("INFO", "Server is running. Press Ctrl+C (or docker stop) to stop.");
            ManualResetEvent quit = new ManualResetEvent(false);
            Console.CancelKeyPress += (s, e) => { e.Cancel = true; quit.Set(); };
            AppDomain.CurrentDomain.ProcessExit += (s, e) => { quit.Set(); };
            quit.WaitOne();
            Log("INFO", "Shutting down gracefully...");
        }
    }

    // =========================================================================
    // Zero-Dependency Cross-Platform JSON Codec (.NET Framework 4.x & .NET 8+)
    // =========================================================================
    internal class SimpleJson
    {
        public T Deserialize<T>(string json) where T : class
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            int idx = 0;
            object val = ParseValue(json, ref idx);
            return val as T;
        }

        public string Serialize(object obj)
        {
            StringBuilder sb = new StringBuilder(256);
            WriteValue(sb, obj);
            return sb.ToString();
        }

        private static void WriteValue(StringBuilder sb, object val)
        {
            if (val == null) { sb.Append("null"); return; }
            if (val is string) { WriteString(sb, (string)val); return; }
            if (val is bool) { sb.Append((bool)val ? "true" : "false"); return; }
            if (val is byte || val is sbyte || val is short || val is ushort ||
                val is int || val is uint || val is long || val is ulong)
            {
                sb.Append(Convert.ToString(val, CultureInfo.InvariantCulture));
                return;
            }
            if (val is float || val is double || val is decimal)
            {
                sb.Append(Convert.ToString(val, CultureInfo.InvariantCulture));
                return;
            }
            if (val is IDictionary)
            {
                IDictionary dict = (IDictionary)val;
                sb.Append('{');
                bool first = true;
                foreach (DictionaryEntry de in dict)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteString(sb, de.Key != null ? de.Key.ToString() : "");
                    sb.Append(':');
                    WriteValue(sb, de.Value);
                }
                sb.Append('}');
                return;
            }
            if (val is IEnumerable)
            {
                sb.Append('[');
                bool first = true;
                foreach (object item in (IEnumerable)val)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteValue(sb, item);
                }
                sb.Append(']');
                return;
            }

            // Anonymous types / POCOs
            PropertyInfo[] props = val.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);
            sb.Append('{');
            bool firstProp = true;
            for (int i = 0; i < props.Length; i++)
            {
                if (!props[i].CanRead) continue;
                if (!firstProp) sb.Append(',');
                firstProp = false;
                WriteString(sb, props[i].Name);
                sb.Append(':');
                WriteValue(sb, props[i].GetValue(val, null));
            }
            sb.Append('}');
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            if (s != null)
            {
                for (int i = 0; i < s.Length; i++)
                {
                    char c = s[i];
                    switch (c)
                    {
                        case '"': sb.Append("\\\""); break;
                        case '\\': sb.Append("\\\\"); break;
                        case '\b': sb.Append("\\b"); break;
                        case '\f': sb.Append("\\f"); break;
                        case '\n': sb.Append("\\n"); break;
                        case '\r': sb.Append("\\r"); break;
                        case '\t': sb.Append("\\t"); break;
                        default:
                            if (c < 0x20) sb.AppendFormat("\\u{0:x4}", (int)c);
                            else sb.Append(c);
                            break;
                    }
                }
            }
            sb.Append('"');
        }

        private static void SkipWs(string s, ref int i)
        {
            while (i < s.Length)
            {
                char c = s[i];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n') i++;
                else break;
            }
        }

        private static object ParseValue(string s, ref int i)
        {
            SkipWs(s, ref i);
            if (i >= s.Length) return null;
            char c = s[i];
            if (c == '{') return ParseObject(s, ref i);
            if (c == '[') return ParseArray(s, ref i);
            if (c == '"') return ParseString(s, ref i);
            if (c == 't' && i + 4 <= s.Length && s.Substring(i, 4) == "true") { i += 4; return true; }
            if (c == 'f' && i + 5 <= s.Length && s.Substring(i, 5) == "false") { i += 5; return false; }
            if (c == 'n' && i + 4 <= s.Length && s.Substring(i, 4) == "null") { i += 4; return null; }
            return ParseNumber(s, ref i);
        }

        private static Dictionary<string, object> ParseObject(string s, ref int i)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            i++; // skip '{'
            while (i < s.Length)
            {
                SkipWs(s, ref i);
                if (i >= s.Length) break;
                if (s[i] == '}') { i++; break; }
                if (s[i] == ',') { i++; continue; }
                string key = ParseString(s, ref i);
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ':') i++;
                object val = ParseValue(s, ref i);
                d[key] = val;
            }
            return d;
        }

        private static List<object> ParseArray(string s, ref int i)
        {
            List<object> list = new List<object>();
            i++; // skip '['
            while (i < s.Length)
            {
                SkipWs(s, ref i);
                if (i >= s.Length) break;
                if (s[i] == ']') { i++; break; }
                if (s[i] == ',') { i++; continue; }
                list.Add(ParseValue(s, ref i));
            }
            return list;
        }

        private static string ParseString(string s, ref int i)
        {
            if (i >= s.Length || s[i] != '"') return "";
            i++; // skip '"'
            StringBuilder sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') break;
                if (c == '\\' && i < s.Length)
                {
                    char e = s[i++];
                    switch (e)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (i + 4 <= s.Length)
                            {
                                int code;
                                if (int.TryParse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                                    sb.Append((char)code);
                                i += 4;
                            }
                            break;
                        default: sb.Append(e); break;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        private static object ParseNumber(string s, ref int i)
        {
            int start = i;
            bool isFloat = false;
            while (i < s.Length)
            {
                char c = s[i];
                if ((c >= '0' && c <= '9') || c == '-' || c == '+') { i++; }
                else if (c == '.' || c == 'e' || c == 'E') { isFloat = true; i++; }
                else break;
            }
            if (i == start) { i++; return null; }
            string num = s.Substring(start, i - start);
            if (!isFloat)
            {
                long lv;
                if (long.TryParse(num, NumberStyles.Integer, CultureInfo.InvariantCulture, out lv))
                {
                    if (lv >= int.MinValue && lv <= int.MaxValue) return (int)lv;
                    return lv;
                }
            }
            double dv;
            if (double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out dv)) return dv;
            return 0;
        }
    }

    // =========================================================================
    // Pure-C# PNG Decoder + 8x8 RGB Fingerprint (for cover-based new song match)
    // =========================================================================
    internal static class PngFingerprint
    {
        public static byte[] ComputeRgb8x8(byte[] png)
        {
            if (png == null || png.Length < 33) return null;
            if (png[0] != 0x89 || png[1] != 0x50 || png[2] != 0x4E || png[3] != 0x47 ||
                png[4] != 0x0D || png[5] != 0x0A || png[6] != 0x1A || png[7] != 0x0A)
                return null;

            int width = 0, height = 0, bitDepth = 0, colorType = 0, interlace = 0;
            byte[] palette = null;
            byte[] raw;

            using (MemoryStream idat = new MemoryStream())
            {
                int pos = 8;
                while (pos + 12 <= png.Length)
                {
                    int len = (png[pos] << 24) | (png[pos + 1] << 16) | (png[pos + 2] << 8) | png[pos + 3];
                    if (len < 0 || pos + 12 + len > png.Length) break;
                    string type = "" + (char)png[pos + 4] + (char)png[pos + 5] + (char)png[pos + 6] + (char)png[pos + 7];
                    int dataOff = pos + 8;

                    if (type == "IHDR" && len >= 13)
                    {
                        width = (png[dataOff] << 24) | (png[dataOff + 1] << 16) | (png[dataOff + 2] << 8) | png[dataOff + 3];
                        height = (png[dataOff + 4] << 24) | (png[dataOff + 5] << 16) | (png[dataOff + 6] << 8) | png[dataOff + 7];
                        bitDepth = png[dataOff + 8];
                        colorType = png[dataOff + 9];
                        interlace = png[dataOff + 12];
                    }
                    else if (type == "PLTE")
                    {
                        palette = new byte[len];
                        Array.Copy(png, dataOff, palette, 0, len);
                    }
                    else if (type == "IDAT")
                    {
                        idat.Write(png, dataOff, len);
                    }
                    else if (type == "IEND")
                    {
                        break;
                    }
                    pos += 12 + len;
                }

                if (width <= 0 || height <= 0 || width > 4096 || height > 4096) return null;
                if (bitDepth != 8 || interlace != 0) return null;

                int bpp;
                switch (colorType)
                {
                    case 0: bpp = 1; break;
                    case 2: bpp = 3; break;
                    case 3: bpp = 1; break;
                    case 4: bpp = 2; break;
                    case 6: bpp = 4; break;
                    default: return null;
                }

                byte[] zData = idat.ToArray();
                if (zData.Length < 6) return null;
                int zOff = ((zData[1] & 0x20) != 0) ? 6 : 2;
                if (zOff >= zData.Length) return null;

                int stride = width * bpp;
                using (MemoryStream comp = new MemoryStream(zData, zOff, zData.Length - zOff))
                using (DeflateStream ds = new DeflateStream(comp, CompressionMode.Decompress))
                using (MemoryStream dec = new MemoryStream((stride + 1) * height))
                {
                    byte[] buf = new byte[16384];
                    int n;
                    while ((n = ds.Read(buf, 0, buf.Length)) > 0) dec.Write(buf, 0, n);
                    raw = dec.ToArray();
                }

                if (raw.Length < (stride + 1) * height) return null;

                byte[] prev = new byte[stride];
                byte[] cur = new byte[stride];
                long[] sumR = new long[64];
                long[] sumG = new long[64];
                long[] sumB = new long[64];
                long[] cnt = new long[64];

                for (int y = 0; y < height; y++)
                {
                    int rowOff = y * (stride + 1);
                    byte filter = raw[rowOff];
                    for (int x = 0; x < stride; x++)
                    {
                        byte v = raw[rowOff + 1 + x];
                        byte a = (x >= bpp) ? cur[x - bpp] : (byte)0;
                        byte b = prev[x];
                        byte c = (x >= bpp) ? prev[x - bpp] : (byte)0;
                        switch (filter)
                        {
                            case 0: cur[x] = v; break;
                            case 1: cur[x] = (byte)(v + a); break;
                            case 2: cur[x] = (byte)(v + b); break;
                            case 3: cur[x] = (byte)(v + ((a + b) >> 1)); break;
                            case 4: cur[x] = (byte)(v + Paeth(a, b, c)); break;
                            default: cur[x] = v; break;
                        }
                    }

                    int gy = (y * 8) / height;
                    if (gy > 7) gy = 7;
                    for (int px = 0; px < width; px++)
                    {
                        int r = 0, g = 0, b = 0;
                        int o = px * bpp;
                        if (colorType == 2 || colorType == 6) { r = cur[o]; g = cur[o + 1]; b = cur[o + 2]; }
                        else if (colorType == 0 || colorType == 4) { r = g = b = cur[o]; }
                        else if (colorType == 3 && palette != null)
                        {
                            int pi = cur[o] * 3;
                            if (pi + 2 < palette.Length) { r = palette[pi]; g = palette[pi + 1]; b = palette[pi + 2]; }
                        }
                        int gx = (px * 8) / width;
                        if (gx > 7) gx = 7;
                        int gi = gy * 8 + gx;
                        sumR[gi] += r; sumG[gi] += g; sumB[gi] += b; cnt[gi]++;
                    }

                    byte[] tmp = prev; prev = cur; cur = tmp;
                }

                byte[] fp = new byte[192];
                for (int i = 0; i < 64; i++)
                {
                    long c = cnt[i] > 0 ? cnt[i] : 1;
                    fp[i * 3] = (byte)(sumR[i] / c);
                    fp[i * 3 + 1] = (byte)(sumG[i] / c);
                    fp[i * 3 + 2] = (byte)(sumB[i] / c);
                }
                return fp;
            }
        }

        private static byte Paeth(byte a, byte b, byte c)
        {
            int p = a + b - c;
            int pa = Math.Abs(p - a);
            int pb = Math.Abs(p - b);
            int pc = Math.Abs(p - c);
            if (pa <= pb && pa <= pc) return a;
            if (pb <= pc) return b;
            return c;
        }

        public static double CalcMae(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != 192 || b.Length != 192) return 999.0;
            int sum = 0;
            for (int i = 0; i < 192; i++) sum += Math.Abs(a[i] - b[i]);
            return sum / 192.0;
        }
    }

    // =========================================================================
    // Music Metadata & Cover Lookup (loaded from music_db.json)
    // =========================================================================
    internal class MusicMeta
    {
        public string Title;
        public string Artist;
        public int JacketId;
        public string ZetarakuImage;
        public string ImageFile;
        public string Bpm;
        public string Category;
    }

    internal class ZetarakuCandidate
    {
        public string Title;
        public string Artist;
        public string Bpm;
        public string Category;
        public string ImageName;
        public string ReleaseDate;
    }

    internal static class MusicDatabase
    {
        private const string ZetarakuDataUrl = "https://dp4p6x0xfi5o9.cloudfront.net/maimai/data.json";
        private const string ZetarakuCoverBase = "https://dp4p6x0xfi5o9.cloudfront.net/maimai/img/cover/";
        private const string LxnsSongListUrl = "https://maimai.lxns.net/api/v0/maimai/song/list";
        private const int AutoSyncIntervalMs = 6 * 60 * 60 * 1000; // 6 hours
        private const long AutoMatchCooldownIntervalMs = 5 * 60 * 1000; // 5 minutes
        private const long ZetarakuFreshWindowMs = 3 * 60 * 1000; // 3 minutes

        private static readonly object _lock = new object();
        private static readonly Dictionary<int, MusicMeta> _byId = new Dictionary<int, MusicMeta>();
        private static readonly Dictionary<int, MusicMeta> _autoMatched = new Dictionary<int, MusicMeta>();
        private static readonly Dictionary<string, byte[]> _candFpCache = new Dictionary<string, byte[]>();
        private static readonly Dictionary<int, long> _autoMatchCooldownMs = new Dictionary<int, long>();
        private static readonly HashSet<int> _autoMatchInFlight = new HashSet<int>();
        private static List<ZetarakuCandidate> _unmatchedZetaraku = new List<ZetarakuCandidate>();
        private static long _lastZetarakuSyncMs = 0;
        private static string _coversDir = "";
        private static string _autoDbPath = "";
        private static int _syncing = 0;

        public static int Count { get { lock (_lock) { return _byId.Count; } } }
        public static string CoversDir { get { return _coversDir; } }

        public static void Load()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            _coversDir = Path.Combine(baseDir, "covers");
            string dataDir = Environment.GetEnvironmentVariable("DATA_DIR");
            if (string.IsNullOrEmpty(dataDir)) dataDir = baseDir;
            try { if (!Directory.Exists(dataDir)) Directory.CreateDirectory(dataDir); } catch { dataDir = baseDir; }
            _autoDbPath = Path.Combine(dataDir, "music_db_auto.json");

            string dbPath = Path.Combine(baseDir, "music_db.json");
            if (!File.Exists(dbPath))
            {
                string cwdPath = Path.Combine(Environment.CurrentDirectory, "music_db.json");
                if (File.Exists(cwdPath))
                {
                    dbPath = cwdPath;
                    _coversDir = Path.Combine(Environment.CurrentDirectory, "covers");
                }
            }
            if (File.Exists(dbPath))
            {
                LoadFromJsonFile(dbPath, false);
            }
            if (File.Exists(_autoDbPath))
            {
                int loadedAuto = LoadFromJsonFile(_autoDbPath, true);
                if (loadedAuto > 0)
                    Program.Log("MUSIC", "Loaded " + loadedAuto + " auto-matched song(s) from music_db_auto.json");
            }
            if (!string.IsNullOrEmpty(Program.GameAssetsDir))
            {
                ScanGameAssetsDir(Program.GameAssetsDir);
            }
        }

        private static int LoadFromJsonFile(string dbPath, bool trackAsAutoMatched)
        {
            int count = 0;
            try
            {
                string text = File.ReadAllText(dbPath, Encoding.UTF8);
                SimpleJson sj = new SimpleJson();
                Dictionary<string, object> root = sj.Deserialize<Dictionary<string, object>>(text);
                if (root == null) return 0;
                lock (_lock)
                {
                    foreach (KeyValuePair<string, object> kv in root)
                    {
                        int id;
                        if (!int.TryParse(kv.Key, out id)) continue;
                        Dictionary<string, object> entry = kv.Value as Dictionary<string, object>;
                        if (entry == null) continue;
                        string title = entry.ContainsKey("t") && entry["t"] != null ? entry["t"].ToString() : ("曲目 #" + id);
                        string artist = entry.ContainsKey("a") && entry["a"] != null ? entry["a"].ToString() : "";
                        int jid = (entry.ContainsKey("j") && entry["j"] != null) ? Convert.ToInt32(entry["j"]) : (id % 10000);
                        string zImg = entry.ContainsKey("z") && entry["z"] != null ? entry["z"].ToString() : "";
                        string img = entry.ContainsKey("i") && entry["i"] != null ? entry["i"].ToString() : "";
                        string bpm = entry.ContainsKey("b") && entry["b"] != null ? entry["b"].ToString() : "";
                        string cat = entry.ContainsKey("c") && entry["c"] != null ? entry["c"].ToString() : "";
                        MusicMeta meta = new MusicMeta
                        {
                            Title = title, Artist = artist, JacketId = jid,
                            ZetarakuImage = zImg, ImageFile = img, Bpm = bpm, Category = cat
                        };
                        _byId[id] = meta;
                        if (trackAsAutoMatched) _autoMatched[id] = meta;
                        count++;
                    }
                }
            }
            catch (Exception ex)
            {
                Program.Log("WARN", "Failed to load " + Path.GetFileName(dbPath) + ": " + ex.Message);
            }
            return count;
        }

        private static void SaveAutoMatchedLocked()
        {
            if (string.IsNullOrEmpty(_autoDbPath)) return;
            try
            {
                Dictionary<string, object> root = new Dictionary<string, object>();
                foreach (KeyValuePair<int, MusicMeta> kv in _autoMatched)
                {
                    MusicMeta m = kv.Value;
                    Dictionary<string, object> d = new Dictionary<string, object>
                    {
                        { "t", m.Title ?? "" },
                        { "a", m.Artist ?? "" },
                        { "j", m.JacketId }
                    };
                    if (!string.IsNullOrEmpty(m.ZetarakuImage)) d["z"] = m.ZetarakuImage;
                    if (!string.IsNullOrEmpty(m.ImageFile)) d["i"] = m.ImageFile;
                    if (!string.IsNullOrEmpty(m.Bpm)) d["b"] = m.Bpm;
                    if (!string.IsNullOrEmpty(m.Category)) d["c"] = m.Category;
                    root[kv.Key.ToString()] = d;
                }
                string json = new SimpleJson().Serialize(root);
                string tmp = _autoDbPath + ".tmp";
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                if (File.Exists(_autoDbPath)) File.Delete(_autoDbPath);
                File.Move(tmp, _autoDbPath);
            }
            catch { }
        }

        public static int ScanGameAssetsDir(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return 0;
            int added = 0;
            try
            {
                string[] xmls = Directory.GetFiles(dir, "Music.xml", SearchOption.AllDirectories);
                Regex rxName = new Regex("<name>\\s*<id>(\\d+)</id>\\s*<str>([^<]*)</str>", RegexOptions.Singleline);
                Regex rxArtist = new Regex("<artistName>\\s*<id>\\d+</id>\\s*<str>([^<]*)</str>", RegexOptions.Singleline);
                Regex rxGenre = new Regex("<genreName>\\s*<id>\\d+</id>\\s*<str>([^<]*)</str>", RegexOptions.Singleline);
                Regex rxCue = new Regex("<cueName>\\s*<id>(\\d+)</id>", RegexOptions.Singleline);
                Regex rxBpm = new Regex("<bpm>([^<]+)</bpm>", RegexOptions.Singleline);

                lock (_lock)
                {
                    foreach (string f in xmls)
                    {
                        try
                        {
                            string xml = File.ReadAllText(f, Encoding.UTF8);
                            Match mName = rxName.Match(xml);
                            if (!mName.Success) continue;
                            int id;
                            if (!int.TryParse(mName.Groups[1].Value, out id)) continue;
                            string title = DecodeXmlEntities(mName.Groups[2].Value);
                            Match mArt = rxArtist.Match(xml);
                            string artist = mArt.Success ? DecodeXmlEntities(mArt.Groups[1].Value) : "";
                            Match mGen = rxGenre.Match(xml);
                            string cat = mGen.Success ? DecodeXmlEntities(mGen.Groups[1].Value) : "";
                            Match mBpm = rxBpm.Match(xml);
                            string bpm = mBpm.Success ? mBpm.Groups[1].Value.Trim() : "";
                            int jid = id % 10000;
                            Match mCue = rxCue.Match(xml);
                            int cue;
                            if (mCue.Success && int.TryParse(mCue.Groups[1].Value, out cue) && cue > 0 && (id >= 100000 || jid == 0))
                                jid = cue % 10000;

                            MusicMeta existing;
                            if (!_byId.TryGetValue(id, out existing))
                            {
                                _byId[id] = new MusicMeta { Title = title, Artist = artist, JacketId = jid, ZetarakuImage = "", ImageFile = "", Bpm = bpm, Category = cat };
                                added++;
                            }
                            else
                            {
                                existing.Title = title;
                                if (!string.IsNullOrEmpty(artist)) existing.Artist = artist;
                                if (string.IsNullOrEmpty(existing.Bpm)) existing.Bpm = bpm;
                                if (string.IsNullOrEmpty(existing.Category)) existing.Category = cat;
                            }
                        }
                        catch { }
                    }
                }
                if (added > 0) Program.Log("MUSIC", "Scanned GameAssetsDir: added " + added + " new song(s) from Music.xml");
            }
            catch (Exception ex)
            {
                Program.Log("WARN", "ScanGameAssetsDir error: " + ex.Message);
            }
            return added;
        }

        private static string DecodeXmlEntities(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("&amp;", "&").Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"").Replace("&apos;", "'");
        }

        public static void StartAutoSync()
        {
            Thread t = new Thread(() =>
            {
                Thread.Sleep(2000);
                while (true)
                {
                    SyncOnlineNow();
                    Thread.Sleep(AutoSyncIntervalMs);
                }
            }) { IsBackground = true, Name = "MusicAutoSync" };
            t.Start();
        }

        public static string SyncOnlineNow()
        {
            if (Interlocked.CompareExchange(ref _syncing, 1, 0) != 0) return "already syncing";
            try
            {
                if (!string.IsNullOrEmpty(Program.GameAssetsDir)) ScanGameAssetsDir(Program.GameAssetsDir);

                int lxnsAdded = 0;
                int zetarakuMatched = 0;
                SimpleJson sj = new SimpleJson();

                // 1) Pull latest numeric song IDs from LXNS (optional, non-fatal)
                string lxnsText = HttpDownloadUtf8(LxnsSongListUrl, 12000);
                if (!string.IsNullOrEmpty(lxnsText))
                {
                    Dictionary<string, object> lRoot = sj.Deserialize<Dictionary<string, object>>(lxnsText);
                    IList lSongs = lRoot != null && lRoot.ContainsKey("songs") ? lRoot["songs"] as IList : null;
                    if (lSongs != null)
                    {
                        lock (_lock)
                        {
                            foreach (object obj in lSongs)
                            {
                                Dictionary<string, object> d = obj as Dictionary<string, object>;
                                if (d == null) continue;
                                int id = WireMechaInfo.GetInt(d, "id");
                                if (id <= 0) continue;
                                string title = d.ContainsKey("title") && d["title"] != null ? d["title"].ToString() : "";
                                if (string.IsNullOrEmpty(title)) continue;
                                string artist = d.ContainsKey("artist") && d["artist"] != null ? d["artist"].ToString() : "";
                                string genre = d.ContainsKey("genre") && d["genre"] != null ? d["genre"].ToString() : "";
                                string bpm = d.ContainsKey("bpm") && d["bpm"] != null ? d["bpm"].ToString() : "";
                                if (!_byId.ContainsKey(id))
                                {
                                    _byId[id] = new MusicMeta { Title = title, Artist = artist, JacketId = id % 10000, ZetarakuImage = "", ImageFile = "", Bpm = bpm, Category = genre };
                                    lxnsAdded++;
                                }
                            }
                        }
                    }
                }

                // 2) Pull latest metadata & covers from arcade-songs.zetaraku.dev
                string zText = HttpDownloadUtf8(ZetarakuDataUrl, 15000);
                if (!string.IsNullOrEmpty(zText))
                {
                    Dictionary<string, object> zRoot = sj.Deserialize<Dictionary<string, object>>(zText);
                    IList zSongs = zRoot != null && zRoot.ContainsKey("songs") ? zRoot["songs"] as IList : null;
                    if (zSongs != null)
                    {
                        Dictionary<string, Dictionary<string, object>> byTA = new Dictionary<string, Dictionary<string, object>>();
                        Dictionary<string, Dictionary<string, object>> byT = new Dictionary<string, Dictionary<string, object>>();
                        foreach (object obj in zSongs)
                        {
                            Dictionary<string, object> s = obj as Dictionary<string, object>;
                            if (s == null) continue;
                            string t = s.ContainsKey("title") && s["title"] != null ? s["title"].ToString() : "";
                            string a = s.ContainsKey("artist") && s["artist"] != null ? s["artist"].ToString() : "";
                            if (string.IsNullOrEmpty(t)) continue;
                            byTA[t + "|" + a] = s;
                            if (!byT.ContainsKey(t)) byT[t] = s;
                        }
                        lock (_lock)
                        {
                            HashSet<string> knownTitles = new HashSet<string>();
                            foreach (MusicMeta m in _byId.Values)
                            {
                                if (!string.IsNullOrEmpty(m.Title)) knownTitles.Add(m.Title);
                                Dictionary<string, object> hit;
                                if (!byTA.TryGetValue((m.Title ?? "") + "|" + (m.Artist ?? ""), out hit))
                                    byT.TryGetValue(m.Title ?? "", out hit);
                                if (hit == null) continue;
                                zetarakuMatched++;
                                if (hit.ContainsKey("imageName") && hit["imageName"] != null)
                                    m.ZetarakuImage = hit["imageName"].ToString();
                                if (hit.ContainsKey("bpm") && hit["bpm"] != null)
                                    m.Bpm = hit["bpm"].ToString();
                                if (hit.ContainsKey("category") && hit["category"] != null)
                                    m.Category = hit["category"].ToString();
                            }

                            List<ZetarakuCandidate> unmatched = new List<ZetarakuCandidate>();
                            HashSet<string> seenImgs = new HashSet<string>();
                            foreach (object obj in zSongs)
                            {
                                Dictionary<string, object> s = obj as Dictionary<string, object>;
                                if (s == null) continue;
                                string t = s.ContainsKey("title") && s["title"] != null ? s["title"].ToString() : "";
                                string img = s.ContainsKey("imageName") && s["imageName"] != null ? s["imageName"].ToString() : "";
                                if (string.IsNullOrEmpty(t) || string.IsNullOrEmpty(img)) continue;
                                if (knownTitles.Contains(t)) continue;
                                if (!seenImgs.Add(img)) continue;
                                string a = s.ContainsKey("artist") && s["artist"] != null ? s["artist"].ToString() : "";
                                string b = s.ContainsKey("bpm") && s["bpm"] != null ? s["bpm"].ToString() : "";
                                string c = s.ContainsKey("category") && s["category"] != null ? s["category"].ToString() : "";
                                string rel = s.ContainsKey("releaseDate") && s["releaseDate"] != null ? s["releaseDate"].ToString() : "";
                                unmatched.Add(new ZetarakuCandidate
                                {
                                    Title = t, Artist = a, Bpm = b, Category = c, ImageName = img, ReleaseDate = rel
                                });
                            }
                            unmatched.Sort((x, y) => string.Compare(y.ReleaseDate ?? "", x.ReleaseDate ?? "", StringComparison.Ordinal));
                            _unmatchedZetaraku = unmatched;
                            _lastZetarakuSyncMs = LobbyState.NowMs();
                            _autoMatchCooldownMs.Clear();
                        }
                    }
                }

                string msg = string.Format("Online music sync done: total={0}, zetarakuMatched={1}, lxnsAdded={2}, unmatchedCands={3}",
                    Count, zetarakuMatched, lxnsAdded, _unmatchedZetaraku.Count);
                if (zetarakuMatched > 0 || lxnsAdded > 0) Program.Log("MUSIC", msg);
                return msg;
            }
            catch (Exception ex)
            {
                if (Program.Verbose) Program.Log("MUSIC", "Online sync skipped: " + ex.Message);
                return "sync skipped: " + ex.Message;
            }
            finally
            {
                Interlocked.Exchange(ref _syncing, 0);
            }
        }

        private static string HttpDownloadUtf8(string url, int timeoutMs)
        {
            byte[] b = HttpDownloadBytes(url, timeoutMs);
            return b != null ? Encoding.UTF8.GetString(b) : null;
        }

        private static byte[] HttpDownloadBytes(string url, int timeoutMs)
        {
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.UserAgent = "WorldLink4PServer/1.6";
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (Stream st = resp.GetResponseStream())
                using (MemoryStream ms = new MemoryStream())
                {
                    byte[] buf = new byte[16384];
                    int n;
                    while ((n = st.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                    return ms.ToArray();
                }
            }
            catch
            {
                return null;
            }
        }

        public static MusicMeta Lookup(int musicId)
        {
            lock (_lock)
            {
                MusicMeta m;
                if (_byId.TryGetValue(musicId, out m)) return m;
                int mod = musicId % 10000;
                if (_byId.TryGetValue(mod, out m)) return m;
                if (_byId.TryGetValue(mod + 10000, out m)) return m;
                if (musicId > 0) TriggerJacketAutoMatchLocked(musicId);
                return new MusicMeta { Title = "曲目 #" + musicId, Artist = "", JacketId = mod, ZetarakuImage = "", ImageFile = "", Bpm = "", Category = "" };
            }
        }

        private static void TriggerJacketAutoMatchLocked(int musicId)
        {
            if (_autoMatchInFlight.Contains(musicId)) return;
            long now = LobbyState.NowMs();
            long lastAttempt;
            if (_autoMatchCooldownMs.TryGetValue(musicId, out lastAttempt) && (now - lastAttempt) < AutoMatchCooldownIntervalMs)
                return;

            _autoMatchInFlight.Add(musicId);
            _autoMatchCooldownMs[musicId] = now;
            ThreadPool.QueueUserWorkItem(_ => ResolveUnknownByJacket(musicId));
        }

        private static void ResolveUnknownByJacket(int musicId)
        {
            try
            {
                bool needSync;
                lock (_lock)
                {
                    if (_byId.ContainsKey(musicId)) return;
                    needSync = _unmatchedZetaraku.Count == 0 || (LobbyState.NowMs() - _lastZetarakuSyncMs) > ZetarakuFreshWindowMs;
                }

                if (needSync)
                {
                    SyncOnlineNow();
                    lock (_lock)
                    {
                        if (_byId.ContainsKey(musicId)) return;
                    }
                }

                int jacketId = musicId % 10000;
                List<string> targetUrls = new List<string>
                {
                    "https://assets2.lxns.net/maimai/jacket/" + jacketId + ".png",
                    "https://www.diving-fish.com/covers/" + musicId.ToString("D5") + ".png"
                };
                if (jacketId != musicId)
                    targetUrls.Add("https://www.diving-fish.com/covers/" + jacketId.ToString("D5") + ".png");

                byte[] targetFp = null;
                for (int i = 0; i < targetUrls.Count; i++)
                {
                    byte[] imgBytes = HttpDownloadBytes(targetUrls[i], 10000);
                    if (imgBytes == null) continue;
                    targetFp = PngFingerprint.ComputeRgb8x8(imgBytes);
                    if (targetFp != null) break;
                }
                if (targetFp == null)
                {
                    if (Program.Verbose) Program.Log("MUSIC", "Auto-match #" + musicId + ": target cover not available/decodable yet.");
                    return;
                }

                List<ZetarakuCandidate> cands;
                lock (_lock)
                {
                    int limit = Math.Min(60, _unmatchedZetaraku.Count);
                    cands = new List<ZetarakuCandidate>(limit);
                    for (int i = 0; i < limit; i++) cands.Add(_unmatchedZetaraku[i]);
                }

                ZetarakuCandidate bestCand = null;
                double bestMae = 999.0;
                double secondBestMae = 999.0;

                for (int i = 0; i < cands.Count; i++)
                {
                    ZetarakuCandidate cand = cands[i];
                    byte[] candFp;
                    bool hasCached;
                    lock (_lock)
                    {
                        hasCached = _candFpCache.TryGetValue(cand.ImageName, out candFp);
                    }
                    if (!hasCached)
                    {
                        byte[] cb = HttpDownloadBytes(ZetarakuCoverBase + cand.ImageName, 10000);
                        candFp = cb != null ? PngFingerprint.ComputeRgb8x8(cb) : new byte[0];
                        if (candFp == null) candFp = new byte[0];
                        lock (_lock) { _candFpCache[cand.ImageName] = candFp; }
                    }
                    if (candFp == null || candFp.Length != 192) continue;

                    double mae = PngFingerprint.CalcMae(targetFp, candFp);
                    if (mae < bestMae)
                    {
                        secondBestMae = bestMae;
                        bestMae = mae;
                        bestCand = cand;
                    }
                    else if (mae < secondBestMae)
                    {
                        secondBestMae = mae;
                    }
                    if (bestMae < 4.0) break;
                }

                if (bestCand != null && bestMae < 15.0 && (bestMae < 6.0 || (secondBestMae - bestMae) >= 12.0))
                {
                    MusicMeta meta = new MusicMeta
                    {
                        Title = bestCand.Title,
                        Artist = bestCand.Artist,
                        JacketId = jacketId,
                        ZetarakuImage = bestCand.ImageName,
                        ImageFile = "",
                        Bpm = bestCand.Bpm,
                        Category = bestCand.Category
                    };
                    lock (_lock)
                    {
                        _byId[musicId] = meta;
                        _autoMatched[musicId] = meta;
                        _unmatchedZetaraku.RemoveAll(x => x.ImageName == bestCand.ImageName);
                        SaveAutoMatchedLocked();
                    }
                    Program.Log("MUSIC", string.Format("[AUTO-MATCH] #{0} => {1} ({2}) [MAE={3:F2}]",
                        musicId, meta.Title, meta.Artist, bestMae));
                }
                else if (Program.Verbose)
                {
                    Program.Log("MUSIC", string.Format("Auto-match #{0}: no confident match (best={1}, MAE={2:F2}, 2nd={3:F2})",
                        musicId, bestCand != null ? bestCand.Title : "none", bestMae, secondBestMae));
                }
            }
            catch (Exception ex)
            {
                if (Program.Verbose) Program.Log("MUSIC", "Auto-match #" + musicId + " error: " + ex.Message);
            }
            finally
            {
                lock (_lock) { _autoMatchInFlight.Remove(musicId); }
            }
        }

        public static string GetChartType(int musicId)
        {
            if (musicId >= 100000) return "宴";
            if (musicId >= 10000) return "DX";
            return "STD";
        }

        public static List<string> GetCoverUrls(int musicId, MusicMeta meta)
        {
            List<string> urls = new List<string>();
            int jacketId = meta != null ? meta.JacketId : (musicId % 10000);
            if (Directory.Exists(_coversDir))
            {
                string[] candidates = new string[]
                {
                    jacketId + ".png", jacketId + ".jpg",
                    jacketId.ToString("D5") + ".png", jacketId.ToString("D5") + ".jpg",
                    musicId + ".png", musicId + ".jpg",
                    musicId.ToString("D5") + ".png", musicId.ToString("D5") + ".jpg"
                };
                for (int i = 0; i < candidates.Length; i++)
                {
                    if (File.Exists(Path.Combine(_coversDir, candidates[i])))
                    {
                        urls.Add("/covers/" + candidates[i]);
                        break;
                    }
                }
            }
            if (meta != null && !string.IsNullOrEmpty(meta.ZetarakuImage))
            {
                urls.Add(ZetarakuCoverBase + meta.ZetarakuImage);
            }
            if (meta != null && !string.IsNullOrEmpty(meta.ImageFile))
            {
                urls.Add("https://otoge-db.net/maimai/jacket/" + meta.ImageFile);
                urls.Add("https://maimaidx.jp/maimai-mobile/img/Music/" + meta.ImageFile);
            }
            urls.Add("https://assets2.lxns.net/maimai/jacket/" + jacketId + ".png");
            urls.Add("https://www.diving-fish.com/covers/" + musicId.ToString("D5") + ".png");
            if (jacketId != musicId)
                urls.Add("https://www.diving-fish.com/covers/" + jacketId.ToString("D5") + ".png");
            return urls;
        }
    }

    // =========================================================================
    // 24-Hour Match Score History Store (persisted to scores_history.json)
    // =========================================================================
    internal class ScoreHistoryStore
    {
        public const long RetentionMs = 24L * 60L * 60L * 1000L;
        private const int MaxStoredMatches = 200;

        private readonly object _lock = new object();
        private readonly List<Dictionary<string, object>> _matches = new List<Dictionary<string, object>>();
        private readonly string _filePath;
        private static readonly SimpleJson Json = new SimpleJson();

        public ScoreHistoryStore()
        {
            string dataDir = Environment.GetEnvironmentVariable("DATA_DIR");
            if (string.IsNullOrEmpty(dataDir)) dataDir = AppDomain.CurrentDomain.BaseDirectory;
            try { if (!Directory.Exists(dataDir)) Directory.CreateDirectory(dataDir); } catch { dataDir = AppDomain.CurrentDomain.BaseDirectory; }
            _filePath = Path.Combine(dataDir, "scores_history.json");
            LoadFromDisk();
        }

        private void LoadFromDisk()
        {
            lock (_lock)
            {
                if (!File.Exists(_filePath)) return;
                try
                {
                    string raw = File.ReadAllText(_filePath, Encoding.UTF8);
                    List<object> list = Json.Deserialize<List<object>>(raw);
                    if (list == null) return;
                    long cutoff = LobbyState.NowMs() - RetentionMs;
                    foreach (object item in list)
                    {
                        Dictionary<string, object> d = item as Dictionary<string, object>;
                        if (d == null) continue;
                        long ts = GetLong(d, "timestampMs");
                        if (ts >= cutoff) _matches.Add(d);
                    }
                    Program.Log("SCORE", "Loaded " + _matches.Count + " recent match record(s) from scores_history.json");
                }
                catch (Exception ex)
                {
                    Program.Log("WARN", "Failed to load scores_history.json: " + ex.Message);
                }
            }
        }

        public void UpsertMatch(Dictionary<string, object> record)
        {
            if (record == null) return;
            lock (_lock)
            {
                PruneExpiredLocked();
                string id = record.ContainsKey("matchId") && record["matchId"] != null ? record["matchId"].ToString() : "";
                int existingIdx = -1;
                if (!string.IsNullOrEmpty(id))
                {
                    for (int i = 0; i < _matches.Count; i++)
                    {
                        object v;
                        if (_matches[i].TryGetValue("matchId", out v) && v != null && v.ToString() == id)
                        {
                            existingIdx = i;
                            break;
                        }
                    }
                }
                if (existingIdx >= 0) _matches[existingIdx] = record;
                else _matches.Insert(0, record);

                while (_matches.Count > MaxStoredMatches) _matches.RemoveAt(_matches.Count - 1);
                SaveToDiskLocked();
            }
        }

        public List<Dictionary<string, object>> GetRecent(int limit)
        {
            lock (_lock)
            {
                bool changed = PruneExpiredLocked();
                if (changed) SaveToDiskLocked();
                int count = Math.Min(limit, _matches.Count);
                List<Dictionary<string, object>> copy = new List<Dictionary<string, object>>(count);
                for (int i = 0; i < count; i++) copy.Add(_matches[i]);
                return copy;
            }
        }

        public void PruneExpired()
        {
            lock (_lock)
            {
                if (PruneExpiredLocked()) SaveToDiskLocked();
            }
        }

        private bool PruneExpiredLocked()
        {
            long cutoff = LobbyState.NowMs() - RetentionMs;
            int before = _matches.Count;
            _matches.RemoveAll(d => GetLong(d, "timestampMs") < cutoff);
            return _matches.Count != before;
        }

        private void SaveToDiskLocked()
        {
            try
            {
                string json = Json.Serialize(_matches);
                string tmp = _filePath + ".tmp";
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                if (File.Exists(_filePath)) File.Delete(_filePath);
                File.Move(tmp, _filePath);
            }
            catch { }
        }

        private static long GetLong(Dictionary<string, object> d, string key)
        {
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return 0;
            try { return Convert.ToInt64(v); } catch { return 0; }
        }
    }

    // =========================================================================
    // Futari Relay Line Protocol (compatible with WorldLink & NyanLink)
    // =========================================================================
    internal static class FutariCmd
    {
        public const uint CTL_START = 1;
        public const uint CTL_BIND = 2;
        public const uint CTL_HEARTBEAT = 3;
        public const uint CTL_TCP_CONNECT = 4;
        public const uint CTL_TCP_ACCEPT = 5;
        public const uint CTL_TCP_ACCEPT_ACK = 6;
        public const uint CTL_TCP_CLOSE = 7;
        public const uint DATA_SEND = 21;
        public const uint DATA_BROADCAST = 22;
    }

    internal static class FutariProto
    {
        public const uint TCP = 6;
        public const uint UDP = 17;
    }

    internal class FutariMsg
    {
        public uint Cmd;
        public uint? Proto;
        public uint? Sid;
        public uint? Src;
        public uint? SPort;
        public uint? Dst;
        public uint? DPort;
        public string Data;

        public static FutariMsg FromString(string line)
        {
            string[] sp = line.Split(',');
            FutariMsg m = new FutariMsg();
            if (sp.Length > 1) uint.TryParse(sp[1], out m.Cmd);
            m.Proto = ParseNullableUInt(sp, 2);
            m.Sid = ParseNullableUInt(sp, 3);
            m.Src = ParseNullableUInt(sp, 4);
            m.SPort = ParseNullableUInt(sp, 5);
            m.Dst = ParseNullableUInt(sp, 6);
            m.DPort = ParseNullableUInt(sp, 7);
            if (sp.Length > 16)
            {
                m.Data = string.Join(",", sp, 16, sp.Length - 16);
            }
            return m;
        }

        private static uint? ParseNullableUInt(string[] sp, int idx)
        {
            if (idx >= sp.Length || string.IsNullOrEmpty(sp[idx])) return null;
            uint v;
            return uint.TryParse(sp[idx], out v) ? (uint?)v : null;
        }

        public override string ToString()
        {
            string[] parts = new string[17];
            parts[0] = "1";
            parts[1] = Cmd.ToString();
            parts[2] = Proto.HasValue ? Proto.Value.ToString() : "";
            parts[3] = Sid.HasValue ? Sid.Value.ToString() : "";
            parts[4] = Src.HasValue ? Src.Value.ToString() : "";
            parts[5] = SPort.HasValue ? SPort.Value.ToString() : "";
            parts[6] = Dst.HasValue ? Dst.Value.ToString() : "";
            parts[7] = DPort.HasValue ? DPort.Value.ToString() : "";
            for (int i = 8; i < 16; i++) parts[i] = "";
            parts[16] = Data ?? "";
            return string.Join(",", parts).TrimEnd(',');
        }

        public FutariMsg Clone()
        {
            return new FutariMsg
            {
                Cmd = Cmd,
                Proto = Proto,
                Sid = Sid,
                Src = Src,
                SPort = SPort,
                Dst = Dst,
                DPort = DPort,
                Data = Data
            };
        }
    }

    internal static class IpHelper
    {
        public static uint HashToUInt(string input)
        {
            using (MD5 md5 = MD5.Create())
            {
                byte[] h = md5.ComputeHash(Encoding.UTF8.GetBytes(input ?? ""));
                return ((uint)h[0] << 24) | ((uint)h[1] << 16) | ((uint)h[2] << 8) | h[3];
            }
        }

        public static string FormatIp(uint ip)
        {
            return string.Format("{0}.{1}.{2}.{3}", (ip >> 24) & 0xFF, (ip >> 16) & 0xFF, (ip >> 8) & 0xFF, ip & 0xFF);
        }
    }

    // =========================================================================
    // PartyLink Binary/JSON Packet Codec (exact match to Sinmai Assembly-CSharp)
    // =========================================================================
    internal static class PartyCmd
    {
        public const int HeartBeatRequest = 7;
        public const int HeartBeatResponse = 8;
        public const int RequestJoin = 9;
        public const int CancelJoin = 10;
        public const int ClientPlayInfo = 11;
        public const int ClientState = 12;
        public const int UpdateMechaInfo = 13;
        public const int ResponseMeasure = 14;
        public const int FinishNews = 15;
        public const int JoinResult = 18;
        public const int Kick = 19;
        public const int RequestMeasure = 20;
        public const int StartPlay = 21;
        public const int PartyPlayInfo = 22;
        public const int PartyMemberInfo = 23;
        public const int PartyMemberState = 24;
        public const int StartClientState = 25;
    }

    internal static class ClientStateId
    {
        public const int First = 0;
        public const int Setup = 1;
        public const int Wait = 2;
        public const int Connect = 3;
        public const int Request = 4;
        public const int Joined = 5;
        public const int FinishSetting = 6;
        public const int ToReady = 7;
        public const int BeginPlay = 8;
        public const int AllBeginPlay = 9;
        public const int Ready = 10;
        public const int Sync = 11;
        public const int Play = 12;
        public const int FinishPlay = 13;
        public const int News = 14;
        public const int NewsEnd = 15;
        public const int Result = 16;
        public const int Disconnected = 17;
    }

    internal class PartyPacket
    {
        public uint RomVersion;
        public uint DataVersion;
        public int Command;
        public byte[] Payload;

        public string PayloadUtf8()
        {
            if (Payload == null || Payload.Length == 0) return "";
            int len = Payload.Length;
            while (len > 0 && Payload[len - 1] == 0) len--;
            return Encoding.UTF8.GetString(Payload, 0, len);
        }

        public byte[] Encode()
        {
            int payloadLen = Payload != null ? Payload.Length : 0;
            int rawTotal = 16 + payloadLen;
            int bodyLen = rawTotal - 4;
            int alignedBody = ((bodyLen + 15) / 16) * 16;
            int total = 4 + alignedBody;
            byte[] buf = new byte[total];
            WriteU32(buf, 0, (uint)total);
            WriteU32(buf, 4, RomVersion);
            WriteU32(buf, 8, DataVersion);
            WriteU32(buf, 12, (uint)Command);
            if (payloadLen > 0) Array.Copy(Payload, 0, buf, 16, payloadLen);
            return buf;
        }

        public static PartyPacket MakeJson(uint romVer, uint dataVer, int cmd, string json)
        {
            return new PartyPacket
            {
                RomVersion = romVer,
                DataVersion = dataVer,
                Command = cmd,
                Payload = Encoding.UTF8.GetBytes(json ?? "{}")
            };
        }

        public static PartyPacket MakeBinary(uint romVer, uint dataVer, int cmd, byte[] payload)
        {
            return new PartyPacket
            {
                RomVersion = romVer,
                DataVersion = dataVer,
                Command = cmd,
                Payload = payload
            };
        }

        public static uint ReadU32(byte[] b, int o)
        {
            return (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));
        }

        public static void WriteU32(byte[] b, int o, uint v)
        {
            b[o] = (byte)(v & 0xFF);
            b[o + 1] = (byte)((v >> 8) & 0xFF);
            b[o + 2] = (byte)((v >> 16) & 0xFF);
            b[o + 3] = (byte)((v >> 24) & 0xFF);
        }
    }

    internal class PacketFramer
    {
        private readonly List<byte> _buf = new List<byte>();

        public List<PartyPacket> Feed(byte[] chunk)
        {
            List<PartyPacket> packets = new List<PartyPacket>();
            if (chunk == null || chunk.Length == 0) return packets;
            _buf.AddRange(chunk);

            while (_buf.Count >= 16)
            {
                byte[] hdr = _buf.GetRange(0, 16).ToArray();
                uint size = PartyPacket.ReadU32(hdr, 0);
                if (size < 16 || size > 65536)
                {
                    _buf.Clear();
                    break;
                }
                if (_buf.Count < (int)size) break;

                byte[] full = _buf.GetRange(0, (int)size).ToArray();
                _buf.RemoveRange(0, (int)size);

                int payloadLen = (int)size - 16;
                byte[] payload = new byte[payloadLen];
                if (payloadLen > 0) Array.Copy(full, 16, payload, 0, payloadLen);

                packets.Add(new PartyPacket
                {
                    RomVersion = PartyPacket.ReadU32(full, 4),
                    DataVersion = PartyPacket.ReadU32(full, 8),
                    Command = (int)PartyPacket.ReadU32(full, 12),
                    Payload = payload
                });
            }
            return packets;
        }
    }

    internal class BinWriter
    {
        private readonly MemoryStream _ms = new MemoryStream();

        public void WriteBool(bool v) { _ms.WriteByte(v ? (byte)1 : (byte)0); }
        public void WriteU8(byte v) { _ms.WriteByte(v); }
        public void WriteS32(int v)
        {
            _ms.WriteByte((byte)(v & 0xFF));
            _ms.WriteByte((byte)((v >> 8) & 0xFF));
            _ms.WriteByte((byte)((v >> 16) & 0xFF));
            _ms.WriteByte((byte)((v >> 24) & 0xFF));
        }
        public void WriteU32(uint v) { WriteS32((int)v); }
        public void WriteS64(long v)
        {
            for (int i = 0; i < 8; i++) _ms.WriteByte((byte)((v >> (8 * i)) & 0xFF));
        }
        public void WriteString(string s)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(s ?? "");
            WriteS32(utf8.Length);
            if (utf8.Length > 0) _ms.Write(utf8, 0, utf8.Length);
        }
        public byte[] ToArray() { return _ms.ToArray(); }
    }

    internal class BinReader
    {
        private readonly byte[] _b;
        public int Pos;
        public int Length { get { return _b.Length; } }

        public BinReader(byte[] b) { _b = b ?? new byte[0]; Pos = 0; }

        public bool ReadBool() { return Pos < _b.Length && _b[Pos++] != 0; }
        public byte ReadU8() { return Pos < _b.Length ? _b[Pos++] : (byte)0; }
        public int ReadS32()
        {
            if (Pos + 4 > _b.Length) { Pos = _b.Length; return 0; }
            int v = _b[Pos] | (_b[Pos + 1] << 8) | (_b[Pos + 2] << 16) | (_b[Pos + 3] << 24);
            Pos += 4;
            return v;
        }
        public uint ReadU32() { return (uint)ReadS32(); }
        public long ReadS64()
        {
            if (Pos + 8 > _b.Length) { Pos = _b.Length; return 0; }
            ulong v = 0;
            for (int i = 0; i < 8; i++) v |= ((ulong)_b[Pos + i]) << (8 * i);
            Pos += 8;
            return (long)v;
        }
        public string ReadString()
        {
            int len = ReadS32();
            if (len <= 0 || Pos + len > _b.Length) return "";
            string s = Encoding.UTF8.GetString(_b, Pos, len);
            Pos += len;
            return s;
        }
    }

    // =========================================================================
    // Party Data Structures (exact field order matching Assembly-CSharp.dll)
    // =========================================================================
    internal class WireMechaInfo
    {
        public bool IsJoin;
        public uint IpAddress;
        public int MusicID;
        public bool[] Entrys = new bool[2];
        public long[] UserIDs = new long[2];
        public string[] UserNames = new string[] { "", "" };
        public int[] IconIDs = new int[2];
        public int[] FumenDifs = new int[2];
        public int[] Rateing = new int[2];
        public int[] ClassValue = new int[2];
        public int[] MaxClassValue = new int[2];
        public int[] UserType = new int[2];

        public WireMechaInfo Clone()
        {
            WireMechaInfo c = new WireMechaInfo
            {
                IsJoin = IsJoin,
                IpAddress = IpAddress,
                MusicID = MusicID
            };
            for (int i = 0; i < 2; i++)
            {
                c.Entrys[i] = Entrys[i];
                c.UserIDs[i] = UserIDs[i];
                c.UserNames[i] = UserNames[i] ?? "";
                c.IconIDs[i] = IconIDs[i];
                c.FumenDifs[i] = FumenDifs[i];
                c.Rateing[i] = Rateing[i];
                c.ClassValue[i] = ClassValue[i];
                c.MaxClassValue[i] = MaxClassValue[i];
                c.UserType[i] = UserType[i];
            }
            return c;
        }

        public int EntryCount()
        {
            return (Entrys[0] ? 1 : 0) + (Entrys[1] ? 1 : 0);
        }

        public static bool ContentEquals(WireMechaInfo a, WireMechaInfo b)
        {
            if (a == null || b == null) return a == b;
            if (a.IsJoin != b.IsJoin || a.IpAddress != b.IpAddress || a.MusicID != b.MusicID) return false;
            for (int i = 0; i < 2; i++)
            {
                if (a.Entrys[i] != b.Entrys[i] ||
                    a.UserIDs[i] != b.UserIDs[i] ||
                    (a.UserNames[i] ?? "") != (b.UserNames[i] ?? "") ||
                    a.IconIDs[i] != b.IconIDs[i] ||
                    a.FumenDifs[i] != b.FumenDifs[i])
                    return false;
            }
            return true;
        }

        public void WriteTo(BinWriter w)
        {
            w.WriteBool(IsJoin);
            w.WriteU32(IpAddress);
            w.WriteS32(MusicID);
            for (int i = 0; i < 2; i++)
            {
                w.WriteBool(Entrys[i]);
                w.WriteS64(UserIDs[i]);
                w.WriteString(UserNames[i] ?? "");
                w.WriteS32(FumenDifs[i]);
                w.WriteS32(IconIDs[i]);
                w.WriteS32(Rateing[i]);
                w.WriteS32(ClassValue[i]);
                w.WriteS32(MaxClassValue[i]);
                w.WriteS32(UserType[i]);
            }
        }

        public static WireMechaInfo ReadFrom(BinReader r)
        {
            WireMechaInfo m = new WireMechaInfo();
            m.IsJoin = r.ReadBool();
            m.IpAddress = r.ReadU32();
            m.MusicID = r.ReadS32();
            for (int i = 0; i < 2; i++)
            {
                m.Entrys[i] = r.ReadBool();
                m.UserIDs[i] = r.ReadS64();
                m.UserNames[i] = r.ReadString();
                m.FumenDifs[i] = r.ReadS32();
                m.IconIDs[i] = r.ReadS32();
                m.Rateing[i] = r.ReadS32();
                m.ClassValue[i] = r.ReadS32();
                m.MaxClassValue[i] = r.ReadS32();
                m.UserType[i] = r.ReadS32();
            }
            return m;
        }

        public Dictionary<string, object> ToJsonDict()
        {
            return new Dictionary<string, object>
            {
                { "IsJoin", IsJoin },
                { "IpAddress", IpAddress },
                { "MusicID", MusicID },
                { "Entrys", Entrys },
                { "UserIDs", UserIDs },
                { "UserNames", UserNames },
                { "IconIDs", IconIDs },
                { "FumenDifs", FumenDifs },
                { "Rateing", Rateing },
                { "ClassValue", ClassValue },
                { "MaxClassValue", MaxClassValue },
                { "UserType", UserType }
            };
        }

        public static WireMechaInfo FromJsonDict(Dictionary<string, object> d)
        {
            WireMechaInfo m = new WireMechaInfo();
            if (d == null) return m;
            m.IsJoin = GetBool(d, "IsJoin");
            m.IpAddress = GetUInt(d, "IpAddress");
            m.MusicID = GetInt(d, "MusicID");
            CopyBoolArr(d, "Entrys", m.Entrys);
            CopyLongArr(d, "UserIDs", m.UserIDs);
            CopyStrArr(d, "UserNames", m.UserNames);
            CopyIntArr(d, "IconIDs", m.IconIDs);
            CopyIntArr(d, "FumenDifs", m.FumenDifs);
            CopyIntArr(d, "Rateing", m.Rateing);
            CopyIntArr(d, "ClassValue", m.ClassValue);
            CopyIntArr(d, "MaxClassValue", m.MaxClassValue);
            CopyIntArr(d, "UserType", m.UserType);
            return m;
        }

        public static bool GetBool(Dictionary<string, object> d, string k)
        {
            object v; return d.TryGetValue(k, out v) && v != null && Convert.ToBoolean(v);
        }
        public static int GetInt(Dictionary<string, object> d, string k)
        {
            object v; return d.TryGetValue(k, out v) && v != null ? Convert.ToInt32(v) : 0;
        }
        public static uint GetUInt(Dictionary<string, object> d, string k)
        {
            object v; return d.TryGetValue(k, out v) && v != null ? Convert.ToUInt32(v) : 0u;
        }
        private static void CopyBoolArr(Dictionary<string, object> d, string k, bool[] dst)
        {
            object v; if (!d.TryGetValue(k, out v) || !(v is IList)) return;
            IList l = (IList)v;
            for (int i = 0; i < dst.Length && i < l.Count; i++) dst[i] = Convert.ToBoolean(l[i]);
        }
        private static void CopyIntArr(Dictionary<string, object> d, string k, int[] dst)
        {
            object v; if (!d.TryGetValue(k, out v) || !(v is IList)) return;
            IList l = (IList)v;
            for (int i = 0; i < dst.Length && i < l.Count; i++) dst[i] = Convert.ToInt32(l[i]);
        }
        private static void CopyLongArr(Dictionary<string, object> d, string k, long[] dst)
        {
            object v; if (!d.TryGetValue(k, out v) || !(v is IList)) return;
            IList l = (IList)v;
            for (int i = 0; i < dst.Length && i < l.Count; i++)
            {
                if (l[i] is string) dst[i] = IpHelper.HashToUInt((string)l[i]);
                else dst[i] = Convert.ToInt64(l[i]);
            }
        }
        private static void CopyStrArr(Dictionary<string, object> d, string k, string[] dst)
        {
            object v; if (!d.TryGetValue(k, out v) || !(v is IList)) return;
            IList l = (IList)v;
            for (int i = 0; i < dst.Length && i < l.Count; i++) dst[i] = l[i] != null ? l[i].ToString() : "";
        }
    }

    internal class WireClientPlayInfo
    {
        public uint IpAddress;
        public int Count;
        public bool[] IsValids = new bool[2];
        public int[] Achieves = new int[2];
        public int[] Combos = new int[2];
        public int[] MissNums = new int[2];
        public bool[] Miss = new bool[2];
        public bool[] GameOvers = new bool[2];
        public int[] FullCombos = new int[2];
        public int[] NowFullCombos = new int[2];

        public byte[] Serialize()
        {
            BinWriter w = new BinWriter();
            w.WriteU32(IpAddress);
            w.WriteS32(Count);
            for (int i = 0; i < 2; i++)
            {
                w.WriteBool(IsValids[i]);
                w.WriteS32(Achieves[i]);
                w.WriteS32(Combos[i]);
                w.WriteS32(MissNums[i]);
                w.WriteBool(Miss[i]);
                w.WriteBool(GameOvers[i]);
                w.WriteS32(FullCombos[i]);
                w.WriteS32(NowFullCombos[i]);
            }
            return w.ToArray();
        }

        public static WireClientPlayInfo Deserialize(byte[] data)
        {
            BinReader r = new BinReader(data);
            WireClientPlayInfo p = new WireClientPlayInfo();
            p.IpAddress = r.ReadU32();
            p.Count = r.ReadS32();
            for (int i = 0; i < 2; i++)
            {
                p.IsValids[i] = r.ReadBool();
                p.Achieves[i] = r.ReadS32();
                p.Combos[i] = r.ReadS32();
                p.MissNums[i] = r.ReadS32();
                p.Miss[i] = r.ReadBool();
                p.GameOvers[i] = r.ReadBool();
                p.FullCombos[i] = r.ReadS32();
                p.NowFullCombos[i] = r.ReadS32();
            }
            return p;
        }
    }

    internal class WireMemberPlayInfo
    {
        public uint IpAddress;
        public bool IsActive;
        public byte[] Rankings = new byte[2];
        public int[] Achieves = new int[2];
        public int[] Combos = new int[2];
        public int[] MissNums = new int[2];
        public bool[] Miss = new bool[2];
        public bool[] GameOvers = new bool[2];
        public int[] FullCombos = new int[2];
        public int[] NowFullCombos = new int[2];

        public void WriteTo(BinWriter w)
        {
            w.WriteU32(IpAddress);
            w.WriteBool(IsActive);
            for (int i = 0; i < 2; i++)
            {
                w.WriteU8(Rankings[i]);
                w.WriteS32(Achieves[i]);
                w.WriteS32(Combos[i]);
                w.WriteS32(MissNums[i]);
                w.WriteBool(Miss[i]);
                w.WriteBool(GameOvers[i]);
                w.WriteS32(FullCombos[i]);
                w.WriteS32(NowFullCombos[i]);
            }
        }

        public static WireMemberPlayInfo ReadFrom(BinReader r)
        {
            WireMemberPlayInfo m = new WireMemberPlayInfo();
            m.IpAddress = r.ReadU32();
            m.IsActive = r.ReadBool();
            for (int i = 0; i < 2; i++)
            {
                m.Rankings[i] = r.ReadU8();
                m.Achieves[i] = r.ReadS32();
                m.Combos[i] = r.ReadS32();
                m.MissNums[i] = r.ReadS32();
                m.Miss[i] = r.ReadBool();
                m.GameOvers[i] = r.ReadBool();
                m.FullCombos[i] = r.ReadS32();
                m.NowFullCombos[i] = r.ReadS32();
            }
            return m;
        }
    }

    internal class WireChainHistory
    {
        public int PacketNo;
        public int Chain;
        public void WriteTo(BinWriter w) { w.WriteS32(PacketNo); w.WriteS32(Chain); }
        public static WireChainHistory ReadFrom(BinReader r)
        {
            return new WireChainHistory { PacketNo = r.ReadS32(), Chain = r.ReadS32() };
        }
    }

    internal class WirePartyPlayInfo
    {
        public WireMemberPlayInfo[] Member;
        public WireChainHistory[] ChainHistory = new WireChainHistory[10];
        public int Chain;
        public int ChainMiss;
        public int MaxChain;
        public int CalcStatus;
        public bool IsFullChain;

        public WirePartyPlayInfo(int count)
        {
            Member = new WireMemberPlayInfo[count];
            for (int i = 0; i < count; i++) Member[i] = new WireMemberPlayInfo();
            for (int i = 0; i < 10; i++) ChainHistory[i] = new WireChainHistory();
        }

        public byte[] Serialize()
        {
            BinWriter w = new BinWriter();
            for (int i = 0; i < Member.Length; i++) Member[i].WriteTo(w);
            for (int i = 0; i < ChainHistory.Length; i++) ChainHistory[i].WriteTo(w);
            w.WriteS32(Chain);
            w.WriteS32(ChainMiss);
            w.WriteS32(MaxChain);
            w.WriteS32(CalcStatus);
            w.WriteBool(IsFullChain);
            return w.ToArray();
        }

        public static WirePartyPlayInfo Deserialize(byte[] data)
        {
            BinReader r = new BinReader(data);
            int memberCount = (data.Length >= 260) ? 4 : 2;
            WirePartyPlayInfo p = new WirePartyPlayInfo(memberCount);
            for (int i = 0; i < memberCount; i++) p.Member[i] = WireMemberPlayInfo.ReadFrom(r);
            for (int i = 0; i < 10; i++) p.ChainHistory[i] = WireChainHistory.ReadFrom(r);
            p.Chain = r.ReadS32();
            p.ChainMiss = r.ReadS32();
            p.MaxChain = r.ReadS32();
            p.CalcStatus = r.ReadS32();
            p.IsFullChain = r.ReadBool();
            return p;
        }
    }

    // =========================================================================
    // Lobby State & Recruit Records
    // =========================================================================
    internal class RecruitEntry
    {
        public uint HostIp;
        public string Keychip;
        public int MusicID;
        public int GroupID;
        public bool EventModeID;
        public WireMechaInfo HostMecha;
        public string RawJsonWithoutSecrets;
        public long UpdatedMs;
    }

    internal class LobbyState
    {
        public const long RecruitTtlMs = 45000;
        public readonly ConcurrentDictionary<uint, RecruitEntry> Recruits = new ConcurrentDictionary<uint, RecruitEntry>();
        public readonly ConcurrentDictionary<uint, PartyRoomBridge> Rooms = new ConcurrentDictionary<uint, PartyRoomBridge>();
        public readonly ScoreHistoryStore Scores = new ScoreHistoryStore();

        private static readonly SimpleJson Json = new SimpleJson();

        public static long NowMs() { return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); }

        public bool HandleRecruitStart(string body, out string error)
        {
            error = null;
            try
            {
                Dictionary<string, object> root = Json.Deserialize<Dictionary<string, object>>(body);
                if (root == null || !root.ContainsKey("RecruitInfo")) { error = "Missing RecruitInfo"; return false; }
                Dictionary<string, object> recInfo = root["RecruitInfo"] as Dictionary<string, object>;
                if (recInfo == null) { error = "Invalid RecruitInfo"; return false; }
                Dictionary<string, object> mechaDict = recInfo["MechaInfo"] as Dictionary<string, object>;
                if (mechaDict == null) { error = "Missing MechaInfo"; return false; }

                WireMechaInfo mecha = WireMechaInfo.FromJsonDict(mechaDict);
                string keychip = root.ContainsKey("Keychip") && root["Keychip"] != null ? root["Keychip"].ToString() : "";

                // Check active room FIRST: ignore stale trailing POST /recruit/start sent right after
                // Host already transitioned into gameplay (ToReady/Play), so we NEVER kill an active match!
                PartyRoomBridge existingRoom;
                if (Rooms.TryGetValue(mecha.IpAddress, out existingRoom))
                {
                    if (existingRoom.IsActivelyPlaying)
                    {
                        if (Program.Verbose)
                            Program.Log("LOBBY", "Ignoring stale StartRecruit while room is actively playing: host=" + IpHelper.FormatIp(mecha.IpAddress));
                        return true;
                    }
                    if (existingRoom.IsDisposed || existingRoom.IsInPlayPhase)
                    {
                        existingRoom.ForceCloseForNewRecruit();
                    }
                }

                // Normalize UserIDs (old clients may send strings)
                mechaDict["UserIDs"] = mecha.UserIDs;

                root.Remove("Keychip");
                root.Remove("Time");
                string cleanJson = Json.Serialize(root);

                RecruitEntry entry = new RecruitEntry
                {
                    HostIp = mecha.IpAddress,
                    Keychip = keychip,
                    MusicID = WireMechaInfo.GetInt(recInfo, "MusicID"),
                    GroupID = WireMechaInfo.GetInt(recInfo, "GroupID"),
                    EventModeID = WireMechaInfo.GetBool(recInfo, "EventModeID"),
                    HostMecha = mecha,
                    RawJsonWithoutSecrets = cleanJson,
                    UpdatedMs = NowMs()
                };

                bool isNew = !Recruits.ContainsKey(mecha.IpAddress);
                Recruits[mecha.IpAddress] = entry;
                if (isNew)
                {
                    MusicMeta meta = MusicDatabase.Lookup(entry.MusicID);
                    Program.Log("LOBBY", string.Format("StartRecruit host={0} music={1} ({2}) user={3}",
                        IpHelper.FormatIp(mecha.IpAddress), entry.MusicID, meta.Title, mecha.UserNames[0]));
                }

                // Update host mecha info if recruiting room already exists
                PartyRoomBridge room;
                if (Rooms.TryGetValue(mecha.IpAddress, out room) && !room.IsDisposed && !room.IsInPlayPhase)
                {
                    room.UpdateHostRecruit(entry);
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public bool HandleRecruitFinish(string body, out int statusCode, out string error)
        {
            statusCode = 200;
            error = null;
            try
            {
                Dictionary<string, object> root = Json.Deserialize<Dictionary<string, object>>(body);
                Dictionary<string, object> recInfo = root != null ? root["RecruitInfo"] as Dictionary<string, object> : null;
                Dictionary<string, object> mechaDict = recInfo != null ? recInfo["MechaInfo"] as Dictionary<string, object> : null;
                if (mechaDict == null) { statusCode = 400; error = "Invalid payload"; return false; }

                uint ip = WireMechaInfo.GetUInt(mechaDict, "IpAddress");
                string keychip = root.ContainsKey("Keychip") && root["Keychip"] != null ? root["Keychip"].ToString() : "";

                RecruitEntry existing;
                if (!Recruits.TryGetValue(ip, out existing)) { statusCode = 404; error = "Recruit not found"; return false; }
                if (!string.IsNullOrEmpty(existing.Keychip) && existing.Keychip != keychip)
                {
                    statusCode = 400; error = "Keychip mismatch"; return false;
                }

                RecruitEntry removed;
                Recruits.TryRemove(ip, out removed);
                Program.Log("LOBBY", "EndRecruit host=" + IpHelper.FormatIp(ip));
                return true;
            }
            catch (Exception ex)
            {
                statusCode = 400; error = ex.Message; return false;
            }
        }

        public string BuildRecruitListText()
        {
            CleanupExpired();
            List<string> lines = new List<string>();
            foreach (RecruitEntry rec in Recruits.Values)
            {
                string line = rec.RawJsonWithoutSecrets;
                if (Program.Bridge4P)
                {
                    PartyRoomBridge room;
                    int fakeJoinNum = 1;
                    if (Rooms.TryGetValue(rec.HostIp, out room) && room.IsFull())
                    {
                        fakeJoinNum = 4;
                    }
                    line = Regex.Replace(line, "\"JoinNumber\"\\s*:\\s*\\d+", "\"JoinNumber\":" + fakeJoinNum);
                }
                lines.Add(line);
            }
            return string.Join("\n", lines.ToArray());
        }

        public void CleanupExpired()
        {
            long now = NowMs();
            foreach (KeyValuePair<uint, RecruitEntry> kv in Recruits)
            {
                if (now - kv.Value.UpdatedMs > RecruitTtlMs)
                {
                    RecruitEntry dummy;
                    Recruits.TryRemove(kv.Key, out dummy);
                }
            }
            Scores.PruneExpired();
        }
    }

    // =========================================================================
    // Transparent 4-Player Party Room Bridge
    // =========================================================================
    internal class BridgedClient
    {
        public RelayClient Relay;
        public uint StubIp;
        public uint StreamId;
        public uint ClientPort;
        public uint RomVer;
        public uint DataVer;
        public long LastRecvMs;
        public bool IsModded;
        public bool IsJoined;
        public bool IsActive = true;
        public int State = ClientStateId.Request;
        public WireMechaInfo Mecha = new WireMechaInfo();
        public WireClientPlayInfo LastPlay = new WireClientPlayInfo();
        public bool HasPlayData;
        public bool RespondedMeasure;
        public long MeasureStartTicks;
        public long MeasureDiffUsec;
        public bool SentFinishNews;
        public readonly PacketFramer Framer = new PacketFramer();
        public ProjectedSource[] UnmoddedProjection = new ProjectedSource[2];
    }

    internal struct ProjectedSource
    {
        public bool Valid;
        public uint Ip;
        public int Side;
    }

    internal class PartyRoomBridge
    {
        private static int _nextVirtualRoomId = 1;
        private static readonly SimpleJson Json = new SimpleJson();

        private readonly object _lock = new object();
        private readonly LobbyState _lobby;
        private readonly RelayServer _relay;
        public readonly uint HostStubIp;
        public readonly RelayClient HostRelay;
        public readonly uint VirtualIp;
        public readonly uint UpstreamSid;
        public readonly uint UpstreamSrcPort;

        private const int HeartBeatIntervalMs = 2500;
        private const long PeerTimeoutMs = 20000;

        private bool _upstreamConnecting;
        private bool _upstreamAccepted;
        private bool _upstreamJoined;
        private bool _disposed;
        private int _upstreamReportedState = ClientStateId.Joined;
        private int _hostState = ClientStateId.Joined;
        private int _upstreamSendCount = 0;

        private uint _romVer = 0;
        private uint _dataVer = 0;
        private uint _hostRomVer = 0;
        private uint _hostDataVer = 0;
        private long _lastUpstreamRecvMs = 0;
        private Timer _heartbeatTimer;
        private int _musicId;
        private int _groupId;
        private bool _eventModeId;
        private WireMechaInfo _hostMecha;
        private WireMemberPlayInfo _hostPlay = new WireMemberPlayInfo();
        private bool _hostHasPlay;
        private bool _inPlayPhase;
        private bool _hasReachedResult;
        private bool _scoreSavedOnce;
        private string _matchId;
        private bool _waitingMeasure;
        private long _measureRequestTimeMs;
        private int _partyPlaySeq = 0;
        private readonly Queue<WireChainHistory> _chainHistory = new Queue<WireChainHistory>();
        private int _chain = 0;
        private int _maxChain = 0;
        private int _chainMiss = 0;
        private bool _isFullChain = false;
        private long _lastTickBroadcastMs = 0;
        private int _pulseGen = 0;
        private bool _pulsePending = false;

        public bool IsInPlayPhase { get { lock (_lock) { return _inPlayPhase; } } }
        public bool IsActivelyPlaying { get { lock (_lock) { return !_disposed && _inPlayPhase && !_hasReachedResult; } } }
        public bool IsDisposed { get { lock (_lock) { return _disposed; } } }

        private readonly PacketFramer _upstreamFramer = new PacketFramer();
        private readonly List<BridgedClient> _clients = new List<BridgedClient>();
        private ProjectedSource[] _upstreamProjection = new ProjectedSource[2];

        public PartyRoomBridge(LobbyState lobby, RelayServer relay, RecruitEntry recruit, RelayClient hostRelay)
        {
            _lobby = lobby;
            _relay = relay;
            HostStubIp = recruit.HostIp;
            HostRelay = hostRelay;
            _musicId = recruit.MusicID;
            _groupId = recruit.GroupID;
            _eventModeId = recruit.EventModeID;
            _hostMecha = recruit.HostMecha.Clone();
            _hostMecha.IsJoin = true;
            _hostPlay.IpAddress = HostStubIp;
            _hostPlay.IsActive = true;

            int roomNum = Interlocked.Increment(ref _nextVirtualRoomId);
            VirtualIp = 0x0A0AF000u | (uint)(roomNum & 0xFFF);
            Random rng = new Random(Guid.NewGuid().GetHashCode());
            UpstreamSid = (uint)rng.Next(100000, int.MaxValue);
            UpstreamSrcPort = (uint)rng.Next(55535, 65000);

            _heartbeatTimer = new Timer(OnHeartbeatTick, null, HeartBeatIntervalMs, HeartBeatIntervalMs);
        }

        private void OnHeartbeatTick(object state)
        {
            lock (_lock)
            {
                if (_disposed) return;
                long now = LobbyState.NowMs();

                if (_upstreamAccepted)
                {
                    if (_lastUpstreamRecvMs > 0 && now - _lastUpstreamRecvMs > PeerTimeoutMs)
                    {
                        Program.Log("BRIDGE", "Room " + IpHelper.FormatIp(HostStubIp) + ": upstream Host heartbeat timeout, closing room.");
                        OnUpstreamClosedLocked();
                        return;
                    }
                    if (_hostRomVer != 0 || _romVer != 0)
                    {
                        SendUpstreamJson(PartyCmd.HeartBeatRequest, "{}");
                    }
                }

                List<BridgedClient> snapshot = new List<BridgedClient>(_clients);
                foreach (BridgedClient bc in snapshot)
                {
                    if (_disposed) return;
                    if (bc.LastRecvMs > 0 && now - bc.LastRecvMs > PeerTimeoutMs)
                    {
                        Program.Log("BRIDGE", string.Format("Room {0}: downstream client {1} heartbeat timeout.",
                            IpHelper.FormatIp(HostStubIp), IpHelper.FormatIp(bc.StubIp)));
                        SendDownstreamTcpClose(bc);
                        CloseDownstreamLocked(bc);
                        continue;
                    }
                    if (bc.RomVer != 0 || _romVer != 0)
                    {
                        SendDownstreamJson(bc, PartyCmd.HeartBeatRequest, "{}");
                    }
                }
            }
        }

        public void ForceCloseForNewRecruit()
        {
            lock (_lock)
            {
                if (_disposed) return;
                Program.Log("BRIDGE", "Room " + IpHelper.FormatIp(HostStubIp) + ": closing previous finished room for new recruit.");
                foreach (BridgedClient c in _clients)
                {
                    SendDownstreamTcpClose(c);
                }
                if (_upstreamAccepted)
                {
                    SendUpstreamTcpClose();
                }
                DisposeLocked();
            }
        }

        public void UpdateHostRecruit(RecruitEntry recruit)
        {
            lock (_lock)
            {
                _musicId = recruit.MusicID;
                _groupId = recruit.GroupID;
                _eventModeId = recruit.EventModeID;
                _hostMecha = recruit.HostMecha.Clone();
                _hostMecha.IsJoin = true;
            }
        }

        public bool IsFull()
        {
            lock (_lock)
            {
                int cabs = 1;
                int players = _hostMecha.EntryCount();
                foreach (BridgedClient c in _clients)
                {
                    if (c.IsJoined)
                    {
                        cabs++;
                        players += c.Mecha.EntryCount();
                    }
                }
                return cabs >= Program.MaxPlayersPerRoom || players >= Program.MaxPlayersPerRoom;
            }
        }

        public Dictionary<string, object> GetStatusSummary()
        {
            lock (_lock)
            {
                List<Dictionary<string, object>> players = new List<Dictionary<string, object>>();
                for (int s = 0; s < 2; s++)
                {
                    if (_hostMecha.Entrys[s])
                    {
                        players.Add(new Dictionary<string, object>
                        {
                            { "name", _hostMecha.UserNames[s] ?? "" },
                            { "role", "Host" },
                            { "modded", false },
                            { "state", _hostState.ToString() },
                            { "ready", _hostState >= ClientStateId.FinishSetting },
                            { "difficulty", _hostMecha.FumenDifs[s] },
                            { "achieve", _hostHasPlay ? _hostPlay.Achieves[s] : 0 },
                            { "combo", _hostHasPlay ? _hostPlay.Combos[s] : 0 },
                            { "miss", _hostHasPlay ? _hostPlay.MissNums[s] : 0 },
                            { "fc", _hostHasPlay ? _hostPlay.FullCombos[s] : 0 }
                        });
                    }
                }
                foreach (BridgedClient c in _clients)
                {
                    if (!c.IsJoined) continue;
                    for (int s = 0; s < 2; s++)
                    {
                        if (c.Mecha.Entrys[s])
                        {
                            players.Add(new Dictionary<string, object>
                            {
                                { "name", c.Mecha.UserNames[s] ?? "" },
                                { "role", "Client" },
                                { "modded", c.IsModded },
                                { "state", c.State.ToString() },
                                { "ready", c.State >= ClientStateId.FinishSetting },
                                { "difficulty", c.Mecha.FumenDifs[s] },
                                { "achieve", c.HasPlayData ? c.LastPlay.Achieves[s] : 0 },
                                { "combo", c.HasPlayData ? c.LastPlay.Combos[s] : 0 },
                                { "miss", c.HasPlayData ? c.LastPlay.MissNums[s] : 0 },
                                { "fc", c.HasPlayData ? c.LastPlay.FullCombos[s] : 0 }
                            });
                        }
                    }
                }
                MusicMeta meta = MusicDatabase.Lookup(_musicId);
                List<string> coverUrls = MusicDatabase.GetCoverUrls(_musicId, meta);
                return new Dictionary<string, object>
                {
                    { "hostIp", IpHelper.FormatIp(HostStubIp) },
                    { "musicId", _musicId },
                    { "musicTitle", meta.Title },
                    { "musicArtist", meta.Artist },
                    { "musicBpm", meta.Bpm },
                    { "musicCategory", meta.Category },
                    { "musicType", MusicDatabase.GetChartType(_musicId) },
                    { "jacketId", meta.JacketId },
                    { "coverUrl", coverUrls.Count > 0 ? coverUrls[0] : "" },
                    { "coverUrls", coverUrls },
                    { "inPlay", _inPlayPhase },
                    { "waitingOnly", false },
                    { "chain", _chain },
                    { "maxChain", _maxChain },
                    { "isFullChain", _isFullChain },
                    { "playerCount", players.Count },
                    { "maxPlayers", Program.MaxPlayersPerRoom },
                    { "players", players }
                };
            }
        }

        // Handle downstream Client connecting to Host:50100
        public bool AcceptDownstreamConnect(RelayClient clientRelay, uint sid, uint srcPort)
        {
            lock (_lock)
            {
                if (_disposed) return false;
                if (_inPlayPhase) return false;

                BridgedClient bc = new BridgedClient
                {
                    Relay = clientRelay,
                    StubIp = clientRelay.StubIp,
                    StreamId = sid,
                    ClientPort = srcPort,
                    LastRecvMs = LobbyState.NowMs(),
                    State = ClientStateId.Connect
                };
                _clients.Add(bc);
                _relay.RegisterBridgeStream(clientRelay.StubIp, sid, this, bc);

                // Send CTL_TCP_ACCEPT back to downstream client immediately
                clientRelay.Send(new FutariMsg
                {
                    Cmd = FutariCmd.CTL_TCP_ACCEPT,
                    Proto = FutariProto.TCP,
                    Sid = sid,
                    Src = HostStubIp,
                    SPort = 50100,
                    Dst = clientRelay.StubIp,
                    DPort = srcPort
                });

                Program.Log("BRIDGE", string.Format("Room {0}: accepted downstream client {1} (sid={2})",
                    IpHelper.FormatIp(HostStubIp), IpHelper.FormatIp(clientRelay.StubIp), sid));
                return true;
            }
        }

        // Data from downstream Client -> Server
        public void OnDownstreamData(BridgedClient bc, byte[] data)
        {
            List<PartyPacket> packets;
            lock (_lock)
            {
                if (_disposed) return;
                packets = bc.Framer.Feed(data);
            }
            foreach (PartyPacket pkt in packets)
            {
                HandleDownstreamPacket(bc, pkt);
            }
        }

        public void OnDownstreamClosed(BridgedClient bc)
        {
            lock (_lock)
            {
                CloseDownstreamLocked(bc);
            }
        }

        private void CloseDownstreamLocked(BridgedClient bc)
        {
            if (_disposed) return;
            if (!_clients.Contains(bc)) return;
            bool wasJoined = bc.IsJoined;
            bc.IsActive = false;
            bc.IsJoined = false;
            _clients.Remove(bc);
            _relay.UnregisterBridgeStream(bc.StubIp, bc.StreamId);
            Program.Log("BRIDGE", string.Format("Room {0}: downstream client {1} disconnected (remaining={2})",
                IpHelper.FormatIp(HostStubIp), IpHelper.FormatIp(bc.StubIp), _clients.Count));

            if (!wasJoined) return;

            if (_clients.Count(c => c.IsJoined) == 0)
            {
                // No downstream clients left -> gracefully cancel upstream join on Recruiter Host
                if (_upstreamAccepted)
                {
                    SendUpstreamJson(PartyCmd.CancelJoin, "{}");
                    SendUpstreamTcpClose();
                }
                DisposeLocked();
            }
            else
            {
                if (!_inPlayPhase)
                {
                    TriggerLobbyUiRefreshPulseLocked(null);
                    BroadcastPartyMemberStateLocked();
                }
                CheckAllBarriersLocked();
                CheckMeasureBarrierLocked();
                CheckFinishNewsBarrierLocked();
            }
        }

        public void OnUpstreamClosed()
        {
            lock (_lock)
            {
                if (_disposed) return;
                Program.Log("BRIDGE", "Room " + IpHelper.FormatIp(HostStubIp) + ": Host closed party socket, closing room.");
                OnUpstreamClosedLocked();
            }
        }

        private void OnUpstreamClosedLocked()
        {
            if (_disposed) return;
            foreach (BridgedClient c in _clients)
            {
                SendDownstreamTcpClose(c);
            }
            DisposeLocked();
        }

        public void OnHostDisconnected()
        {
            lock (_lock)
            {
                if (_disposed) return;
                Program.Log("BRIDGE", "Room " + IpHelper.FormatIp(HostStubIp) + ": Host disconnected, closing room.");
                OnUpstreamClosedLocked();
            }
        }

        // Data from upstream Recruiter Host -> Server
        public void OnUpstreamAccepted()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _upstreamAccepted = true;
                _lastUpstreamRecvMs = LobbyState.NowMs();
                Program.Log("BRIDGE", "Room " + IpHelper.FormatIp(HostStubIp) + ": upstream virtual client connected to Host.");
                SendUpstreamRequestJoinLocked();
                if (_hostRomVer != 0 || _romVer != 0)
                {
                    SendUpstreamJson(PartyCmd.HeartBeatRequest, "{}");
                }
            }
        }

        public void OnUpstreamData(byte[] data)
        {
            List<PartyPacket> packets;
            lock (_lock)
            {
                if (_disposed) return;
                packets = _upstreamFramer.Feed(data);
            }
            foreach (PartyPacket pkt in packets)
            {
                HandleUpstreamPacket(pkt);
            }
        }

        private void HandleDownstreamPacket(BridgedClient bc, PartyPacket pkt)
        {
            lock (_lock)
            {
                if (_disposed) return;
                bc.LastRecvMs = LobbyState.NowMs();
                if (pkt.RomVersion != 0) bc.RomVer = pkt.RomVersion;
                if (pkt.DataVersion != 0) bc.DataVer = pkt.DataVersion;
                if (_romVer == 0 && pkt.RomVersion != 0) _romVer = pkt.RomVersion;
                if (_dataVer == 0 && pkt.DataVersion != 0) _dataVer = pkt.DataVersion;

                switch (pkt.Command)
                {
                    case PartyCmd.HeartBeatRequest:
                        SendDownstream(bc, PartyPacket.MakeJson(pkt.RomVersion, pkt.DataVersion, PartyCmd.HeartBeatResponse, "{}"));
                        break;

                    case PartyCmd.HeartBeatResponse:
                        break;

                    case PartyCmd.RequestJoin:
                        HandleDownstreamRequestJoinLocked(bc, pkt);
                        break;

                    case PartyCmd.CancelJoin:
                        Program.Log("BRIDGE", string.Format("Room {0}: client {1} sent CancelJoin.",
                            IpHelper.FormatIp(HostStubIp), IpHelper.FormatIp(bc.StubIp)));
                        CloseDownstreamLocked(bc);
                        break;

                    case PartyCmd.UpdateMechaInfo:
                        HandleDownstreamUpdateMechaLocked(bc, pkt);
                        break;

                    case PartyCmd.ClientState:
                        HandleDownstreamClientStateLocked(bc, pkt);
                        break;

                    case PartyCmd.ResponseMeasure:
                        if (!bc.RespondedMeasure)
                        {
                            bc.RespondedMeasure = true;
                            long elapsedTicks = Stopwatch.GetTimestamp() - bc.MeasureStartTicks;
                            bc.MeasureDiffUsec = (long)((elapsedTicks * 1000000.0 / Stopwatch.Frequency) / 2.0);
                            CheckMeasureBarrierLocked();
                        }
                        break;

                    case PartyCmd.ClientPlayInfo:
                        bc.LastPlay = WireClientPlayInfo.Deserialize(pkt.Payload);
                        bc.HasPlayData = true;
                        TickPlayAggregationLocked(false);
                        break;

                    case PartyCmd.FinishNews:
                        bc.SentFinishNews = true;
                        CheckFinishNewsBarrierLocked();
                        break;
                }
            }
        }

        private void HandleDownstreamRequestJoinLocked(BridgedClient bc, PartyPacket pkt)
        {
            string jsonStr = pkt.PayloadUtf8();
            bc.IsModded = jsonStr.IndexOf("\"_fcl\":4", StringComparison.Ordinal) >= 0;

            Dictionary<string, object> req;
            try { req = Json.Deserialize<Dictionary<string, object>>(jsonStr); }
            catch { req = null; }
            if (req == null) return;

            int grp = WireMechaInfo.GetInt(req, "GroupID");
            bool evt = WireMechaInfo.GetBool(req, "EventModeID");
            WireMechaInfo mi = WireMechaInfo.FromJsonDict(req["MechaInfo"] as Dictionary<string, object>);
            mi.IsJoin = true;
            if (mi.IpAddress == 0) mi.IpAddress = bc.StubIp;

            int resultId = 1; // Success
            if (_inPlayPhase) resultId = 3; // NoRecruit
            else if (grp != _groupId) resultId = 6; // DifferentGroup
            else if (evt != _eventModeId) resultId = 8; // DifferentEventMode
            else if (mi.MusicID != _musicId) resultId = 7; // DifferentMusic
            else
            {
                int curCabs = 1 + _clients.Count(c => c.IsJoined);
                int curPlayers = _hostMecha.EntryCount() + _clients.Where(c => c.IsJoined).Sum(c => c.Mecha.EntryCount());
                if (curCabs >= Program.MaxPlayersPerRoom || curPlayers + mi.EntryCount() > Program.MaxPlayersPerRoom) resultId = 2; // Full
            }

            SendDownstreamJson(bc, PartyCmd.JoinResult, "{\"ResultID\":" + resultId + "}");
            if (resultId != 1) return;

            bc.IsJoined = true;
            bc.IsActive = true;
            bc.Mecha = mi;
            bc.State = ClientStateId.Joined;

            // Immediately send a HeartBeatRequest so client's 9s HeartBeat._recvTime starts fresh
            SendDownstreamJson(bc, PartyCmd.HeartBeatRequest, "{}");

            Program.Log("BRIDGE", string.Format("Room {0}: {1} ({2}) joined! total players={3}",
                IpHelper.FormatIp(HostStubIp),
                mi.UserNames[0],
                bc.IsModded ? "4P-Mod" : "Unmodded",
                _hostMecha.EntryCount() + _clients.Where(c => c.IsJoined).Sum(c => c.Mecha.EntryCount())));

            // Connect virtual peer upstream to Recruiter Host if not connected yet
            if (!_upstreamConnecting)
            {
                _upstreamConnecting = true;
                _relay.RegisterUpstreamStream(HostStubIp, UpstreamSid, this);
                HostRelay.Send(new FutariMsg
                {
                    Cmd = FutariCmd.CTL_TCP_CONNECT,
                    Proto = FutariProto.TCP,
                    Sid = UpstreamSid,
                    Src = VirtualIp,
                    SPort = UpstreamSrcPort,
                    Dst = HostStubIp,
                    DPort = 50100
                });
                BroadcastPartyMemberInfoLocked(false, null);
            }
            else
            {
                TriggerLobbyUiRefreshPulseLocked(bc);
            }
            BroadcastPartyMemberStateLocked();
        }

        private void HandleDownstreamUpdateMechaLocked(BridgedClient bc, PartyPacket pkt)
        {
            if (!bc.IsJoined) return;
            try
            {
                Dictionary<string, object> d = Json.Deserialize<Dictionary<string, object>>(pkt.PayloadUtf8());
                WireMechaInfo mi = WireMechaInfo.FromJsonDict(d["MechaInfo"] as Dictionary<string, object>);
                mi.IsJoin = true;
                if (mi.IpAddress == 0) mi.IpAddress = bc.StubIp;
                bc.Mecha = mi;
                if (_upstreamJoined) SyncUpstreamVirtualMechaLocked(false);
                BroadcastPartyMemberInfoLocked(false, null);
            }
            catch { }
        }

        private void HandleDownstreamClientStateLocked(BridgedClient bc, PartyPacket pkt)
        {
            try
            {
                Dictionary<string, object> d = Json.Deserialize<Dictionary<string, object>>(pkt.PayloadUtf8());
                int st = WireMechaInfo.GetInt(d, "State");
                bc.State = st;
                if (Program.Verbose)
                    Program.Log("STATE", string.Format("Client {0} -> state {1}", IpHelper.FormatIp(bc.StubIp), st));

                BroadcastPartyMemberStateLocked();
                CheckAllBarriersLocked();
            }
            catch { }
        }

        private void HandleUpstreamPacket(PartyPacket pkt)
        {
            lock (_lock)
            {
                if (_disposed) return;
                _lastUpstreamRecvMs = LobbyState.NowMs();
                if (pkt.RomVersion != 0) _hostRomVer = pkt.RomVersion;
                if (pkt.DataVersion != 0) _hostDataVer = pkt.DataVersion;
                if (_romVer == 0 && pkt.RomVersion != 0) _romVer = pkt.RomVersion;
                if (_dataVer == 0 && pkt.DataVersion != 0) _dataVer = pkt.DataVersion;

                switch (pkt.Command)
                {
                    case PartyCmd.HeartBeatRequest:
                        SendUpstream(PartyPacket.MakeJson(pkt.RomVersion, pkt.DataVersion, PartyCmd.HeartBeatResponse, "{}"));
                        break;

                    case PartyCmd.HeartBeatResponse:
                        break;

                    case PartyCmd.JoinResult:
                        Dictionary<string, object> jr = Json.Deserialize<Dictionary<string, object>>(pkt.PayloadUtf8());
                        int rid = jr != null ? WireMechaInfo.GetInt(jr, "ResultID") : 0;
                        if (rid == 1)
                        {
                            _upstreamJoined = true;
                            Program.Log("BRIDGE", "Room " + IpHelper.FormatIp(HostStubIp) + ": upstream virtual peer joined Host successfully.");
                            SendUpstreamJson(PartyCmd.HeartBeatRequest, "{}");
                            SendUpstreamClientStateLocked(ClientStateId.Joined);
                            // Trigger a short refresh pulse so Host immediately redraws 2nd player (fixes
                            // Host's 1-frame loopback race where _connectNum updates before PartyMemberInfo arrives)
                            if (!_inPlayPhase) TriggerLobbyUiRefreshPulseLocked(null);
                            else SyncUpstreamVirtualMechaLocked(false);
                            CheckAllBarriersLocked();
                        }
                        else
                        {
                            Program.Log("WARN", "Room " + IpHelper.FormatIp(HostStubIp) + ": upstream JoinResult failed: " + rid + " -> closing room.");
                            OnUpstreamClosedLocked();
                        }
                        break;

                    case PartyCmd.PartyMemberInfo:
                        // Extract Host's own updated MechaInfo from Host's PartyMemberInfo
                        BinReader mr = new BinReader(pkt.Payload);
                        WireMechaInfo m0 = WireMechaInfo.ReadFrom(mr);
                        WireMechaInfo m1 = WireMechaInfo.ReadFrom(mr);
                        WireMechaInfo hostUpdated = (m0.IpAddress == HostStubIp) ? m0 : (m1.IpAddress == HostStubIp ? m1 : m0);
                        if (hostUpdated != null && hostUpdated.IsJoin && !WireMechaInfo.ContentEquals(_hostMecha, hostUpdated))
                        {
                            _hostMecha = hostUpdated.Clone();
                            BroadcastPartyMemberInfoLocked(false, null);
                        }
                        break;

                    case PartyCmd.PartyMemberState:
                        try
                        {
                            Dictionary<string, object> pms = Json.Deserialize<Dictionary<string, object>>(pkt.PayloadUtf8());
                            object slObj;
                            if (pms != null && pms.TryGetValue("StateList", out slObj) && slObj is IList)
                            {
                                IList sl = (IList)slObj;
                                if (sl.Count > 0)
                                {
                                    int newHostState = Convert.ToInt32(sl[0]);
                                    if (newHostState != _hostState)
                                    {
                                        _hostState = newHostState;
                                        BroadcastPartyMemberStateLocked();
                                    }
                                }
                            }
                        }
                        catch { }
                        break;

                    case PartyCmd.StartClientState:
                        Dictionary<string, object> scs = Json.Deserialize<Dictionary<string, object>>(pkt.PayloadUtf8());
                        int targetState = scs != null ? WireMechaInfo.GetInt(scs, "ClientStateID") : 0;
                        Program.Log("BRIDGE", string.Format("Room {0}: Host -> StartClientState({1})", IpHelper.FormatIp(HostStubIp), targetState));

                        if (targetState == ClientStateId.ToReady)
                        {
                            _inPlayPhase = true;
                            _hasReachedResult = false;
                            if (string.IsNullOrEmpty(_matchId))
                                _matchId = LobbyState.NowMs().ToString() + "_" + HostStubIp.ToString();
                            _pulseGen++;
                            if (_pulsePending)
                            {
                                _pulsePending = false;
                                if (_upstreamJoined) SyncUpstreamVirtualMechaLocked(false);
                                BroadcastPartyMemberInfoLocked(false, null);
                            }
                            RecruitEntry dummy;
                            _lobby.Recruits.TryRemove(HostStubIp, out dummy);
                        }
                        if (targetState == ClientStateId.News)
                        {
                            TickPlayAggregationLocked(true);
                            SaveMatchScoreLocked();
                        }
                        if (targetState == ClientStateId.NewsEnd || targetState == ClientStateId.Result)
                        {
                            _hasReachedResult = true;
                            SaveMatchScoreLocked();
                        }

                        // Forward StartClientState to ALL joined downstream clients
                        foreach (BridgedClient c in _clients)
                        {
                            if (c.IsJoined && c.IsActive)
                            {
                                SendDownstreamJson(c, PartyCmd.StartClientState,
                                    "{\"ClientStateID\":" + targetState + "}");
                            }
                        }
                        break;

                    case PartyCmd.RequestMeasure:
                        Program.Log("BRIDGE", "Room " + IpHelper.FormatIp(HostStubIp) + ": Host -> RequestMeasure");
                        _waitingMeasure = true;
                        _measureRequestTimeMs = LobbyState.NowMs();
                        foreach (BridgedClient c in _clients)
                        {
                            if (c.IsJoined && c.IsActive)
                            {
                                c.RespondedMeasure = false;
                                c.MeasureStartTicks = Stopwatch.GetTimestamp();
                                SendDownstreamJson(c, PartyCmd.RequestMeasure, "{}");
                            }
                        }
                        // Timeout safety thread in case a client is slow
                        ThreadPool.QueueUserWorkItem(_ =>
                        {
                            Thread.Sleep(1500);
                            lock (_lock)
                            {
                                if (!_disposed && _waitingMeasure)
                                {
                                    _waitingMeasure = false;
                                    SendUpstreamJson(PartyCmd.ResponseMeasure, "{}");
                                }
                            }
                        });
                        break;

                    case PartyCmd.StartPlay:
                        Program.Log("BRIDGE", "Room " + IpHelper.FormatIp(HostStubIp) + ": Host -> StartPlay! Launching all clients...");
                        long maxUsec = 0;
                        foreach (BridgedClient c in _clients)
                        {
                            if (c.IsJoined && c.IsActive && c.MeasureDiffUsec > maxUsec) maxUsec = c.MeasureDiffUsec;
                        }
                        _chain = 0; _maxChain = 0; _chainMiss = 0; _isFullChain = false; _partyPlaySeq = 0;
                        _chainHistory.Clear();
                        _upstreamSendCount = 0;
                        foreach (BridgedClient c in _clients)
                        {
                            if (c.IsJoined && c.IsActive)
                            {
                                string spJson = string.Format("{{\"MaxMeasure\":{0},\"MyMeasure\":{1}}}", maxUsec, c.MeasureDiffUsec);
                                SendDownstreamJson(c, PartyCmd.StartPlay, spJson);
                            }
                        }
                        break;

                    case PartyCmd.PartyPlayInfo:
                        WirePartyPlayInfo hostPpi = WirePartyPlayInfo.Deserialize(pkt.Payload);
                        foreach (WireMemberPlayInfo m in hostPpi.Member)
                        {
                            if (m != null && m.IpAddress == HostStubIp)
                            {
                                _hostPlay = m;
                                _hostPlay.IsActive = true;
                                _hostHasPlay = true;
                                break;
                            }
                        }
                        TickPlayAggregationLocked(false);
                        break;

                    case PartyCmd.Kick:
                        Program.Log("BRIDGE", "Room " + IpHelper.FormatIp(HostStubIp) + ": Host sent Kick (" + pkt.PayloadUtf8() + "), forwarding to all clients.");
                        string kickJson = pkt.PayloadUtf8();
                        foreach (BridgedClient c in _clients)
                        {
                            SendDownstreamJson(c, PartyCmd.Kick, kickJson);
                        }
                        DisposeLocked();
                        break;
                }
            }
        }

        private void CheckMeasureBarrierLocked()
        {
            if (!_waitingMeasure) return;
            foreach (BridgedClient c in _clients)
            {
                if (c.IsJoined && c.IsActive && !c.RespondedMeasure) return;
            }
            _waitingMeasure = false;
            SendUpstreamJson(PartyCmd.ResponseMeasure, "{}");
        }

        private void CheckFinishNewsBarrierLocked()
        {
            bool anyJoined = false;
            foreach (BridgedClient c in _clients)
            {
                if (c.IsJoined && c.IsActive)
                {
                    anyJoined = true;
                    if (!c.SentFinishNews) return;
                }
            }
            if (!anyJoined) return;
            string fnJson = string.Format("{{\"IpAddress\":{0},\"IsValids\":[true,false],\"GaugeClears\":[false,false],\"GaugeStockNums\":[0,0]}}", VirtualIp);
            SendUpstreamJson(PartyCmd.FinishNews, fnJson);
        }

        private void CheckAllBarriersLocked()
        {
            if (!_upstreamJoined) return;
            List<BridgedClient> active = _clients.Where(c => c.IsJoined && c.IsActive).ToList();
            if (active.Count == 0) return;

            int minState = active.Min(c => c.State);
            if (_inPlayPhase)
            {
                if (minState > _upstreamReportedState)
                {
                    SendUpstreamClientStateLocked(minState);
                }
            }
            else if (minState != _upstreamReportedState)
            {
                SendUpstreamClientStateLocked(minState);
            }
        }

        private void SendUpstreamClientStateLocked(int state)
        {
            _upstreamReportedState = state;
            SendUpstreamJson(PartyCmd.ClientState, "{\"State\":" + state + "}");
        }

        private WireMechaInfo BuildVirtualUpstreamMechaLocked()
        {
            WireMechaInfo vm = new WireMechaInfo
            {
                IsJoin = true,
                IpAddress = VirtualIp,
                MusicID = _musicId
            };
            _upstreamProjection = new ProjectedSource[2];
            int packed = 0;

            foreach (BridgedClient c in _clients)
            {
                if (!c.IsJoined) continue;
                for (int s = 0; s < 2 && packed < 2; s++)
                {
                    if (!c.Mecha.Entrys[s]) continue;
                    vm.Entrys[packed] = true;
                    vm.UserIDs[packed] = c.Mecha.UserIDs[s];
                    vm.UserNames[packed] = c.Mecha.UserNames[s];
                    vm.IconIDs[packed] = c.Mecha.IconIDs[s];
                    vm.FumenDifs[packed] = c.Mecha.FumenDifs[s];
                    vm.Rateing[packed] = c.Mecha.Rateing[s];
                    vm.ClassValue[packed] = c.Mecha.ClassValue[s];
                    vm.MaxClassValue[packed] = c.Mecha.MaxClassValue[s];
                    vm.UserType[packed] = c.Mecha.UserType[s];
                    _upstreamProjection[packed] = new ProjectedSource { Valid = true, Ip = c.StubIp, Side = s };
                    packed++;
                }
            }
            return vm;
        }

        private void SendUpstreamRequestJoinLocked()
        {
            WireMechaInfo vm = BuildVirtualUpstreamMechaLocked();
            Dictionary<string, object> req = new Dictionary<string, object>
            {
                { "MechaInfo", vm.ToJsonDict() },
                { "GroupID", _groupId },
                { "EventModeID", _eventModeId }
            };
            SendUpstreamJson(PartyCmd.RequestJoin, Json.Serialize(req));
        }

        private void TriggerLobbyUiRefreshPulseLocked(BridgedClient newlyJoined)
        {
            if (_disposed || _inPlayPhase) return;
            // Sinmai's MusicSelectProcess.PartyExec on Client (and on Host when virtual cabinet count stays 2)
            // ONLY calls SetMenuReset() to redraw "CALL your FRIENDS" when UpdateChangeInfo() detects a
            // FumenDifs change on the remote cabinet! Briefly toggling FumenDifs[0..1] for 150ms forces
            // every already-joined window to refresh its player list immediately, then restores exact real values.
            if (_upstreamJoined) SyncUpstreamVirtualMechaLocked(true);
            BroadcastPartyMemberInfoLocked(true, newlyJoined);

            int gen = ++_pulseGen;
            _pulsePending = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Thread.Sleep(150);
                lock (_lock)
                {
                    if (_disposed || _inPlayPhase || gen != _pulseGen) return;
                    _pulsePending = false;
                    if (_upstreamJoined) SyncUpstreamVirtualMechaLocked(false);
                    BroadcastPartyMemberInfoLocked(false, null);
                }
            });
        }

        private void SyncUpstreamVirtualMechaLocked(bool toggleDif)
        {
            WireMechaInfo vm = BuildVirtualUpstreamMechaLocked();
            if (toggleDif)
            {
                for (int s = 0; s < 2; s++)
                {
                    if (vm.Entrys[s]) vm.FumenDifs[s] = (vm.FumenDifs[s] + 1) % 4;
                }
            }
            Dictionary<string, object> upd = new Dictionary<string, object>
            {
                { "MechaInfo", vm.ToJsonDict() }
            };
            SendUpstreamJson(PartyCmd.UpdateMechaInfo, Json.Serialize(upd));
        }

        private void BroadcastPartyMemberInfoLocked(bool toggleDifForExisting, BridgedClient newlyJoined)
        {
            List<BridgedClient> joined = _clients.Where(c => c.IsJoined).ToList();

            foreach (BridgedClient target in joined)
            {
                bool toggle = toggleDifForExisting && (target != newlyJoined);

                if (target.IsModded)
                {
                    // Full 4-cabinet PartyMemberInfo for modded client
                    WireMechaInfo hm = _hostMecha.Clone();
                    if (toggle)
                    {
                        for (int s = 0; s < 2; s++) if (hm.Entrys[s]) hm.FumenDifs[s] = (hm.FumenDifs[s] + 1) % 4;
                    }
                    BinWriter w = new BinWriter();
                    hm.WriteTo(w);
                    for (int i = 0; i < 3; i++)
                    {
                        if (i < joined.Count) joined[i].Mecha.WriteTo(w);
                        else new WireMechaInfo().WriteTo(w);
                    }
                    SendDownstreamBinary(target, PartyCmd.PartyMemberInfo, w.ToArray());
                }
                else
                {
                    // Projected 2-cabinet PartyMemberInfo for unmodded client.
                    // Pack up to 2 other players into vRemote (MechaInfo[0]) for gameplay + UI,
                    // and if there is a 3rd other player (4-player SinglePlayer room) while target's
                    // own 2P slot (vSelf.Entrys[1]) is empty, display that 4th player in vSelf.Entrys[1]
                    // so CALL your FRIENDS shows all 4 players (0/4) without affecting GamePlayManager!
                    WireMechaInfo vRemote = new WireMechaInfo
                    {
                        IsJoin = true,
                        IpAddress = HostStubIp,
                        MusicID = _musicId
                    };
                    WireMechaInfo vSelf = target.Mecha.Clone();
                    ProjectedSource[] proj = new ProjectedSource[2];
                    int packedRemote = 0;

                    // Pack Host first, then other joined clients
                    for (int s = 0; s < 2; s++)
                    {
                        if (!_hostMecha.Entrys[s]) continue;
                        if (packedRemote < 2)
                        {
                            CopyMechaSlot(_hostMecha, s, vRemote, packedRemote);
                            proj[packedRemote] = new ProjectedSource { Valid = true, Ip = HostStubIp, Side = s };
                            packedRemote++;
                        }
                        else if (!vSelf.Entrys[1])
                        {
                            CopyMechaSlot(_hostMecha, s, vSelf, 1);
                        }
                    }
                    foreach (BridgedClient other in joined)
                    {
                        if (other == target) continue;
                        for (int s = 0; s < 2; s++)
                        {
                            if (!other.Mecha.Entrys[s]) continue;
                            if (packedRemote < 2)
                            {
                                CopyMechaSlot(other.Mecha, s, vRemote, packedRemote);
                                proj[packedRemote] = new ProjectedSource { Valid = true, Ip = other.StubIp, Side = s };
                                packedRemote++;
                            }
                            else if (!vSelf.Entrys[1])
                            {
                                CopyMechaSlot(other.Mecha, s, vSelf, 1);
                            }
                        }
                    }

                    if (toggle)
                    {
                        for (int s = 0; s < 2; s++)
                        {
                            if (vRemote.Entrys[s]) vRemote.FumenDifs[s] = (vRemote.FumenDifs[s] + 1) % 4;
                        }
                    }

                    target.UnmoddedProjection = proj;
                    BinWriter w = new BinWriter();
                    vRemote.WriteTo(w);
                    vSelf.WriteTo(w);
                    SendDownstreamBinary(target, PartyCmd.PartyMemberInfo, w.ToArray());
                }
            }
        }

        private static void CopyMechaSlot(WireMechaInfo src, int ss, WireMechaInfo dst, int ds)
        {
            dst.Entrys[ds] = true;
            dst.UserIDs[ds] = src.UserIDs[ss];
            dst.UserNames[ds] = src.UserNames[ss];
            dst.IconIDs[ds] = src.IconIDs[ss];
            dst.FumenDifs[ds] = src.FumenDifs[ss];
            dst.Rateing[ds] = src.Rateing[ss];
            dst.ClassValue[ds] = src.ClassValue[ss];
            dst.MaxClassValue[ds] = src.MaxClassValue[ss];
            dst.UserType[ds] = src.UserType[ss];
        }

        private void BroadcastPartyMemberStateLocked()
        {
            List<BridgedClient> joined = _clients.Where(c => c.IsJoined).ToList();
            foreach (BridgedClient target in joined)
            {
                if (target.IsModded)
                {
                    int[] list = new int[4];
                    list[0] = _hostState;
                    for (int i = 0; i < 3 && i < joined.Count; i++) list[i + 1] = joined[i].State;
                    SendDownstreamJson(target, PartyCmd.PartyMemberState,
                        "{\"StateList\":[" + string.Join(",", list.Select(x => x.ToString()).ToArray()) + "]}");
                }
                else
                {
                    SendDownstreamJson(target, PartyCmd.PartyMemberState,
                        "{\"StateList\":[" + _hostState + "," + target.State + "]}");
                }
            }
        }

        private void TickPlayAggregationLocked(bool isFinal)
        {
            long now = LobbyState.NowMs();
            if (!isFinal && now - _lastTickBroadcastMs < 200) return;
            _lastTickBroadcastMs = now;

            List<BridgedClient> joined = _clients.Where(c => c.IsJoined).ToList();

            // 1) Push aggregated ClientPlayInfo upstream to Recruiter Host (packed sides 0..1)
            if (_upstreamJoined)
            {
                WireClientPlayInfo up = new WireClientPlayInfo
                {
                    IpAddress = VirtualIp,
                    Count = ++_upstreamSendCount
                };
                for (int s = 0; s < 2; s++)
                {
                    if (!_upstreamProjection[s].Valid) continue;
                    BridgedClient src = joined.FirstOrDefault(c => c.StubIp == _upstreamProjection[s].Ip);
                    if (src == null) continue;
                    int ss = _upstreamProjection[s].Side;
                    up.IsValids[s] = true;
                    up.Achieves[s] = src.LastPlay.Achieves[ss];
                    up.Combos[s] = src.LastPlay.Combos[ss];
                    up.MissNums[s] = src.LastPlay.MissNums[ss];
                    up.Miss[s] = src.LastPlay.Miss[ss];
                    up.GameOvers[s] = src.LastPlay.GameOvers[ss];
                    up.FullCombos[s] = src.LastPlay.FullCombos[ss];
                    up.NowFullCombos[s] = src.LastPlay.NowFullCombos[ss];
                }
                SendUpstreamBinary(PartyCmd.ClientPlayInfo, up.Serialize());
            }

            // 2) Compute TRUE 4-player scores, ranks (1..4), Chain, MaxChain, IsFullChain
            WirePartyPlayInfo full4 = new WirePartyPlayInfo(4);
            full4.Member[0] = CopyHostPlay();
            for (int i = 0; i < 3 && i < joined.Count; i++)
            {
                full4.Member[i + 1] = BuildMemberPlayFromClient(joined[i]);
            }

            // Rank calculation across all 8 slots (4 cabinets x 2 sides)
            int[] scores = new int[8];
            bool[] activeSlot = new bool[8];
            for (int m = 0; m < 4; m++)
            {
                WireMechaInfo mi = (m == 0) ? _hostMecha : (m - 1 < joined.Count ? joined[m - 1].Mecha : null);
                for (int s = 0; s < 2; s++)
                {
                    int idx = m * 2 + s;
                    bool en = mi != null && mi.Entrys[s];
                    activeSlot[idx] = en;
                    scores[idx] = en ? full4.Member[m].Achieves[s] : -1;
                }
            }
            for (int i = 0; i < 8; i++)
            {
                byte rank = 1;
                if (activeSlot[i])
                {
                    for (int j = 0; j < 8; j++)
                    {
                        if (activeSlot[j] && scores[j] > scores[i]) rank++;
                    }
                }
                full4.Member[i / 2].Rankings[i % 2] = rank;
            }

            // Chain calculation across all active players
            bool anyMiss = false;
            int totalCombo = 0;
            int activePlayers = 0;
            int fcPlayers = 0;
            int totalMissNums = 0;
            for (int m = 0; m < 4; m++)
            {
                WireMechaInfo mi = (m == 0) ? _hostMecha : (m - 1 < joined.Count ? joined[m - 1].Mecha : null);
                if (mi == null) continue;
                for (int s = 0; s < 2; s++)
                {
                    if (!mi.Entrys[s]) continue;
                    activePlayers++;
                    if (full4.Member[m].Miss[s]) anyMiss = true;
                    totalMissNums += full4.Member[m].MissNums[s];
                    totalCombo += full4.Member[m].Combos[s];
                    if (!full4.Member[m].GameOvers[s] && full4.Member[m].FullCombos[s] != 0 && full4.Member[m].MissNums[s] == 0)
                        fcPlayers++;
                }
            }

            if (anyMiss)
            {
                _chain = 0;
                _chainMiss++;
            }
            else
            {
                _chain = totalCombo;
                if (_chain > _maxChain) _maxChain = _chain;
            }
            if (isFinal)
            {
                _isFullChain = (activePlayers >= 2 && _chainMiss == 0 && totalMissNums == 0 && fcPlayers == activePlayers);
                full4.CalcStatus = 1;
            }

            _partyPlaySeq++;
            _chainHistory.Enqueue(new WireChainHistory { PacketNo = _partyPlaySeq, Chain = _chain });
            while (_chainHistory.Count > 10) _chainHistory.Dequeue();

            WireChainHistory[] histArr = _chainHistory.ToArray();
            for (int i = 0; i < histArr.Length && i < 10; i++) full4.ChainHistory[i] = histArr[i];
            full4.Chain = _chain;
            full4.ChainMiss = _chainMiss;
            full4.MaxChain = _maxChain;
            full4.IsFullChain = _isFullChain;

            // 3) Send tailored PartyPlayInfo to each downstream client
            byte[] full4Bytes = full4.Serialize();
            foreach (BridgedClient target in joined)
            {
                if (!target.IsActive) continue;
                if (target.IsModded)
                {
                    SendDownstreamBinary(target, PartyCmd.PartyPlayInfo, full4Bytes);
                }
                else
                {
                    WirePartyPlayInfo proj2 = ProjectPlayInfoForUnmodded(target, full4);
                    SendDownstreamBinary(target, PartyCmd.PartyPlayInfo, proj2.Serialize());
                }
            }
        }

        private WireMemberPlayInfo CopyHostPlay()
        {
            WireMemberPlayInfo m = new WireMemberPlayInfo { IpAddress = HostStubIp, IsActive = true };
            if (_hostHasPlay)
            {
                for (int s = 0; s < 2; s++)
                {
                    m.Achieves[s] = _hostPlay.Achieves[s];
                    m.Combos[s] = _hostPlay.Combos[s];
                    m.MissNums[s] = _hostPlay.MissNums[s];
                    m.Miss[s] = _hostPlay.Miss[s];
                    m.GameOvers[s] = _hostPlay.GameOvers[s];
                    m.FullCombos[s] = _hostPlay.FullCombos[s];
                    m.NowFullCombos[s] = _hostPlay.NowFullCombos[s];
                }
            }
            return m;
        }

        private static WireMemberPlayInfo BuildMemberPlayFromClient(BridgedClient c)
        {
            WireMemberPlayInfo m = new WireMemberPlayInfo { IpAddress = c.StubIp, IsActive = c.IsActive };
            for (int s = 0; s < 2; s++)
            {
                m.Achieves[s] = c.LastPlay.Achieves[s];
                m.Combos[s] = c.LastPlay.Combos[s];
                m.MissNums[s] = c.LastPlay.MissNums[s];
                m.Miss[s] = c.LastPlay.Miss[s];
                m.GameOvers[s] = c.LastPlay.GameOvers[s];
                m.FullCombos[s] = c.LastPlay.FullCombos[s];
                m.NowFullCombos[s] = c.LastPlay.NowFullCombos[s];
            }
            return m;
        }

        private WirePartyPlayInfo ProjectPlayInfoForUnmodded(BridgedClient target, WirePartyPlayInfo full4)
        {
            WirePartyPlayInfo p2 = new WirePartyPlayInfo(2);
            p2.Chain = full4.Chain;
            p2.ChainMiss = full4.ChainMiss;
            p2.MaxChain = full4.MaxChain;
            p2.CalcStatus = full4.CalcStatus;
            p2.IsFullChain = full4.IsFullChain;
            for (int i = 0; i < 10; i++) p2.ChainHistory[i] = full4.ChainHistory[i];

            WireMemberPlayInfo vRemote = new WireMemberPlayInfo { IpAddress = HostStubIp, IsActive = true };
            for (int ds = 0; ds < 2; ds++)
            {
                if (!target.UnmoddedProjection[ds].Valid) continue;
                uint sip = target.UnmoddedProjection[ds].Ip;
                int ss = target.UnmoddedProjection[ds].Side;
                WireMemberPlayInfo src = full4.Member.FirstOrDefault(x => x.IpAddress == sip);
                if (src == null) continue;
                vRemote.Rankings[ds] = src.Rankings[ss];
                vRemote.Achieves[ds] = src.Achieves[ss];
                vRemote.Combos[ds] = src.Combos[ss];
                vRemote.MissNums[ds] = src.MissNums[ss];
                vRemote.Miss[ds] = src.Miss[ss];
                vRemote.GameOvers[ds] = src.GameOvers[ss];
                vRemote.FullCombos[ds] = src.FullCombos[ss];
                vRemote.NowFullCombos[ds] = src.NowFullCombos[ss];
            }

            WireMemberPlayInfo selfM = full4.Member.FirstOrDefault(x => x.IpAddress == target.StubIp)
                                       ?? new WireMemberPlayInfo { IpAddress = target.StubIp, IsActive = true };

            p2.Member[0] = vRemote;
            p2.Member[1] = selfM;
            return p2;
        }

        private void SendUpstreamJson(int cmd, string json)
        {
            uint rv = _hostRomVer != 0 ? _hostRomVer : _romVer;
            uint dv = _hostDataVer != 0 ? _hostDataVer : _dataVer;
            SendUpstream(PartyPacket.MakeJson(rv, dv, cmd, json));
        }

        private void SendUpstreamBinary(int cmd, byte[] payload)
        {
            uint rv = _hostRomVer != 0 ? _hostRomVer : _romVer;
            uint dv = _hostDataVer != 0 ? _hostDataVer : _dataVer;
            SendUpstream(PartyPacket.MakeBinary(rv, dv, cmd, payload));
        }

        private void SendDownstreamJson(BridgedClient bc, int cmd, string json)
        {
            if (bc == null) return;
            uint rv = bc.RomVer != 0 ? bc.RomVer : _romVer;
            uint dv = bc.DataVer != 0 ? bc.DataVer : _dataVer;
            SendDownstream(bc, PartyPacket.MakeJson(rv, dv, cmd, json));
        }

        private void SendDownstreamBinary(BridgedClient bc, int cmd, byte[] payload)
        {
            if (bc == null) return;
            uint rv = bc.RomVer != 0 ? bc.RomVer : _romVer;
            uint dv = bc.DataVer != 0 ? bc.DataVer : _dataVer;
            SendDownstream(bc, PartyPacket.MakeBinary(rv, dv, cmd, payload));
        }

        private void SendUpstream(PartyPacket pkt)
        {
            if (!_upstreamAccepted || HostRelay == null) return;
            HostRelay.Send(new FutariMsg
            {
                Cmd = FutariCmd.DATA_SEND,
                Proto = FutariProto.TCP,
                Sid = UpstreamSid,
                Src = VirtualIp,
                SPort = UpstreamSrcPort,
                Dst = HostStubIp,
                DPort = 50100,
                Data = Convert.ToBase64String(pkt.Encode())
            });
        }

        private void SendDownstream(BridgedClient bc, PartyPacket pkt)
        {
            if (bc == null || bc.Relay == null) return;
            bc.Relay.Send(new FutariMsg
            {
                Cmd = FutariCmd.DATA_SEND,
                Proto = FutariProto.TCP,
                Sid = bc.StreamId,
                Src = HostStubIp,
                SPort = 50100,
                Dst = bc.StubIp,
                DPort = bc.ClientPort,
                Data = Convert.ToBase64String(pkt.Encode())
            });
        }

        private void SendUpstreamTcpClose()
        {
            if (HostRelay == null) return;
            HostRelay.Send(new FutariMsg
            {
                Cmd = FutariCmd.CTL_TCP_CLOSE,
                Proto = FutariProto.TCP,
                Sid = UpstreamSid,
                Src = VirtualIp,
                SPort = UpstreamSrcPort,
                Dst = HostStubIp,
                DPort = 50100
            });
        }

        private void SendDownstreamTcpClose(BridgedClient bc)
        {
            if (bc == null || bc.Relay == null) return;
            bc.Relay.Send(new FutariMsg
            {
                Cmd = FutariCmd.CTL_TCP_CLOSE,
                Proto = FutariProto.TCP,
                Sid = bc.StreamId,
                Src = HostStubIp,
                SPort = 50100,
                Dst = bc.StubIp,
                DPort = bc.ClientPort
            });
        }

        private void SaveMatchScoreLocked()
        {
            if (!_inPlayPhase) return;
            if (string.IsNullOrEmpty(_matchId))
                _matchId = LobbyState.NowMs().ToString() + "_" + HostStubIp.ToString();

            List<Dictionary<string, object>> entries = new List<Dictionary<string, object>>();

            for (int s = 0; s < 2; s++)
            {
                if (!_hostMecha.Entrys[s]) continue;
                entries.Add(new Dictionary<string, object>
                {
                    { "name", _hostMecha.UserNames[s] ?? "" },
                    { "role", "Host" },
                    { "difficulty", _hostMecha.FumenDifs[s] },
                    { "achieve", _hostHasPlay ? _hostPlay.Achieves[s] : 0 },
                    { "combo", _hostHasPlay ? _hostPlay.Combos[s] : 0 },
                    { "miss", _hostHasPlay ? _hostPlay.MissNums[s] : 0 },
                    { "fc", _hostHasPlay ? _hostPlay.FullCombos[s] : 0 }
                });
            }

            foreach (BridgedClient c in _clients)
            {
                if (!c.IsJoined) continue;
                for (int s = 0; s < 2; s++)
                {
                    if (!c.Mecha.Entrys[s]) continue;
                    entries.Add(new Dictionary<string, object>
                    {
                        { "name", c.Mecha.UserNames[s] ?? "" },
                        { "role", "Client" },
                        { "difficulty", c.Mecha.FumenDifs[s] },
                        { "achieve", c.HasPlayData ? c.LastPlay.Achieves[s] : 0 },
                        { "combo", c.HasPlayData ? c.LastPlay.Combos[s] : 0 },
                        { "miss", c.HasPlayData ? c.LastPlay.MissNums[s] : 0 },
                        { "fc", c.HasPlayData ? c.LastPlay.FullCombos[s] : 0 }
                    });
                }
            }

            if (entries.Count == 0) return;

            // Sort by achieve descending and assign true 4-player ranks (ties share same rank)
            entries.Sort((a, b) => Convert.ToInt32(b["achieve"]).CompareTo(Convert.ToInt32(a["achieve"])));
            for (int i = 0; i < entries.Count; i++)
            {
                int ach = Convert.ToInt32(entries[i]["achieve"]);
                int rank = 1;
                for (int j = 0; j < entries.Count; j++)
                {
                    if (Convert.ToInt32(entries[j]["achieve"]) > ach) rank++;
                }
                entries[i]["rank"] = rank;
            }

            MusicMeta meta = MusicDatabase.Lookup(_musicId);
            List<string> coverUrls = MusicDatabase.GetCoverUrls(_musicId, meta);
            Dictionary<string, object> record = new Dictionary<string, object>
            {
                { "matchId", _matchId },
                { "timestampMs", LobbyState.NowMs() },
                { "musicId", _musicId },
                { "musicTitle", meta.Title },
                { "musicArtist", meta.Artist },
                { "musicBpm", meta.Bpm },
                { "musicCategory", meta.Category },
                { "musicType", MusicDatabase.GetChartType(_musicId) },
                { "jacketId", meta.JacketId },
                { "coverUrl", coverUrls.Count > 0 ? coverUrls[0] : "" },
                { "coverUrls", coverUrls },
                { "maxChain", _maxChain },
                { "isFullChain", _isFullChain },
                { "playerCount", entries.Count },
                { "players", entries }
            };

            _lobby.Scores.UpsertMatch(record);
            _scoreSavedOnce = true;
            Program.Log("SCORE", string.Format("Saved match score: {0} ({1} players, MaxSYNC={2})",
                meta.Title, entries.Count, _maxChain));
        }

        private void DisposeLocked()
        {
            if (_disposed) return;
            if (!_scoreSavedOnce && _inPlayPhase && (_hostHasPlay || _clients.Any(c => c.HasPlayData)))
            {
                SaveMatchScoreLocked();
            }
            _disposed = true;
            _hasReachedResult = true;
            if (_heartbeatTimer != null)
            {
                try { _heartbeatTimer.Dispose(); } catch { }
                _heartbeatTimer = null;
            }
            _relay.UnregisterRoomStreams(this);
            PartyRoomBridge dummy;
            _lobby.Rooms.TryRemove(HostStubIp, out dummy);
            Program.Log("BRIDGE", "Room " + IpHelper.FormatIp(HostStubIp) + " disposed.");
        }
    }

    // =========================================================================
    // TCP Relay Server (Port 20101)
    // =========================================================================
    internal class RelayClient
    {
        public string Keychip;
        public uint StubIp;
        public TcpClient Tcp;
        public StreamWriter Writer;
        public readonly object WriteLock = new object();
        public readonly Dictionary<uint, uint> TcpStreams = new Dictionary<uint, uint>();
        public readonly HashSet<uint> PendingStreams = new HashSet<uint>();

        public void Send(FutariMsg msg)
        {
            lock (WriteLock)
            {
                try
                {
                    Writer.WriteLine(msg.ToString());
                    Writer.Flush();
                }
                catch
                {
                    try { Tcp.Close(); } catch { }
                }
            }
        }
    }

    internal class BridgeStreamRef
    {
        public PartyRoomBridge Room;
        public BridgedClient Client; // null if upstream (Recruiter Host) stream
    }

    internal class RelayServer
    {
        private readonly int _port;
        private readonly LobbyState _lobby;
        public readonly ConcurrentDictionary<uint, RelayClient> Clients = new ConcurrentDictionary<uint, RelayClient>();
        private readonly ConcurrentDictionary<string, BridgeStreamRef> _bridgeStreams = new ConcurrentDictionary<string, BridgeStreamRef>();

        public RelayServer(int port, LobbyState lobby)
        {
            _port = port;
            _lobby = lobby;
        }

        private static string StreamKey(uint clientIp, uint sid) { return clientIp.ToString() + ":" + sid.ToString(); }

        public void RegisterBridgeStream(uint clientIp, uint sid, PartyRoomBridge room, BridgedClient bc)
        {
            _bridgeStreams[StreamKey(clientIp, sid)] = new BridgeStreamRef { Room = room, Client = bc };
        }

        public void UnregisterBridgeStream(uint clientIp, uint sid)
        {
            BridgeStreamRef dummy;
            _bridgeStreams.TryRemove(StreamKey(clientIp, sid), out dummy);
        }

        public void RegisterUpstreamStream(uint hostIp, uint sid, PartyRoomBridge room)
        {
            _bridgeStreams[StreamKey(hostIp, sid)] = new BridgeStreamRef { Room = room, Client = null };
        }

        public void UnregisterRoomStreams(PartyRoomBridge room)
        {
            foreach (KeyValuePair<string, BridgeStreamRef> kv in _bridgeStreams)
            {
                if (kv.Value.Room == room)
                {
                    BridgeStreamRef dummy;
                    _bridgeStreams.TryRemove(kv.Key, out dummy);
                }
            }
        }

        public void Start()
        {
            TcpListener listener = new TcpListener(IPAddress.Any, _port);
            listener.Start();
            Program.Log("RELAY", "Listening on TCP :" + _port);

            while (true)
            {
                try
                {
                    TcpClient tcp = listener.AcceptTcpClient();
                    tcp.NoDelay = true;
                    tcp.ReceiveTimeout = 45000;
                    try { tcp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true); } catch { }
                    Thread t = new Thread(() => HandleConnection(tcp)) { IsBackground = true };
                    t.Start();
                }
                catch (Exception ex)
                {
                    Program.Log("ERROR", "Relay accept error: " + ex.Message);
                }
            }
        }

        private void HandleConnection(TcpClient tcp)
        {
            RelayClient rc = null;
            string remoteEp = tcp.Client.RemoteEndPoint != null ? tcp.Client.RemoteEndPoint.ToString() : "?";
            try
            {
                NetworkStream ns = tcp.GetStream();
                StreamReader reader = new StreamReader(ns, Encoding.UTF8);
                StreamWriter writer = new StreamWriter(ns, new UTF8Encoding(false)) { AutoFlush = true };

                while (tcp.Connected)
                {
                    string line = reader.ReadLine();
                    if (line == null) break;
                    line = line.Trim('\uFEFF', '\r', '\n');
                    if (line.Length == 0) continue;

                    FutariMsg msg = FutariMsg.FromString(line);
                    if (msg.Cmd == FutariCmd.CTL_START)
                    {
                        string keychip = msg.Data ?? "";
                        uint stubIp = IpHelper.HashToUInt(keychip);
                        rc = new RelayClient { Keychip = keychip, StubIp = stubIp, Tcp = tcp, Writer = writer };
                        RelayClient old;
                        if (Clients.TryGetValue(stubIp, out old) && old != rc)
                        {
                            try { old.Tcp.Close(); } catch { }
                        }
                        Clients[stubIp] = rc;
                        rc.Send(new FutariMsg { Cmd = FutariCmd.CTL_START, Data = "version=1" });
                        Program.Log("RELAY", string.Format("[+] Registered {0} -> {1} ({2}) | Online: {3}",
                            remoteEp, keychip, IpHelper.FormatIp(stubIp), Clients.Count));
                    }
                    else if (rc != null)
                    {
                        HandleClientMessage(rc, msg);
                    }
                }
            }
            catch (IOException) { }
            catch (Exception ex)
            {
                if (Program.Verbose) Program.Log("RELAY", "Client error (" + remoteEp + "): " + ex.Message);
            }
            finally
            {
                if (rc != null)
                {
                    RelayClient cur;
                    if (Clients.TryGetValue(rc.StubIp, out cur) && cur == rc)
                    {
                        RelayClient dummy;
                        Clients.TryRemove(rc.StubIp, out dummy);
                    }

                    // Notify any rooms this client was participating in
                    foreach (KeyValuePair<string, BridgeStreamRef> kv in _bridgeStreams)
                    {
                        if (kv.Key.StartsWith(rc.StubIp.ToString() + ":"))
                        {
                            BridgeStreamRef bsr;
                            if (_bridgeStreams.TryRemove(kv.Key, out bsr))
                            {
                                if (bsr.Client != null) bsr.Room.OnDownstreamClosed(bsr.Client);
                                else bsr.Room.OnHostDisconnected();
                            }
                        }
                    }
                    PartyRoomBridge hostedRoom;
                    if (_lobby.Rooms.TryGetValue(rc.StubIp, out hostedRoom))
                    {
                        hostedRoom.OnHostDisconnected();
                    }

                    Program.Log("RELAY", string.Format("[-] Disconnected {0} ({1}) | Online: {2}",
                        rc.Keychip, IpHelper.FormatIp(rc.StubIp), Clients.Count));
                }
                try { tcp.Close(); } catch { }
            }
        }

        private void HandleClientMessage(RelayClient rc, FutariMsg msg)
        {
            switch (msg.Cmd)
            {
                case FutariCmd.CTL_HEARTBEAT:
                    rc.Send(new FutariMsg { Cmd = FutariCmd.CTL_HEARTBEAT });
                    break;

                case FutariCmd.CTL_TCP_CONNECT:
                    if (!msg.Sid.HasValue || !msg.Dst.HasValue) return;
                    // Intercept Party port 50100 connections when 4P Bridge is enabled
                    if (Program.Bridge4P && msg.DPort.HasValue && msg.DPort.Value == 50100 && msg.Dst.Value != rc.StubIp)
                    {
                        RecruitEntry recruit;
                        RelayClient hostRc;
                        if (_lobby.Recruits.TryGetValue(msg.Dst.Value, out recruit) &&
                            Clients.TryGetValue(msg.Dst.Value, out hostRc))
                        {
                            PartyRoomBridge room = _lobby.Rooms.GetOrAdd(msg.Dst.Value,
                                _ => new PartyRoomBridge(_lobby, this, recruit, hostRc));
                            if (room.AcceptDownstreamConnect(rc, msg.Sid.Value, msg.SPort ?? 0))
                            {
                                return;
                            }
                        }
                    }

                    // Standard WorldLink relay fallback
                    RelayClient target;
                    if (!Clients.TryGetValue(msg.Dst.Value, out target)) return;
                    lock (rc.PendingStreams)
                    {
                        if (rc.PendingStreams.Count > 16) return;
                        rc.PendingStreams.Add(msg.Sid.Value);
                    }
                    FutariMsg fwdConn = msg.Clone();
                    fwdConn.Src = rc.StubIp;
                    fwdConn.Dst = target.StubIp;
                    target.Send(fwdConn);
                    break;

                case FutariCmd.CTL_TCP_ACCEPT:
                    if (!msg.Sid.HasValue) return;
                    BridgeStreamRef upRef;
                    if (_bridgeStreams.TryGetValue(StreamKey(rc.StubIp, msg.Sid.Value), out upRef) && upRef.Client == null)
                    {
                        upRef.Room.OnUpstreamAccepted();
                        return;
                    }

                    if (!msg.Dst.HasValue) return;
                    RelayClient initiator;
                    if (!Clients.TryGetValue(msg.Dst.Value, out initiator)) return;
                    lock (initiator.PendingStreams)
                    {
                        if (!initiator.PendingStreams.Remove(msg.Sid.Value)) return;
                    }
                    lock (initiator.TcpStreams) { initiator.TcpStreams[msg.Sid.Value] = rc.StubIp; }
                    lock (rc.TcpStreams) { rc.TcpStreams[msg.Sid.Value] = initiator.StubIp; }
                    FutariMsg fwdAcc = msg.Clone();
                    fwdAcc.Src = rc.StubIp;
                    fwdAcc.Dst = initiator.StubIp;
                    initiator.Send(fwdAcc);
                    break;

                case FutariCmd.DATA_SEND:
                    if (msg.Proto == FutariProto.TCP && msg.Sid.HasValue)
                    {
                        BridgeStreamRef bsr;
                        if (_bridgeStreams.TryGetValue(StreamKey(rc.StubIp, msg.Sid.Value), out bsr))
                        {
                            byte[] raw = string.IsNullOrEmpty(msg.Data) ? new byte[0] : Convert.FromBase64String(msg.Data);
                            if (bsr.Client != null) bsr.Room.OnDownstreamData(bsr.Client, raw);
                            else bsr.Room.OnUpstreamData(raw);
                            return;
                        }
                    }

                    uint dstIp = 0;
                    if (msg.Sid.HasValue)
                    {
                        lock (rc.TcpStreams) { rc.TcpStreams.TryGetValue(msg.Sid.Value, out dstIp); }
                    }
                    if (dstIp == 0 && msg.Dst.HasValue) dstIp = msg.Dst.Value;
                    RelayClient sendTarget;
                    if (dstIp != 0 && Clients.TryGetValue(dstIp, out sendTarget))
                    {
                        FutariMsg fwd = msg.Clone();
                        fwd.Src = rc.StubIp;
                        fwd.Dst = sendTarget.StubIp;
                        sendTarget.Send(fwd);
                    }
                    break;

                case FutariCmd.DATA_BROADCAST:
                    if (msg.Proto != FutariProto.UDP) return;
                    foreach (RelayClient other in Clients.Values)
                    {
                        FutariMsg bc = msg.Clone();
                        bc.Src = rc.StubIp;
                        other.Send(bc);
                    }
                    break;

                case FutariCmd.CTL_TCP_CLOSE:
                    if (msg.Sid.HasValue)
                    {
                        BridgeStreamRef bsr;
                        if (_bridgeStreams.TryRemove(StreamKey(rc.StubIp, msg.Sid.Value), out bsr))
                        {
                            if (bsr.Client != null) bsr.Room.OnDownstreamClosed(bsr.Client);
                            else bsr.Room.OnUpstreamClosed();
                            return;
                        }
                    }
                    break;
            }
        }
    }

    // =========================================================================
    // Zero-Admin HTTP/1.1 Lobby & Web Dashboard Server (Port 20100)
    // =========================================================================
    internal class HttpLobbyServer
    {
        private readonly int _httpPort;
        private readonly int _relayPort;
        private readonly string _publicHost;
        private readonly LobbyState _lobby;
        private readonly RelayServer _relay;
        private static readonly SimpleJson Json = new SimpleJson();

        public HttpLobbyServer(int httpPort, int relayPort, string publicHost, LobbyState lobby, RelayServer relay)
        {
            _httpPort = httpPort;
            _relayPort = relayPort;
            _publicHost = publicHost;
            _lobby = lobby;
            _relay = relay;
        }

        public void Start()
        {
            TcpListener listener = new TcpListener(IPAddress.Any, _httpPort);
            listener.Start();
            Program.Log("HTTP", "Listening on http://0.0.0.0:" + _httpPort + "/");

            while (true)
            {
                try
                {
                    TcpClient tcp = listener.AcceptTcpClient();
                    tcp.ReceiveTimeout = 15000;
                    tcp.SendTimeout = 15000;
                    ThreadPool.QueueUserWorkItem(_ => HandleHttp(tcp));
                }
                catch (Exception ex)
                {
                    Program.Log("ERROR", "HTTP accept error: " + ex.Message);
                }
            }
        }

        private void HandleHttp(TcpClient tcp)
        {
            try
            {
                using (tcp)
                using (NetworkStream ns = tcp.GetStream())
                {
                    byte[] headerBuf = ReadUntilHeaderEnd(ns);
                    if (headerBuf == null || headerBuf.Length == 0) return;

                    int headerEnd = FindHeaderEnd(headerBuf);
                    string headerText = Encoding.ASCII.GetString(headerBuf, 0, headerEnd);
                    string[] lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
                    if (lines.Length == 0) return;

                    string[] reqLine = lines[0].Split(' ');
                    if (reqLine.Length < 2) return;
                    string method = reqLine[0].ToUpperInvariant();
                    string path = reqLine[1].Split('?')[0];

                    Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 1; i < lines.Length; i++)
                    {
                        int col = lines[i].IndexOf(':');
                        if (col > 0) headers[lines[i].Substring(0, col).Trim()] = lines[i].Substring(col + 1).Trim();
                    }

                    int contentLength = 0;
                    string clVal;
                    if (headers.TryGetValue("Content-Length", out clVal)) int.TryParse(clVal, out contentLength);

                    int bodyOffset = headerEnd + 4;
                    int alreadyRead = headerBuf.Length - bodyOffset;
                    string expectVal;
                    if (contentLength > 0 && alreadyRead < contentLength &&
                        headers.TryGetValue("Expect", out expectVal) &&
                        expectVal.IndexOf("100-continue", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        byte[] cont = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                        ns.Write(cont, 0, cont.Length);
                        ns.Flush();
                    }
                    byte[] bodyBytes = new byte[contentLength];
                    if (contentLength > 0)
                    {
                        int toCopy = Math.Min(alreadyRead, contentLength);
                        if (toCopy > 0) Array.Copy(headerBuf, bodyOffset, bodyBytes, 0, toCopy);
                        int read = toCopy;
                        while (read < contentLength)
                        {
                            int n = ns.Read(bodyBytes, read, contentLength - read);
                            if (n <= 0) break;
                            read += n;
                        }
                    }
                    string body = contentLength > 0 ? Encoding.UTF8.GetString(bodyBytes) : "";

                    string hostHeader;
                    headers.TryGetValue("Host", out hostHeader);
                    string fwdProto;
                    headers.TryGetValue("X-Forwarded-Proto", out fwdProto);
                    string reqHost = ExtractHostOnly(hostHeader);
                    string relayHost = !string.IsNullOrEmpty(_publicHost) ? _publicHost : (string.IsNullOrEmpty(reqHost) ? "127.0.0.1" : reqHost);
                    string displayLobbyUrl = BuildDisplayLobbyUrl(hostHeader, fwdProto, relayHost);

                    Route(ns, method, path, body, relayHost, displayLobbyUrl);
                }
            }
            catch { }
        }

        private string BuildDisplayLobbyUrl(string hostHeader, string fwdProto, string relayHost)
        {
            if (!string.IsNullOrEmpty(Program.PublicUrl)) return Program.PublicUrl;
            string scheme = (!string.IsNullOrEmpty(fwdProto) && fwdProto.IndexOf("https", StringComparison.OrdinalIgnoreCase) >= 0) ? "https" : "http";
            if (!string.IsNullOrEmpty(hostHeader))
            {
                // Behind reverse proxy (e.g. Nginx Proxy Manager), Host has no port (or custom public port)
                return scheme + "://" + hostHeader.Trim();
            }
            if (scheme == "https") return "https://" + relayHost;
            return "http://" + relayHost + ":" + _httpPort;
        }

        private void Route(NetworkStream ns, string method, string path, string body, string relayHost, string displayLobbyUrl)
        {
            if (method == "GET" && path == "/info")
            {
                string resp = Json.Serialize(new { relayHost = relayHost, relayPort = _relayPort });
                WriteResponse(ns, 200, "application/json; charset=UTF-8", resp);
                return;
            }

            if (method == "GET" && path == "/online")
            {
                _lobby.CleanupExpired();
                string resp = Json.Serialize(new { totalUsers = _relay.Clients.Count, activeRecruits = _lobby.Recruits.Count });
                WriteResponse(ns, 200, "application/json; charset=UTF-8", resp);
                return;
            }

            if (method == "GET" && path == "/recruit/list")
            {
                WriteResponse(ns, 200, "text/plain; charset=UTF-8", _lobby.BuildRecruitListText());
                return;
            }

            if (method == "POST" && path == "/recruit/start")
            {
                string err;
                if (_lobby.HandleRecruitStart(body, out err))
                    WriteResponse(ns, 200, "text/plain; charset=UTF-8", "OK");
                else
                    WriteResponse(ns, 400, "text/plain; charset=UTF-8", err ?? "Bad Request");
                return;
            }

            if (method == "POST" && path == "/recruit/finish")
            {
                int code; string err;
                if (_lobby.HandleRecruitFinish(body, out code, out err))
                    WriteResponse(ns, 200, "text/plain; charset=UTF-8", "OK");
                else
                    WriteResponse(ns, code, "text/plain; charset=UTF-8", err ?? "Error");
                return;
            }

            if (method == "GET" && path == "/api/status")
            {
                _lobby.CleanupExpired();
                List<object> rooms = new List<object>();
                HashSet<uint> seenHosts = new HashSet<uint>();
                foreach (PartyRoomBridge r in _lobby.Rooms.Values)
                {
                    if (r.IsDisposed) continue;
                    rooms.Add(r.GetStatusSummary());
                    seenHosts.Add(r.HostStubIp);
                }
                // Also show newly opened recruiting rooms before the first client joins
                foreach (RecruitEntry rec in _lobby.Recruits.Values)
                {
                    if (seenHosts.Contains(rec.HostIp)) continue;
                    List<object> players = new List<object>();
                    for (int s = 0; s < 2; s++)
                    {
                        if (rec.HostMecha != null && rec.HostMecha.Entrys[s])
                            players.Add(new { name = rec.HostMecha.UserNames[s], role = "Host", modded = false, state = "Recruiting", ready = false, difficulty = rec.HostMecha.FumenDifs[s], achieve = 0, combo = 0, miss = 0, fc = 0 });
                    }
                    MusicMeta meta = MusicDatabase.Lookup(rec.MusicID);
                    List<string> coverUrls = MusicDatabase.GetCoverUrls(rec.MusicID, meta);
                    rooms.Add(new Dictionary<string, object>
                    {
                        { "hostIp", IpHelper.FormatIp(rec.HostIp) },
                        { "musicId", rec.MusicID },
                        { "musicTitle", meta.Title },
                        { "musicArtist", meta.Artist },
                        { "musicBpm", meta.Bpm },
                        { "musicCategory", meta.Category },
                        { "musicType", MusicDatabase.GetChartType(rec.MusicID) },
                        { "jacketId", meta.JacketId },
                        { "coverUrl", coverUrls.Count > 0 ? coverUrls[0] : "" },
                        { "coverUrls", coverUrls },
                        { "inPlay", false },
                        { "waitingOnly", true },
                        { "chain", 0 },
                        { "maxChain", 0 },
                        { "isFullChain", false },
                        { "playerCount", players.Count },
                        { "maxPlayers", Program.MaxPlayersPerRoom },
                        { "players", players }
                    });
                }
                string resp = Json.Serialize(new
                {
                    onlineUsers = _relay.Clients.Count,
                    activeRecruits = _lobby.Recruits.Count,
                    bridge4P = Program.Bridge4P,
                    maxPlayersPerRoom = Program.MaxPlayersPerRoom,
                    musicDbCount = MusicDatabase.Count,
                    relayHost = relayHost,
                    relayPort = _relayPort,
                    rooms = rooms,
                    recentMatches = _lobby.Scores.GetRecent(30)
                });
                WriteResponse(ns, 200, "application/json; charset=UTF-8", resp);
                return;
            }

            if (method == "GET" && path == "/api/history")
            {
                string resp = Json.Serialize(new
                {
                    retentionHours = 24,
                    matches = _lobby.Scores.GetRecent(100)
                });
                WriteResponse(ns, 200, "application/json; charset=UTF-8", resp);
                return;
            }

            if ((method == "POST" || method == "GET") && path == "/api/music/refresh")
            {
                string result = MusicDatabase.SyncOnlineNow();
                string resp = Json.Serialize(new { ok = true, count = MusicDatabase.Count, message = result });
                WriteResponse(ns, 200, "application/json; charset=UTF-8", resp);
                return;
            }

            if (method == "GET" && path.StartsWith("/covers/", StringComparison.OrdinalIgnoreCase))
            {
                string fname = path.Substring("/covers/".Length);
                if (!string.IsNullOrEmpty(fname) && fname.IndexOf("..") < 0 && fname.IndexOf('/') < 0 && fname.IndexOf('\\') < 0)
                {
                    string full = Path.Combine(MusicDatabase.CoversDir, fname);
                    if (File.Exists(full))
                    {
                        string ct = fname.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || fname.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
                            ? "image/jpeg" : "image/png";
                        WriteBinaryResponse(ns, 200, ct, File.ReadAllBytes(full), true);
                        return;
                    }
                }
                WriteResponse(ns, 404, "text/plain; charset=UTF-8", "Not Found");
                return;
            }

            if (method == "GET" && (path == "/" || path == "/index.html"))
            {
                WriteResponse(ns, 200, "text/html; charset=UTF-8", BuildDashboardHtml(displayLobbyUrl));
                return;
            }

            WriteResponse(ns, 404, "text/plain; charset=UTF-8", "Not Found");
        }

        private string BuildDashboardHtml(string lobbyUrl)
        {
            return "<!doctype html><html lang='zh-Hant'><head><meta charset='utf-8'>"
                + "<meta name='viewport' content='width=device-width,initial-scale=1'>"
                + "<title>WorldLink 4P Server</title>"
                + "<style>"
                + "body{font-family:system-ui,-apple-system,sans-serif;background:#0f172a;color:#e2e8f0;max-width:780px;margin:24px auto;padding:0 14px}"
                + ".card{background:#1e293b;border-radius:14px;padding:18px;margin-bottom:16px;box-shadow:0 4px 16px rgba(0,0,0,.3)}"
                + "h1{margin:0 0 8px;color:#38bdf8;font-size:24px}h3{margin:0 0 12px;color:#f1f5f9}"
                + "code{background:#0f172a;padding:2px 6px;border-radius:4px;color:#a5f3fc}"
                + "pre{background:#0f172a;padding:12px;border-radius:8px;overflow:auto;margin:0}"
                + ".badge{display:inline-block;padding:2px 8px;border-radius:999px;font-size:12px;font-weight:600;background:#0284c7;color:#fff;margin-left:6px;vertical-align:middle}"
                + ".b-play{background:#16a34a}.b-wait{background:#d97706}.b-full{background:#dc2626}"
                + ".b-dx{background:#f97316;margin-left:0;margin-right:6px}.b-std{background:#2563eb;margin-left:0;margin-right:6px}.b-utage{background:#db2777;margin-left:0;margin-right:6px}"
                + ".room{display:flex;gap:14px;align-items:flex-start;background:#0f172a;border:1px solid #334155;border-radius:12px;padding:12px;margin-bottom:10px}"
                + ".room:last-child{margin-bottom:0}"
                + ".cover{width:76px;height:76px;border-radius:10px;object-fit:cover;background:#1e293b;flex-shrink:0;border:1px solid #334155}"
                + ".rinfo{flex:1;min-width:0}"
                + ".rtitle{font-size:16px;font-weight:700;color:#f8fafc;line-height:1.35;word-break:break-word}"
                + ".rsub{font-size:12px;color:#94a3b8;margin:4px 0 8px}"
                + ".players{display:flex;flex-wrap:wrap;gap:6px}"
                + ".pill{background:#1e293b;border:1px solid #334155;border-radius:8px;padding:3px 8px;font-size:13px;color:#e2e8f0}"
                + ".pill-host{border-color:#38bdf8;color:#7dd3fc}"
                + ".pill-rdy{border-color:#22c55e;background:#052e16;color:#86efac}"
                + ".dif{display:inline-block;padding:1px 5px;border-radius:4px;font-size:11px;font-weight:700;color:#fff;margin-right:4px}"
                + ".d0{background:#22c55e}.d1{background:#eab308;color:#111}.d2{background:#ef4444}.d3{background:#a855f7}.d4{background:#e2e8f0;color:#6b21a8}"
                + ".stbl{width:100%;border-collapse:collapse;margin-top:6px;font-size:13px}"
                + ".stbl td{padding:4px 6px;border-top:1px solid #1e293b}"
                + ".rk{font-weight:800;width:36px}.rk1{color:#facc15}.rk2{color:#cbd5e1}.rk3{color:#fb923c}.rk4{color:#94a3b8}"
                + ".ach{font-family:ui-monospace,SFMono-Regular,monospace;font-weight:700;text-align:right;white-space:nowrap}"
                + ".fc{display:inline-block;padding:1px 5px;border-radius:4px;font-size:11px;font-weight:700;background:#0ea5e9;color:#fff;margin-left:4px}"
                + ".fc-ap{background:#f59e0b;color:#111}"
                + "</style></head><body>"
                + "<div class='card'><h1>WorldLink 4P Server</h1><p style='margin:0 0 10px;color:#cbd5e1'>獨立 4 人跨機台聯機大廳＋中繼伺服器（免開遊戲、相容未裝 4P Mod 的玩家，並支援 <code>/online</code>）</p>"
                + "<div id='stats'>讀取中...</div></div>"
                + "<div class='card'><h3>WorldLink.toml 設定</h3><pre id='tomlcfg'>LobbyUrl=\"" + lobbyUrl + "\"\nDebug=false</pre></div>"
                + "<div class='card'><h3>目前活動房間</h3><div id='rooms'>無活動房間</div></div>"
                + "<div class='card'><h3>最近 24 小時對戰成績紀錄</h3><div id='history' style='color:#94a3b8'>尚無結算紀錄</div></div>"
                + "<script>"
                + (string.IsNullOrEmpty(Program.PublicUrl) ? "if(window.location&&window.location.origin&&window.location.origin.startsWith('http')){document.getElementById('tomlcfg').textContent='LobbyUrl=\"'+window.location.origin+'\"\\nDebug=false';}" : "")
                + "const PH='data:image/svg+xml;utf8,'+encodeURIComponent('<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 80 80\"><rect width=\"80\" height=\"80\" rx=\"10\" fill=\"#1e293b\"/><text x=\"40\" y=\"50\" text-anchor=\"middle\" font-size=\"34\" fill=\"#64748b\">♪</text></svg>');"
                + "const DIF_N=['BAS','ADV','EXP','MAS','Re:M'];"
                + "const FC_N=['','FC','FC+','AP','AP+'];"
                + "function esc(s){return String(s??'').replace(/[&<>\"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','\"':'&quot;',\"'\":'&#39;'}[c]));}"
                + "function fmtAch(v){return ((Number(v)||0)/10000).toFixed(4)+'%';}"
                + "function gradeOf(v){v=Number(v)||0;if(v>=1005000)return 'SSS+';if(v>=1000000)return 'SSS';if(v>=995000)return 'SS+';if(v>=990000)return 'SS';if(v>=980000)return 'S+';if(v>=970000)return 'S';if(v>=940000)return 'AAA';if(v>=900000)return 'AA';if(v>=800000)return 'A';if(v>=750000)return 'BBB';if(v>=700000)return 'BB';if(v>=600000)return 'B';if(v>=500000)return 'C';return 'D';}"
                + "function fmtTime(ms){const d=new Date(Number(ms)||0);const p=n=>String(n).padStart(2,'0');return p(d.getMonth()+1)+'/'+p(d.getDate())+' '+p(d.getHours())+':'+p(d.getMinutes())+':'+p(d.getSeconds());}"
                + "function difBadge(d){d=Number(d);if(isNaN(d)||d<0||d>4)return '';return '<span class=\"dif d'+d+'\">'+DIF_N[d]+'</span>';}"
                + "function fcBadge(f){f=Number(f)||0;if(f<=0||f>=FC_N.length)return '';return '<span class=\"fc '+(f>=3?'fc-ap':'')+'\">'+FC_N[f]+'</span>';}"
                + "function imgErr(el){try{const list=JSON.parse(el.dataset.urls||'[]');const idx=+(el.dataset.idx||0)+1;"
                + "if(idx<list.length){el.dataset.idx=idx;el.src=list[idx];}else{el.onerror=null;el.src=PH;}}catch(e){el.onerror=null;el.src=PH;}}"
                + "function renderRoom(rm){"
                + "const maxP=rm.maxPlayers||4;const full=rm.playerCount>=maxP;"
                + "const st=rm.inPlay?'<span class=\"badge b-play\">遊玩中</span>':(rm.waitingOnly?'<span class=\"badge b-wait\">等待加入</span>':(full?'<span class=\"badge b-full\">已滿</span>':'<span class=\"badge\">招募中</span>'));"
                + "const tCls=rm.musicType==='DX'?'b-dx':(rm.musicType==='宴'?'b-utage':'b-std');"
                + "const tBadge=rm.musicType?'<span class=\"badge '+tCls+'\">'+esc(rm.musicType)+'</span>':'';"
                + "const title=esc(rm.musicTitle||('曲目 #'+rm.musicId));"
                + "const metaParts=[];if(rm.musicArtist)metaParts.push(esc(rm.musicArtist));if(rm.musicCategory)metaParts.push(esc(rm.musicCategory));if(rm.musicBpm)metaParts.push('BPM '+esc(rm.musicBpm));metaParts.push('ID '+rm.musicId);"
                + "const urls=Array.isArray(rm.coverUrls)&&rm.coverUrls.length?rm.coverUrls:(rm.coverUrl?[rm.coverUrl]:[PH]);"
                + "let body='';"
                + "if(rm.inPlay){"
                + "const syncTxt=' · <b>SYNC '+(rm.chain||0)+'</b> (Max '+(rm.maxChain||0)+')';"
                + "const rows=(rm.players||[]).slice().sort((a,b)=>(b.achieve||0)-(a.achieve||0)).map((p,i)=>'<tr><td class=\"rk rk'+Math.min(4,i+1)+'\">#'+(i+1)+'</td><td>'+difBadge(p.difficulty)+esc(p.name)+' <span style=\"color:#64748b\">('+esc(p.role)+')</span></td><td class=\"ach\">'+fmtAch(p.achieve)+' '+fcBadge(p.fc)+'</td></tr>').join('');"
                + "body='<div class=\"rsub\">'+metaParts.join(' · ')+' · <b>'+rm.playerCount+' / '+maxP+' 人</b>'+syncTxt+st+'</div><table class=\"stbl\">'+rows+'</table>';"
                + "}else{"
                + "const pls=(rm.players||[]).map(p=>'<span class=\"pill '+(p.ready?'pill-rdy':(p.role==='Host'?'pill-host':''))+'\">'+difBadge(p.difficulty)+esc(p.name)+' ('+esc(p.role)+(p.modded?'/4PMod':'')+(p.ready?' · ✓已準備':'')+')</span>').join('');"
                + "body='<div class=\"rsub\">'+metaParts.join(' · ')+' · <b>'+rm.playerCount+' / '+maxP+' 人</b>'+st+'</div><div class=\"players\">'+pls+'</div>';"
                + "}"
                + "return '<div class=\"room\">'"
                + "+'<img class=\"cover\" src=\"'+esc(urls[0])+'\" data-idx=\"0\" data-urls=\"'+esc(JSON.stringify(urls))+'\" onerror=\"imgErr(this)\" alt=\"cover\">'"
                + "+'<div class=\"rinfo\"><div class=\"rtitle\">'+tBadge+title+'</div>'+body+'</div></div>';}"
                + "function renderMatch(m){"
                + "const tCls=m.musicType==='DX'?'b-dx':(m.musicType==='宴'?'b-utage':'b-std');"
                + "const tBadge=m.musicType?'<span class=\"badge '+tCls+'\">'+esc(m.musicType)+'</span>':'';"
                + "const title=esc(m.musicTitle||('曲目 #'+m.musicId));"
                + "const urls=Array.isArray(m.coverUrls)&&m.coverUrls.length?m.coverUrls:(m.coverUrl?[m.coverUrl]:[PH]);"
                + "const fcSync=m.isFullChain?' <span class=\"badge b-play\">FULL SYNC</span>':'';"
                + "const rows=(m.players||[]).map(p=>{"
                + "const rk=p.rank||1;const rLbl=rk===1?'1st':(rk===2?'2nd':(rk===3?'3rd':rk+'th'));"
                + "return '<tr><td class=\"rk rk'+Math.min(4,rk)+'\">'+rLbl+'</td><td>'+difBadge(p.difficulty)+esc(p.name)+' <span style=\"color:#64748b\">('+esc(p.role)+')</span></td><td class=\"ach\">'+fmtAch(p.achieve)+' <span style=\"color:#38bdf8\">'+gradeOf(p.achieve)+'</span>'+fcBadge(p.fc)+'</td></tr>';"
                + "}).join('');"
                + "return '<div class=\"room\">'"
                + "+'<img class=\"cover\" src=\"'+esc(urls[0])+'\" data-idx=\"0\" data-urls=\"'+esc(JSON.stringify(urls))+'\" onerror=\"imgErr(this)\" alt=\"cover\">'"
                + "+'<div class=\"rinfo\">'"
                + "+'<div class=\"rtitle\">'+tBadge+title+'</div>'"
                + "+'<div class=\"rsub\">'+fmtTime(m.timestampMs)+' · '+(m.playerCount||0)+' 人對戰 · Max SYNC <b>'+(m.maxChain||0)+'</b>'+fcSync+'</div>'"
                + "+'<table class=\"stbl\">'+rows+'</table>'"
                + "+'</div></div>';}"
                + "async function upd(){try{const r=await fetch('/api/status');const d=await r.json();"
                + "document.getElementById('stats').innerHTML='線上人數: <b>'+d.onlineUsers+'</b> | 招募中: <b>'+d.activeRecruits+'</b> | 每房上限: <b>'+(d.maxPlayersPerRoom||4)+' 人</b> | 4P 橋接: <b>'+(d.bridge4P?'開啟':'關閉')+'</b>';"
                + "document.getElementById('rooms').innerHTML=d.rooms.length?d.rooms.map(renderRoom).join(''):'無活動房間';"
                + "const hs=d.recentMatches||[];"
                + "document.getElementById('history').innerHTML=hs.length?hs.map(renderMatch).join(''):'尚無結算紀錄';"
                + "}catch(e){}}upd();setInterval(upd,2000);</script></body></html>";
        }

        private static string ExtractHostOnly(string hostHeader)
        {
            if (string.IsNullOrEmpty(hostHeader)) return "";
            int col = hostHeader.LastIndexOf(':');
            if (col > 0 && !hostHeader.EndsWith("]")) return hostHeader.Substring(0, col);
            return hostHeader;
        }

        private static byte[] ReadUntilHeaderEnd(NetworkStream ns)
        {
            MemoryStream ms = new MemoryStream();
            byte[] chunk = new byte[2048];
            while (ms.Length < 65536)
            {
                int n = ns.Read(chunk, 0, chunk.Length);
                if (n <= 0) break;
                ms.Write(chunk, 0, n);
                byte[] cur = ms.ToArray();
                if (FindHeaderEnd(cur) >= 0) return cur;
            }
            return ms.ToArray();
        }

        private static int FindHeaderEnd(byte[] b)
        {
            for (int i = 0; i <= b.Length - 4; i++)
            {
                if (b[i] == 13 && b[i + 1] == 10 && b[i + 2] == 13 && b[i + 3] == 10) return i;
            }
            return -1;
        }

        private static void WriteResponse(NetworkStream ns, int code, string contentType, string body)
        {
            WriteBinaryResponse(ns, code, contentType, Encoding.UTF8.GetBytes(body ?? ""), false);
        }

        private static void WriteBinaryResponse(NetworkStream ns, int code, string contentType, byte[] bodyBytes, bool allowCache)
        {
            if (bodyBytes == null) bodyBytes = new byte[0];
            string statusText = code == 200 ? "OK" : (code == 404 ? "Not Found" : "Bad Request");
            string cacheHdr = allowCache ? "public, max-age=86400" : "no-store";
            string hdr = string.Format(
                "HTTP/1.1 {0} {1}\r\nContent-Type: {2}\r\nContent-Length: {3}\r\nCache-Control: {4}\r\nAccess-Control-Allow-Origin: *\r\nConnection: close\r\n\r\n",
                code, statusText, contentType, bodyBytes.Length, cacheHdr);
            byte[] hdrBytes = Encoding.ASCII.GetBytes(hdr);
            ns.Write(hdrBytes, 0, hdrBytes.Length);
            if (bodyBytes.Length > 0) ns.Write(bodyBytes, 0, bodyBytes.Length);
            ns.Flush();
        }
    }
}
