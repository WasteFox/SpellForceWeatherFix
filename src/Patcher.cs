// SpellForce Weather Fix – Patch-Logik (ohne Oberfläche). Veröffentlicht als Version 1.0 (= interne Fassung 1.2);
// die internen Vorstufen 1.0/1.1 wurden nur zum Testen verteilt und werden erkannt und aktualisiert.
//
// Fehler im Original (Steam 1.61, GOG 1.54, CD/JoWooD 1.52 gleich): Der erste Wetterwurf nach dem Laden einer Karte nutzt
// den Zufallswert 0 (er wird erst später je Spieltick gesetzt) ⇒ Wetter 0 (klarer Himmel), auch wenn die Karte dafür 0 %
// vorsieht; das Kartenwetter kommt erst nach 90 s + 30 s Überblendung. Belege: docs\ANALYSE.md „Wetterwechsel im Spiel“.
//
// Eingriffe (je Fassung über Bytemuster gefunden, nur relative Sprünge bzw. zur Laufzeit gelesene Adressen ⇒ ASLR-fest):
//  1. Wurf-Funktion (Steam 0x705510, GOG 0x672580, CD 0x6725a0), Stelle nach „Wechsel fällig?“: Ist der Zustand noch frisch
//     (letzter = nächster Wechsel = 0), dann
//       – Anteils-Tabelle der Karte noch leer ⇒ wie „noch nicht fällig“ weiter (nichts ändern, im nächsten Bild erneut);
//       – sonst eigener Zufall 1..100 (rdtsc, nicht der Spiel-Zufall ⇒ Spielablauf/Gleichlauf unberührt) und Merker im
//         Argument-Platz (0xFFFFFFAA).
//  2. Ende des Wurfs: mit Merker „letzter Wechsel −= 300“ ⇒ das neue Wetter erscheint ohne 30-s-Überblendung. Der letzte
//     Wechsel ist danach negativ – das ist zugleich die Kennung „erster Wurf vom Fix, noch kein regulärer Wechsel“.
//  3. Atmosphere:WeatherActivate (Steam 0x8ce870, GOG 0x774070, CD 0x774090): Setzt ein Skript den Himmel, solange diese
//     Kennung steht, wird der Wurf-Zustand auf frisch (0/0) zurückgesetzt ⇒ im nächsten Bild wird sofort neu gewürfelt.
//     Grund (Nutzer-Befund 26.11., analysis\weather_state.txt): Beim ersten Betreten eines Spiels läuft ConGameMenuInit →
//     conweatherinit.lua AtmoInit() (WeatherActivate 0..7, zuletzt 0) erst NACH dem ersten Wurf und setzte den Himmel auf
//     Wetter 0 zurück; der Wurf-Zustand stand da schon auf „nächster Wechsel in 150 s“.
//     Der Zeiger auf das Wetterobjekt wird wie im Original geholt: [[Global]]+0x84, Global-Adresse aus dem (vom Lader
//     verschobenen) Operanden der Funktion selbst gelesen.
// Spätere Würfe (alle 90–209 s, 30 s Überblendung) und Wetterbefehle nach dem ersten regulären Wechsel bleiben unberührt.
// Fassung 1.2: der Sonderwurf wartet zusätzlich, bis die Spieluhr läuft (jetzt ≠ 0). Grund (Nutzer-Befund 26.11. 20:14,
//   frisch erstellter Charakter + Coop 08, analysis\weather_state.txt): Wurf bei Tick 0 (letzter = −300, nächster 1620),
//   Atmosphäre aber 0/0 und Himmelschichten im AtmoInit-Zustand – bei Tick 0 (Laden) wurde das Ergebnis verworfen oder mit
//   einer noch nicht passenden Anteils-Tabelle gewürfelt. Bei laufender Uhr sind Karte und Atmosphäre fertig. ANNAHME: alles,
//   was den Himmel beim Laden zurücksetzt, geschieht bei Tick 0 (durch den Befund gedeckt, nicht im Code verfolgt).
//   Zusätzlich 4. Eingriff am Anfang des Chunk-44-Laders (Steam 0x705920, GOG 0x672810, CD 0x672830; ecx = Wetterobjekt):
//   steht die Kennung „erster Wurf vom Fix“ (letzter < 0), wird der Zustand auf 0/0 gesetzt ⇒ beim nächsten Bild der neuen
//   Karte wird neu gewürfelt (falls der erste Wurf noch vor/zwischen Ladeschritten lag, z. B. beim Anlegen eines Charakters).
// Fassung 1 (nur Eingriffe 1 und 2, Zufall 0..100, keine Wartelogik) und Fassung 1.1 werden erkannt und aktualisiert.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

