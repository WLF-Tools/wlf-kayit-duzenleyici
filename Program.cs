using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WLFKayit
{
    // Kariyer kaydinda yabanci oyuncu kuralini kapatir.
    //
    // Oyun acilirken cloud\career.wlf dosyasini kendi kaydiyla karsilastirir; dosyanin savedAt degeri
    // oyunun bildigi kopyadan farkliysa dosyadaki kariyeri yukler (onceki kaydi da kendi icinde yedekler).
    // Bu arac en yeni kaydi okur, foreignRules alanini false yapar ve career.wlf'i oyunun bicimiyle
    // (gzip, CRC-32 sağlama degeri) yeniden yazar. Kalan isi oyun yapar: kural kapali bir kariyer
    // acildiginda listede olmayan oyunculari listeye kendisi geri alir.
    static class Program
    {
        static readonly string GameDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "World League Football");
        static readonly string CloudPath = Path.Combine(GameDir, "cloud", "career.wlf");
        static readonly string BlobDir = Path.Combine(GameDir, "IndexedDB", "wlf_game_0.indexeddb.blob");
        static readonly string BackupDir = Path.Combine(GameDir, "WLF-Yedekler");
        static readonly byte[] BlobMarker = Encoding.ASCII.GetBytes("wlfRawDeflateUtf8");
        static readonly byte[] BlobData = { (byte)'"', 4, (byte)'d', (byte)'a', (byte)'t', (byte)'a', (byte)'B' };
        static readonly byte[] CareerKey = Encoding.ASCII.GetBytes(",\"career\":");

        static bool auto, tr;
        static readonly string LangFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WLF-Kayit-Duzenleyici", "dil.txt");

        // Metnin secili dildeki hali. Dil: --dil, sonra son secilen, yoksa sistemin dili (Turkce disi her dil icin Ingilizce).
        static string S(string turkish, string english) => tr ? turkish : english;

        static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            string src = null, dst = null, lang = null;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--kaynak" && i + 1 < args.Length) src = args[++i];
                else if (args[i] == "--hedef" && i + 1 < args.Length) dst = args[++i];
                else if (args[i] == "--dil" && i + 1 < args.Length) lang = args[++i];
                else if (args[i] == "--evet") auto = true;
            }
            try { lang ??= File.Exists(LangFile) ? File.ReadAllText(LangFile).Trim() : null; } catch { }
            tr = lang != null ? lang == "tr" : (GetUserDefaultUILanguage() & 0x3ff) == 0x1f; // 0x1f: Turkce
            Header();
            int code;
            try { code = Run(src, dst); }
            catch (Exception ex)
            {
                Console.WriteLine();
                Console.WriteLine(S("Hata: ", "Error: ") + ex.Message);
                Console.WriteLine(S("Kayıt değiştirilmedi.", "The save was not changed."));
                code = 1;
            }
            Pause();
            return code;
        }

        // Windows'un arayuz dili (InvariantGlobalization acikken CultureInfo bunu vermez).
        [DllImport("kernel32.dll")]
        static extern ushort GetUserDefaultUILanguage();

        static void Header()
        {
            Console.WriteLine(S("WLF Kayıt Düzenleyici", "WLF Save Editor"));
            Console.WriteLine(S("Yabancı oyuncu kuralını kariyerin tüm liglerinde kapatır.", "Turns off the foreign player rule in every league of your career."));
            Console.WriteLine();
        }

        static void SaveLang()
        {
            try { Directory.CreateDirectory(Path.GetDirectoryName(LangFile)); File.WriteAllText(LangFile, tr ? "tr" : "en"); } catch { }
        }

        static int Run(string src, string dst)
        {
            bool real = dst == null;
            dst ??= CloudPath;

            if (real && Process.GetProcessesByName("World League Football").Length > 0)
            {
                Console.WriteLine(S("Oyun açık. Önce oyunu tamamen kapat, sonra bu aracı tekrar çalıştır.",
                                    "The game is running. Close it completely, then run this tool again."));
                return 2;
            }

            string source = src ?? LatestSave() ?? throw new Exception(S("Kariyer kaydı bulunamadı.", "No career save found."));
            bool fromCloudFile = IsGzip(source);
            DateTime savedAt = File.GetLastWriteTime(source);
            Console.WriteLine(S("Kayıt okunuyor...", "Reading the save..."));

            // Kariyer metni ve career.wlf zarfi (oyun surumu, bicim surumu).
            byte[] text; int careerStart, textLen;
            JsonObject envelope;
            if (fromCloudFile)
            {
                text = Gunzip(source, out textLen);
                int at = IndexOf(text, Math.Min(textLen, 1 << 16), CareerKey, 0);
                if (at < 0 || text[0] != (byte)'{') throw new Exception(S("career.wlf biçimi tanınmadı.", "career.wlf format not recognised."));
                envelope = JsonNode.Parse(Encoding.UTF8.GetString(text, 0, at) + "}").AsObject();
                careerStart = at + CareerKey.Length;
            }
            else
            {
                text = Unescape(ReadBlob(source, out textLen), ref textLen);
                careerStart = 0;
                string template = File.Exists(CloudPath) ? CloudPath
                    : throw new Exception(S("Oyun sürümünü okumak için career.wlf gerekli, bulunamadı.", "career.wlf is needed to read the game version and was not found."));
                var t = Gunzip(template, out int tl, 1 << 16);
                int at = IndexOf(t, tl, CareerKey, 0);
                if (at < 0) throw new Exception(S("career.wlf biçimi tanınmadı.", "career.wlf format not recognised."));
                envelope = JsonNode.Parse(Encoding.UTF8.GetString(t, 0, at) + "}").AsObject();
            }
            if ((string)envelope["format"] != "wlf-career") throw new Exception(S("Bu bir kariyer kaydı değil.", "This is not a career save."));

            var keys = RootKeys(text, careerStart, textLen, out int careerEnd,
                new HashSet<string> { "foreignRules", "foreignListsBack", "schemaVersion", "mode", "userTeamId" });
            if (careerEnd < 0) throw new Exception(S("Kayıt eksik ya da bozuk.", "The save is incomplete or damaged."));

            string Val(string k) => keys.TryGetValue(k, out var v) && v.end > v.start ? Encoding.UTF8.GetString(text, v.start, v.end - v.start) : null;
            string mode = Val("mode")?.Trim('"');
            string rules = Val("foreignRules");
            if (!int.TryParse(Val("schemaVersion"), out int schema)) throw new Exception(S("Kaydın biçim sürümü okunamadı.", "Could not read the save's schema version."));

            void Report()
            {
                Console.WriteLine(S("Kayıt: ", "Save: ") + source);
                Console.WriteLine(S("Kayıt saati: ", "Saved at: ") + savedAt.ToString(tr ? "dd.MM.yyyy HH:mm" : "dd/MM/yyyy HH:mm"));
                Console.WriteLine(S("Oyun modu: ", "Game mode: ") + (mode == "CLASSIC" ? S("Klasik", "Classic") : mode ?? "?"));
            }
            Report();
            if (mode != "CLASSIC")
            {
                Console.WriteLine(S("Yabancı kuralı yalnız Klasik modda uygulanıyor; bu kariyerde değiştirilecek bir şey yok.",
                                    "The foreign player rule only applies in Classic mode, so there is nothing to change in this career."));
                return 0;
            }
            if (rules != "true")
            {
                Console.WriteLine(S("Yabancı kuralı bu kariyerde zaten kapalı.", "The foreign player rule is already off in this career."));
                return 0;
            }

            while (true)
            {
                Console.WriteLine(S("Yabancı kuralı: AÇIK", "Foreign player rule: ON"));
                Console.WriteLine();
                Console.WriteLine(S("Kapatılınca tüm liglerde yabancı sınırı, liste (kadro kaydı) sınırı ve Avrupa kupası\nlistesi kalkar. Listede olmayan oyuncular oyun açılınca listeye geri alınır.",
                                    "Turning it off removes the foreign player limit, the squad registration list and the\nEuropean cup list in every league. Unregistered players are put back on the list when the game loads."));
                string a = Ask(S("Yabancı kuralı kapatılsın mı? (E/H, English için L): ", "Turn off the foreign player rule? (Y/N, L for Türkçe): "));
                if (a == "l")
                {
                    tr = !tr; SaveLang();
                    try { Console.Clear(); } catch (IOException) { Console.WriteLine(); }
                    Header(); Report();
                    continue;
                }
                if (a == "e" || a == "evet" || a == "y" || a == "yes") break;
                Console.WriteLine(S("Vazgeçildi, kayıt değiştirilmedi.", "Cancelled, the save was not changed."));
                return 0;
            }

            // Yeni kariyer metni: degistirilen deger disinda ayni baytlar.
            var (vs, ve) = keys["foreignRules"];
            var pieces = new List<ArraySegment<byte>>
            {
                new ArraySegment<byte>(text, careerStart, vs - careerStart),
                new ArraySegment<byte>(Encoding.ASCII.GetBytes("false")),
                new ArraySegment<byte>(text, ve, careerEnd - ve),
            };
            if (keys.TryGetValue("foreignListsBack", out var back) && back.end > back.start)
            {
                // Oyunun listeleri geri alma adimi bu isaret yoksa calisir.
                pieces[2] = new ArraySegment<byte>(text, ve, back.start - ve);
                pieces.Add(new ArraySegment<byte>(Encoding.ASCII.GetBytes("false")));
                pieces.Add(new ArraySegment<byte>(text, back.end, careerEnd - back.end));
            }

            Console.WriteLine();
            Console.WriteLine(S("Sağlama değeri hesaplanıyor...", "Computing the checksum..."));
            string check = Utf16Crc(pieces).ToString("x8");

            envelope["schema"] = schema;
            envelope["savedAt"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");
            envelope["check"] = check;
            envelope.Remove("career");
            string head = envelope.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            byte[] headBytes = Encoding.UTF8.GetBytes(head.Substring(0, head.Length - 1) + ",\"career\":");
            var tail = fromCloudFile ? new ArraySegment<byte>(text, careerEnd, textLen - careerEnd) : new ArraySegment<byte>(new[] { (byte)'}' });

            if (real && File.Exists(CloudPath))
            {
                Directory.CreateDirectory(BackupDir);
                string bak = Path.Combine(BackupDir, "career-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".wlf");
                File.Copy(CloudPath, bak);
                Console.WriteLine(S("Yedek alındı: ", "Backup saved: ") + bak);
            }

            Console.WriteLine(S("Kayıt yazılıyor...", "Writing the save..."));
            string part = dst + ".duzenleniyor";
            using (var fs = new FileStream(part, FileMode.Create, FileAccess.Write))
            using (var gz = new GZipStream(fs, CompressionLevel.Optimal))
            {
                gz.Write(headBytes);
                foreach (var p in pieces) gz.Write(p);
                gz.Write(tail);
            }
            File.Move(part, dst, true);

            Console.WriteLine();
            Console.WriteLine(S("Tamam. Yabancı kuralı kapatıldı.", "Done. The foreign player rule is now off."));
            if (real)
            {
                Console.WriteLine(S("Oyunu açtığında düzenlenmiş kariyer yüklenecek.", "The edited career will load when you start the game."));
                Console.WriteLine(S("Steam bulut kaydı için seçim isterse bu bilgisayardaki kaydı seç.", "If Steam asks about the cloud save, choose the one on this computer."));
                Console.WriteLine(S("Geri dönmek için yedeği career.wlf adıyla cloud klasörüne kopyalaman yeterli.", "To undo, copy the backup into the cloud folder as career.wlf."));
            }
            return 0;
        }

        // career.wlf ile oyunun veritabanindaki en yeni kariyer kaydindan yenisi.
        static string LatestSave()
        {
            FileInfo best = File.Exists(CloudPath) ? new FileInfo(CloudPath) : null;
            if (!Directory.Exists(BlobDir)) return best?.FullName;
            var blobs = new DirectoryInfo(BlobDir).GetFiles("*", SearchOption.AllDirectories);
            Array.Sort(blobs, (a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
            foreach (var b in blobs)
            {
                // career.wlf oyun kapanirken veritabanindan birkac saniye sonra yazilir.
                if (best != null && b.LastWriteTimeUtc <= best.LastWriteTimeUtc.AddMinutes(1)) break;
                if (b.Length < 1 << 20) continue;
                if (IsCareerBlob(b.FullName)) return b.FullName;
            }
            return best?.FullName;
        }

        static FileStream OpenShared(string path) =>
            new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        static bool IsGzip(string path)
        {
            using var fs = OpenShared(path);
            return fs.ReadByte() == 0x1f && fs.ReadByte() == 0x8b;
        }

        static bool IsCareerBlob(string path)
        {
            try
            {
                using var fs = OpenShared(path);
                var head = new byte[64];
                int n = fs.Read(head, 0, head.Length);
                return IndexOf(head, n, BlobMarker, 0) >= 0;
            }
            catch { return false; }
        }

        static byte[] Gunzip(string path, out int length, int most = int.MaxValue)
        {
            using var fs = OpenShared(path);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            return ReadAll(gz, out length, most);
        }

        static byte[] ReadBlob(string path, out int length)
        {
            byte[] all = File.ReadAllBytes(path);
            int at = IndexOf(all, Math.Min(all.Length, 256), BlobData, 0);
            if (at < 0) throw new Exception(S("Kayıt biçimi tanınmadı.", "Save format not recognised."));
            int pos = at + BlobData.Length;
            long size = 0;
            for (int shift = 0; ; shift += 7)
            {
                byte b = all[pos++];
                size |= (long)(b & 0x7f) << shift;
                if (b < 0x80) break;
                if (shift > 28) throw new Exception(S("Kayıt biçimi tanınmadı.", "Save format not recognised."));
            }
            if (size <= 0 || pos + size > all.Length) throw new Exception(S("Kayıt eksik.", "The save is incomplete."));
            using var ds = new DeflateStream(new MemoryStream(all, pos, (int)size), CompressionMode.Decompress);
            return ReadAll(ds, out length, int.MaxValue);
        }

        // Veritabanindaki metin ASCII disi harfleri \uXXXX olarak tutar; oyunun sağlama degeri ise
        // JSON.stringify ciktisi uzerinden hesaplanir. Harfler ayni bicime (UTF-8) cevrilir.
        static byte[] Unescape(byte[] b, ref int len)
        {
            var o = new byte[len];
            int n = 0;
            bool inStr = false;
            for (int i = 0; i < len; i++)
            {
                byte c = b[i];
                if (!inStr) { if (c == (byte)'"') inStr = true; o[n++] = c; continue; }
                if (c == (byte)'"') { inStr = false; o[n++] = c; continue; }
                if (c != (byte)'\\') { o[n++] = c; continue; }
                if (b[i + 1] != (byte)'u') { o[n++] = c; o[n++] = b[++i]; continue; }
                int cp = Hex(b, i + 2);
                int used = 6;
                if (cp >= 0xD800 && cp <= 0xDBFF && b[i + 6] == (byte)'\\' && b[i + 7] == (byte)'u')
                {
                    int lo = Hex(b, i + 8);
                    if (lo >= 0xDC00 && lo <= 0xDFFF) { cp = 0x10000 + ((cp - 0xD800) << 10) + (lo - 0xDC00); used = 12; }
                }
                bool keep = cp < 0x20 || cp == '"' || cp == '\\' || (cp >= 0xD800 && cp <= 0xDFFF);
                if (keep)
                {
                    // JSON.stringify bu kaçışları küçük harfle yazar.
                    o[n++] = c; o[n++] = (byte)'u';
                    for (int k = 2; k < 6; k++) o[n++] = (byte)char.ToLowerInvariant((char)b[i + k]);
                }
                else n += Encoding.UTF8.GetBytes(char.ConvertFromUtf32(cp), 0, cp > 0xFFFF ? 2 : 1, o, n);
                i += used - 1;
            }
            len = n;
            return o;
        }

        static int Hex(byte[] b, int at) => Convert.ToInt32(Encoding.ASCII.GetString(b, at, 4), 16);

        static byte[] ReadAll(Stream s, out int length, int most)
        {
            var buf = new byte[1 << 24];
            int n = 0;
            while (n < most)
            {
                if (n == buf.Length) Array.Resize(ref buf, (int)Math.Min((long)buf.Length * 2, Array.MaxLength));
                int r = s.Read(buf, n, Math.Min(buf.Length, most) - n);
                if (r <= 0) break;
                n += r;
            }
            length = n;
            return buf;
        }

        // Kariyer nesnesinin ust duzey anahtarlarindan istenenlerin deger konumlari; nesnenin bitisi.
        static Dictionary<string, (int start, int end)> RootKeys(byte[] b, int start, int end, out int objEnd, HashSet<string> want)
        {
            var res = new Dictionary<string, (int, int)>();
            int depth = 0;
            objEnd = -1;
            if (b[start] != (byte)'{') return res;
            for (int i = start; i < end; i++)
            {
                byte c = b[i];
                if (c == (byte)'"')
                {
                    int s = ++i;
                    while (b[i] != (byte)'"') { if (b[i] == (byte)'\\') i++; i++; }
                    if (depth == 1)
                    {
                        int j = i + 1;
                        while (Ws(b[j])) j++;
                        if (b[j] == (byte)':')
                        {
                            string key = Encoding.UTF8.GetString(b, s, i - s);
                            if (want.Contains(key))
                            {
                                int vs = j + 1;
                                while (Ws(b[vs])) vs++;
                                int ve = vs;
                                if (b[ve] == (byte)'"') { ve++; while (b[ve] != (byte)'"') { if (b[ve] == (byte)'\\') ve++; ve++; } ve++; }
                                else if (b[ve] == (byte)'{' || b[ve] == (byte)'[') ve = vs;
                                else while (b[ve] != (byte)',' && b[ve] != (byte)'}' && !Ws(b[ve])) ve++;
                                res[key] = (vs, ve);
                            }
                        }
                    }
                    continue;
                }
                if (c == (byte)'{' || c == (byte)'[') depth++;
                else if (c == (byte)'}' || c == (byte)']')
                {
                    if (--depth == 0) { objEnd = i + 1; break; }
                }
            }
            return res;
        }

        static bool Ws(byte c) => c == (byte)' ' || c == (byte)'\n' || c == (byte)'\r' || c == (byte)'\t';

        static int IndexOf(byte[] hay, int len, byte[] needle, int from)
        {
            for (int i = from; i <= len - needle.Length; i++)
            {
                int j = 0;
                while (j < needle.Length && hay[i + j] == needle[j]) j++;
                if (j == needle.Length) return i;
            }
            return -1;
        }

        // Oyunun sağlama degeri: kariyer metninin UTF-16 kod birimleri uzerinden CRC-32.
        static uint Utf16Crc(List<ArraySegment<byte>> pieces)
        {
            var dec = new UTF8Encoding(false, true).GetDecoder();
            const int Chunk = 1 << 20;
            var chars = new char[Chunk + 4];
            uint crc = 0;
            for (int p = 0; p < pieces.Count; p++)
            {
                var seg = pieces[p];
                for (int off = 0; off < seg.Count; off += Chunk)
                {
                    int n = Math.Min(Chunk, seg.Count - off);
                    bool last = p == pieces.Count - 1 && off + n == seg.Count;
                    int cn = dec.GetChars(seg.Array, seg.Offset + off, n, chars, 0, last);
                    crc = Crc32(crc, MemoryMarshal.AsBytes(chars.AsSpan(0, cn)));
                }
            }
            return crc;
        }

        static readonly uint[] Table = MakeTable();

        static uint[] MakeTable()
        {
            var t = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                t[n] = c;
            }
            return t;
        }

        static uint Crc32(uint crc, ReadOnlySpan<byte> data)
        {
            crc = ~crc;
            foreach (byte x in data) crc = Table[(crc ^ x) & 0xff] ^ (crc >> 8);
            return ~crc;
        }

        static string Ask(string q)
        {
            Console.Write(q);
            if (auto) { Console.WriteLine("E"); return "e"; }
            return Console.ReadLine()?.Trim().ToLowerInvariant() ?? "";
        }

        static void Pause()
        {
            if (auto) return;
            Console.WriteLine();
            Console.Write(S("Kapatmak için Enter'a bas.", "Press Enter to close."));
            Console.ReadLine();
        }
    }
}