public enum PatchState { Original, PatchedOld, Patched, Unknown }

public sealed class PatchInfo
{
    public PatchState State;
    public string Version;   // erkannte Fassung
    public string Reason;    // bei Unknown
}

public static class WeatherPatcher
{
    public const string BackupSuffix = ".weatherfix-backup";
    static readonly string[] OldBackupSuffixes = { BackupSuffix, ".orig", ".vor_wetterfix" };

    enum Fx { Back, Skip, Disp }

    sealed class Cave
    {
        public byte[] Code;
        public int[] Pos; public Fx[] Kind;   // Stellen der rel32/disp32-Felder
        public int Anchor;                     // für Disp: Bezugspunkt (Adresse nach call/pop)
    }

    sealed class Profile
    {
        public string Name;
        public int?[] Fn;          // Muster Wurf-Funktion ab Beginn
        public int Hook1; public byte[] Orig1;
        public int SkipJa;         // Abstand des „ja rel8“ (Wechsel noch nicht fällig) vom Funktionsbeginn
        public int?[] Tail; public byte[] Orig2;          // Muster der Stelle 2 (am Anfang die Originalbytes)
        public int?[] Act; public byte[] Orig3; public int ActOperand;   // WeatherActivate, Operand der Global-Adresse
        public int?[] Load; public byte[] Orig4;         // Lader der Anteils-Tabelle (Chunk 44), Anfang
        public Cave C1, C2, C3, C4;
        public byte[] V1Mark;      // Kennung Fassung 1 in Höhle 1
        public int V1Len1, V1Len2; public byte V1Fill;   // Größe der Fassung-1-Höhlen und ursprünglicher Füllwert
        public byte[] CurMark; public int V2Len1;         // Kennung Fassung 1.2 (Uhr-Prüfung), Länge Höhle 1 von Fassung 1.1
    }

    static int?[] P(string s) => s.Split(' ').Select(t => t == "??" ? (int?)null : Convert.ToInt32(t, 16)).ToArray();
    static byte[] B(string s) => s.Split(' ').Select(t => Convert.ToByte(t, 16)).ToArray();

    static readonly byte[] V2Mark = B("b9 64 00 00 00 f7 f1 59 42");      // mov ecx,100; div ecx; pop ecx; inc edx

    // Höhle 3 ist für beide Fassungen gleich bis auf die nachgespielten Originalbytes
    static Cave Cave3(byte[] orig)
    {
        var head = B("50 e8 00 00 00 00 58 8b 80 00 00 00 00 85 c0 74 24 8b 00 85 c0 74 1e 8b 00 85 c0 74 18 8b 80 84 00 00 00 " +
                     "85 c0 74 0e 83 78 0c 00 7d 08 83 60 0c 00 83 60 10 00 58");
        var code = head.Concat(orig).Concat(B("e9 00 00 00 00")).ToArray();
        return new Cave { Code = code, Pos = new[] { 9, code.Length - 4 }, Kind = new[] { Fx.Disp, Fx.Back }, Anchor = 6 };
    }

    static readonly Profile[] Profiles =
    {
        new Profile   // Steam 1.61 (2021, VC14, Rahmen über ebp)
        {
            Name = "Steam 1.61",
            Fn = P("55 8b ec 53 56 57 8b 79 20 80 cb ff 8b 77 0c 39 71 10 77 ?? 8b 41 04 32 ff 32 db 2b 01"),
            Hook1 = 0x14, Orig1 = B("8b 41 04 32 ff"), SkipJa = 0x12,
            Tail = P("8b 45 14 5f 5e c7 00 1e 00 00 00 8a c7 5b 5d c2 10 00"), Orig2 = B("8b 45 14 5f 5e"),
            Act = P("55 8b ec 56 57 8b 7d 08 8b f1 83 ff 0a 73 ?? 83 7d 10 01 75 ?? 8b 0d ?? ?? ?? ?? 8b 09 e8"),
            Orig3 = B("55 8b ec 56 57"), ActOperand = 0x17,
            Load = P("55 8b ec 83 ec 10 53 8b 5d 08 56 6a 01 6a 00 8b f1 8b cb 6a 2c e8"), Orig4 = B("55 8b ec 83 ec 10"),
            C1 = new Cave
            {
                // frisch? (letzter|nächster == 0) · Uhr läuft schon (esi = jetzt ≠ 0)? · Tabelle nicht leer? · Zufall 1..100 · Merker
                Code = B("8b 41 0c 0b 41 10 75 25 85 f6 74 2b 8b 41 04 3b 01 74 24 52 51 0f 31 31 d2 b9 64 00 00 00 f7 f1 59 42 " +
                         "88 51 1c 5a c7 45 08 aa ff ff ff 8b 41 04 30 ff e9 00 00 00 00 e9 00 00 00 00"),
                Pos = new[] { 51, 56 }, Kind = new[] { Fx.Back, Fx.Skip },
            },
            C2 = new Cave { Code = B("83 7d 08 aa 75 07 81 69 0c 2c 01 00 00 8b 45 14 5f 5e e9 00 00 00 00"), Pos = new[] { 19 }, Kind = new[] { Fx.Back } },
            V1Mark = B("b9 65 00 00 00 f7 f1 59 88 51 1c"), V1Len1 = 47, V1Len2 = 23, V1Fill = 0xCC,
            CurMark = B("85 f6 74"), V2Len1 = 60,
        },
        new Profile   // GOG 1.54 und CD 1.52 (2005, VC7, Rahmen über esp; ebp = Spieluhr, al = Ergebnis 0xff)
        {
            Name = "GOG 1.54 / CD 1.52",
            Fn = P("53 55 8b 69 20 8b 55 0c 56 8b 71 10 0c ff 3b f2 77 ?? 8b 71 04 57 8b 39 33 db 2b f7 88 5c 24 14"),
            Hook1 = 0x12, Orig1 = B("8b 71 04 57 8b 39"), SkipJa = 0x10,
            Tail = P("89 51 10 5d c7 00 1e 00 00 00 8a 44 24 08 5b c2 10 00"), Orig2 = B("89 51 10 5d c7 00 1e 00 00 00"),
            Act = P("56 57 8b 7c 24 0c 83 ff 0a 8b f1 73 ?? 83 7c 24 14 01 75 ?? a1 ?? ?? ?? ?? 8b 08 e8"),
            Orig3 = B("56 57 8b 7c 24 0c"), ActOperand = 0x15,
            Load = P("83 ec 1c 53 55 8b 6c 24 28 56 57 bf 01 00 00 00 57 6a 00 8b f1 6a 2c 8b cd e8"), Orig4 = B("83 ec 1c 53 55"),
            C1 = new Cave
            {
                // Flag in den Argument-3-Platz [esp+0x18]; die Leer-Prüfung sichert esi, damit „nicht fällig“ unverändert weiterläuft
                Code = B("56 8b 71 0c 0b 71 10 5e 75 28 85 d2 74 2f 56 8b 71 04 3b 31 5e 74 26 52 51 0f 31 31 d2 b9 64 00 00 00 " +
                         "f7 f1 59 42 88 51 1c 5a c7 44 24 18 aa ff ff ff 8b 71 04 57 8b 39 e9 00 00 00 00 e9 00 00 00 00"),
                Pos = new[] { 57, 62 }, Kind = new[] { Fx.Back, Fx.Skip },
            },
            C2 = new Cave { Code = B("89 51 10 83 7c 24 14 aa 75 07 81 69 0c 2c 01 00 00 5d c7 00 1e 00 00 00 e9 00 00 00 00"), Pos = new[] { 25 }, Kind = new[] { Fx.Back } },
            V1Mark = B("b9 65 00 00 00 f7 f1 59 88 51 1c"), V1Len1 = 49, V1Len2 = 29, V1Fill = 0x00,
            CurMark = B("85 d2 74"), V2Len1 = 64,
        },
    };

    // Höhle 4 (Anfang des Chunk-44-Laders, ecx = Wetterobjekt): Kennung „erster Wurf vom Fix“ (letzter < 0) ⇒ Zustand 0/0
    static Cave Cave4(byte[] orig)
    {
        var code = B("83 79 0c 00 7d 08 83 61 0c 00 83 61 10 00").Concat(orig).Concat(B("e9 00 00 00 00")).ToArray();
        return new Cave { Code = code, Pos = new[] { code.Length - 4 }, Kind = new[] { Fx.Back } };
    }

    static WeatherPatcher() { foreach (var pr in Profiles) { pr.C3 = Cave3(pr.Orig3); pr.C4 = Cave4(pr.Orig4); } }

    // ---------- PE ----------
    sealed class Section { public uint VA, VSize, RawPtr, RawSize, HeaderOff, Chars; }
    sealed class Pe
    {
        public byte[] D; public List<Section> S = new List<Section>();
        public Pe(byte[] d)
        {
            D = d;
            if (d.Length < 0x400 || d[0] != 'M' || d[1] != 'Z') throw new InvalidDataException("not a Windows executable");
            int nt = BitConverter.ToInt32(d, 0x3c);
            if (nt <= 0 || nt > d.Length - 0x100 || BitConverter.ToUInt32(d, nt) != 0x4550 || BitConverter.ToUInt16(d, nt + 4) != 0x14c)
                throw new InvalidDataException("not a 32-bit Windows executable");
            int n = BitConverter.ToUInt16(d, nt + 6), optSize = BitConverter.ToUInt16(d, nt + 20);
            int sh = nt + 24 + optSize;
            for (int i = 0; i < n; i++)
            {
                int o = sh + i * 40;
                S.Add(new Section
                {
                    VSize = BitConverter.ToUInt32(d, o + 8), VA = BitConverter.ToUInt32(d, o + 12),
                    RawSize = BitConverter.ToUInt32(d, o + 16), RawPtr = BitConverter.ToUInt32(d, o + 20),
                    Chars = BitConverter.ToUInt32(d, o + 36), HeaderOff = (uint)o,
                });
            }
            if (!S.Any(s => (s.Chars & 0x20000000) != 0)) throw new InvalidDataException("no code section");
        }
        public Section Text => S.First(s => (s.Chars & 0x20000000) != 0);
        public uint OffToRva(uint off) { var s = S.First(x => off >= x.RawPtr && off < x.RawPtr + x.RawSize); return off - s.RawPtr + s.VA; }
        public uint RvaToOff(uint rva) { var s = S.First(x => rva >= x.VA && rva < x.VA + Math.Max(x.VSize, x.RawSize)); return rva - s.VA + s.RawPtr; }
    }

    static List<int> Find(byte[] d, int?[] p, int from, int to)
    {
        var r = new List<int>();
        to = Math.Min(to, d.Length);
        for (int i = Math.Max(0, from); i + p.Length <= to; i++)
        {
            int k = 0;
            while (k < p.Length && (p[k] == null || d[i + k] == p[k])) k++;
            if (k == p.Length) r.Add(i);
        }
        return r;
    }

    static bool Same(byte[] d, int off, byte[] b) { for (int i = 0; i < b.Length; i++) if (d[off + i] != b[i]) return false; return true; }
    static bool Contains(byte[] d, int off, int len, byte[] b)
    {
        for (int i = off; i + b.Length <= off + len && i + b.Length <= d.Length; i++) if (Same(d, i, b)) return true;
        return false;
    }
    static int?[] Open(int?[] p, int at, int len) { var q = (int?[])p.Clone(); for (int i = 0; i < len; i++) q[at + i] = null; return q; }

    sealed class Hit
    {
        public Profile Prof; public int Fn, H1, H2, H3, H4; public PatchInfo Info; public int OldKind;
    }

    static Hit Analyze(Pe pe)
    {
        var t = pe.Text; int a = (int)t.RawPtr, b = (int)(t.RawPtr + t.RawSize);
        foreach (var pr in Profiles)
        {
            var hits = Find(pe.D, Open(pr.Fn, pr.Hook1, pr.Orig1.Length), a, b);
            if (hits.Count == 0) continue;
            if (hits.Count > 1) return Fail("weather routine found more than once");
            var h = new Hit { Prof = pr, Fn = hits[0], H1 = hits[0] + pr.Hook1 };
            var h2 = Find(pe.D, Open(pr.Tail, 0, pr.Orig2.Length), h.Fn, h.Fn + 0x120);
            if (h2.Count != 1) return Fail("weather routine has an unexpected layout");
            h.H2 = h2[0];
            var h3 = Find(pe.D, Open(pr.Act, 0, pr.Orig3.Length), a, b);
            if (h3.Count != 1) return Fail("weather activation routine not found");
            h.H3 = h3[0];
            var h4 = Find(pe.D, Open(pr.Load, 0, pr.Orig4.Length), a, b);
            if (h4.Count != 1) return Fail("weather table loader not found");
            h.H4 = h4[0];

            bool o1 = Same(pe.D, h.H1, pr.Orig1), o2 = Same(pe.D, h.H2, pr.Orig2), o3 = Same(pe.D, h.H3, pr.Orig3), o4 = Same(pe.D, h.H4, pr.Orig4);
            int c1 = JumpTarget(pe, h.H1);
            bool j1 = c1 >= 0, j2 = pe.D[h.H2] == 0xE9, j3 = pe.D[h.H3] == 0xE9, j4 = pe.D[h.H4] == 0xE9;
            PatchState st;
            if (o1 && o2 && o3 && o4) st = PatchState.Original;
            else if (j1 && j2 && j3 && j4 && Contains(pe.D, c1, 40, V2Mark) && Contains(pe.D, c1, 16, pr.CurMark)) st = PatchState.Patched;
            else if (j1 && j2 && j3 && o4 && Contains(pe.D, c1, 40, V2Mark) && !Contains(pe.D, c1, 16, pr.CurMark))
            { st = PatchState.PatchedOld; h.OldKind = 2; }                // Fassung 1.1
            else if (j1 && j2 && o3 && o4 && Contains(pe.D, c1, 40, pr.V1Mark)) { st = PatchState.PatchedOld; h.OldKind = 1; }
            else st = PatchState.Unknown;
            h.Info = new PatchInfo { Version = pr.Name, State = st, Reason = st == PatchState.Unknown ? "the weather routine was modified by another patch" : null };
            return h;
        }
        return Fail("unknown game version (weather routine not found)");
    }

    static Hit Fail(string why) => new Hit { Info = new PatchInfo { State = PatchState.Unknown, Reason = why } };

    static int JumpTarget(Pe pe, int jmpOff)
    {
        if (pe.D[jmpOff] != 0xE9) return -1;
        try
        {
            uint rva = pe.OffToRva((uint)jmpOff);
            uint tgt = (uint)(rva + 5 + BitConverter.ToInt32(pe.D, jmpOff + 1));
            return (int)pe.RvaToOff(tgt);
        }
        catch { return -1; }
    }

    // Platz für den Zusatzcode: (a) Nullbyte-Rest des Codeabschnitts hinter VirtualSize (GOG/CD; VirtualSize wird erhöht,
    // höchstens bis SizeOfRawData, also im schon geladenen Bereich) oder (b) int3-Füllbytes zwischen Funktionen (Steam),
    // mit mindestens 1 Byte Abstand zu beiden Seiten (Füllbytes zwischen Funktionen werden nie ausgeführt).
    static int[] FindCaves(Pe pe, int[] needs, out uint newVSize)
    {
        var t = pe.Text; newVSize = 0;
        uint start = (t.VSize + 15) & ~15u;
        int total = needs.Sum(n => n + 8) + 8;
        if (t.RawSize > start && t.RawSize - start >= total)
        {
            int o = (int)(t.RawPtr + start);
            bool zero = true;
            for (int i = 0; i < total; i++) if (pe.D[o + i] != 0) { zero = false; break; }
            if (zero)
            {
                newVSize = start + (uint)total;
                var r = new int[needs.Length]; int p = o;
                for (int i = 0; i < needs.Length; i++) { r[i] = p; p += needs[i] + 8; }
                return r;
            }
        }
        // int3-Läufe sammeln, größte Höhle zuerst in den kleinsten passenden Lauf (je 1 Byte Abstand zu beiden Seiten)
        var runs = new List<int[]>();   // {Start, Länge}
        int a = (int)t.RawPtr, b = (int)(t.RawPtr + Math.Min(t.VSize, t.RawSize));
        for (int i = a, run = 0; i <= b; i++)
        {
            if (i < b && pe.D[i] == 0xCC) { run++; continue; }
            if (run >= 16) runs.Add(new[] { i - run, run });
            run = 0;
        }
        var res = new int[needs.Length];
        foreach (int k in Enumerable.Range(0, needs.Length).OrderByDescending(k => needs[k]))
        {
            var r = runs.Where(x => x[1] >= needs[k] + 2).OrderBy(x => x[1]).FirstOrDefault();
            if (r == null) return null;
            runs.Remove(r);
            res[k] = r[0] + 1;
        }
        return res;
    }

    static void WriteJmp(byte[] d, int off, uint fromRva, uint toRva)
    {
        d[off] = 0xE9;
        BitConverter.GetBytes((int)(toRva - (fromRva + 5))).CopyTo(d, off + 1);
    }

    static void PlaceCave(Pe pe, Cave c, int off, uint backRva, uint skipRva, uint operandRva)
    {
        var d = pe.D; uint rva = pe.OffToRva((uint)off);
        c.Code.CopyTo(d, off);
        for (int i = 0; i < c.Pos.Length; i++)
        {
            int p = c.Pos[i]; int v;
            switch (c.Kind[i])
            {
                case Fx.Back: v = (int)(backRva - (rva + (uint)p + 4)); break;
                case Fx.Skip: v = (int)(skipRva - (rva + (uint)p + 4)); break;
                default: v = (int)(operandRva - (rva + (uint)c.Anchor)); break;
            }
            BitConverter.GetBytes(v).CopyTo(d, off + p);
        }
    }

    public static PatchInfo Inspect(string exe) => Analyze(new Pe(File.ReadAllBytes(exe))).Info;

    /// <summary>Patcht (bzw. aktualisiert Fassung 1). Gibt den Zustand VOR dem Patchen zurück.</summary>
    public static PatchInfo Apply(string exe)
    {
        var pe = new Pe(File.ReadAllBytes(exe));
        var h = Analyze(pe);
        var before = h.Info;
        if (before.State != PatchState.Original && before.State != PatchState.PatchedOld) return before;

        if (before.State == PatchState.PatchedOld)
        {
            // Fassung 1 → Original herstellen: bevorzugt aus einer Sicherung, sonst die zwei Sprünge zurücksetzen
            Pe basePe = null;
            foreach (var suf in OldBackupSuffixes)
            {
                try
                {
                    var bak = exe + suf;
                    if (!File.Exists(bak)) continue;
                    var cand = new Pe(File.ReadAllBytes(bak));
                    var ch = Analyze(cand);
                    if (ch.Info.State == PatchState.Original && ch.Prof == h.Prof && cand.D.Length == pe.D.Length) { basePe = cand; break; }
                }
                catch { }
            }
            if (basePe == null)
            {
                // ohne Sicherung: alte Höhlen wieder mit dem ursprünglichen Füllwert belegen, dann die Sprünge zurücksetzen
                var pr0 = h.Prof;
                int o1 = JumpTarget(pe, h.H1), o2 = JumpTarget(pe, h.H2), o3 = h.OldKind == 2 ? JumpTarget(pe, h.H3) : -1;
                int l1 = h.OldKind == 2 ? pr0.V2Len1 : pr0.V1Len1, l2 = h.OldKind == 2 ? pr0.C2.Code.Length : pr0.V1Len2;
                if (o1 >= 0) for (int i = 0; i < l1; i++) pe.D[o1 + i] = pr0.V1Fill;
                if (o2 >= 0) for (int i = 0; i < l2; i++) pe.D[o2 + i] = pr0.V1Fill;
                if (o3 >= 0) for (int i = 0; i < pr0.C3.Code.Length; i++) pe.D[o3 + i] = pr0.V1Fill;
                pr0.Orig1.CopyTo(pe.D, h.H1);
                pr0.Orig2.CopyTo(pe.D, h.H2);
                pr0.Orig3.CopyTo(pe.D, h.H3);
                basePe = pe;
            }
            pe = basePe;
            h = Analyze(pe);
            if (h.Info.State != PatchState.Original)
                return new PatchInfo { State = PatchState.Unknown, Version = before.Version, Reason = "could not restore the original before updating" };
        }

        var pr = h.Prof; var d = pe.D;
        var caves = FindCaves(pe, new[] { pr.C1.Code.Length, pr.C2.Code.Length, pr.C3.Code.Length, pr.C4.Code.Length }, out uint newVSize);
        if (caves == null) return new PatchInfo { State = PatchState.Unknown, Version = pr.Name, Reason = "no free space for the patch code" };

        uint fnRva = pe.OffToRva((uint)h.Fn);
        uint h1 = pe.OffToRva((uint)h.H1), h2 = pe.OffToRva((uint)h.H2), h3 = pe.OffToRva((uint)h.H3), h4 = pe.OffToRva((uint)h.H4);
        uint skip = (uint)(fnRva + pr.SkipJa + 2 + (sbyte)d[h.Fn + pr.SkipJa + 1]);
        uint operand = h3 + (uint)pr.ActOperand;
        if (d[h.Fn + pr.SkipJa] != 0x77) return new PatchInfo { State = PatchState.Unknown, Version = pr.Name, Reason = "unexpected code layout" };

        PlaceCave(pe, pr.C1, caves[0], h1 + (uint)pr.Orig1.Length, skip, 0);
        PlaceCave(pe, pr.C2, caves[1], h2 + (uint)pr.Orig2.Length, 0, 0);
        PlaceCave(pe, pr.C3, caves[2], h3 + (uint)pr.Orig3.Length, 0, operand);
        PlaceCave(pe, pr.C4, caves[3], h4 + (uint)pr.Orig4.Length, 0, 0);
        WriteJmp(d, h.H1, h1, pe.OffToRva((uint)caves[0])); for (int i = 5; i < pr.Orig1.Length; i++) d[h.H1 + i] = 0x90;
        WriteJmp(d, h.H2, h2, pe.OffToRva((uint)caves[1])); for (int i = 5; i < pr.Orig2.Length; i++) d[h.H2 + i] = 0x90;
        WriteJmp(d, h.H3, h3, pe.OffToRva((uint)caves[2])); for (int i = 5; i < pr.Orig3.Length; i++) d[h.H3 + i] = 0x90;
        WriteJmp(d, h.H4, h4, pe.OffToRva((uint)caves[3])); for (int i = 5; i < pr.Orig4.Length; i++) d[h.H4 + i] = 0x90;
        if (newVSize != 0) BitConverter.GetBytes(Math.Max(newVSize, pe.Text.VSize)).CopyTo(d, (int)pe.Text.HeaderOff + 8);

        // Gegenprobe vor dem Schreiben: Ergebnis muss als „gepatcht“ erkannt werden
        if (Analyze(new Pe(d)).Info.State != PatchState.Patched)
            return new PatchInfo { State = PatchState.Unknown, Version = pr.Name, Reason = "self-check after patching failed" };

        var fi = new FileInfo(exe);
        if (fi.IsReadOnly) fi.IsReadOnly = false;   // CD-Installation: schreibgeschützt
        var backup = exe + BackupSuffix;
        if (before.State == PatchState.Original && !File.Exists(backup)) File.Copy(exe, backup);
        File.WriteAllBytes(exe, d);
        return before;
    }

    // ---------- Suche nach Installationen ----------
    static readonly string[] KnownDirs =
    {
        @"C:\Program Files (x86)\Steam\steamapps\common\Spellforce Platinum Edition",
        @"C:\Program Files (x86)\GOG Galaxy\Games\SpellForce - Platinum Edition",
        @"C:\GOG Games\SpellForce - Platinum Edition",
        @"C:\Program Files (x86)\JoWooD\SpellForce",
        @"C:\Program Files\JoWooD\SpellForce",
    };

    public static List<string> FindInstalls()
    {
        var dirs = new List<string> { AppDomain.CurrentDomain.BaseDirectory };
        dirs.AddRange(KnownDirs);
        try
        {
            foreach (var dr in DriveInfo.GetDrives())
            {
                if (dr.DriveType != DriveType.Fixed) continue;
                foreach (var sub in new[] { @"SteamLibrary\steamapps\common\Spellforce Platinum Edition",
                                            @"Steam\steamapps\common\Spellforce Platinum Edition",
                                            @"GOG Games\SpellForce - Platinum Edition" })
                    dirs.Add(Path.Combine(dr.RootDirectory.FullName, sub));
            }
        }
        catch { }
        var res = new List<string>();
        foreach (var dir in dirs)
        {
            try
            {
                var p = Path.GetFullPath(Path.Combine(dir, "SpellForce.exe"));
                if (File.Exists(p) && !res.Contains(p, StringComparer.OrdinalIgnoreCase)) res.Add(p);
            }
            catch { }
        }
        return res;
    }
}
