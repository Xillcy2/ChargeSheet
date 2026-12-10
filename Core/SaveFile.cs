using System.Text;

namespace ChargeSheet.Core;

/// <summary>
/// The sheets as bytes: the save's sidecar entry (<c>meitou-mods/ChargeSheet.dat</c>, entry <c>sheets</c>) and the state hash use the same bytes,
/// so what is hashed is exactly what is saved. Format 1; any other format, or bytes that do not read, start the mod fresh (no migration).
/// </summary>
internal static class SaveFile
{
    internal const int Format = 1;
    const uint Magic = 0x53484353;   // "SCHS"

    internal sealed record State(int NextNumber, List<Sheet> Sheets);

    internal static byte[] Write(int nextNumber, IEnumerable<Sheet> sheets)
    {
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(Magic);
            w.Write(Format);
            w.Write(nextNumber);
            var list = sheets.ToList();
            w.Write(list.Count);
            foreach (var s in list) WriteSheet(w, s);
        }

        return stream.ToArray();
    }

    /// <summary>The state, or null with the reason (another format, damaged bytes).</summary>
    internal static (State? State, string? Problem) Read(byte[] bytes)
    {
        try
        {
            using var r = new BinaryReader(new MemoryStream(bytes), Encoding.UTF8);
            if (r.ReadUInt32() != Magic) return (null, "not Charge Sheet data");
            int format = r.ReadInt32();
            if (format != Format) return (null, $"format {format}, this build reads {Format}");
            int next = r.ReadInt32();
            int count = Count(r);
            var sheets = new List<Sheet>(count);
            for (int i = 0; i < count; i++) sheets.Add(ReadSheet(r));
            if (r.BaseStream.Position != r.BaseStream.Length) return (null, "bytes left over");
            // A damaged or hand-edited file must not break the game: two sheets with one number or one character start fresh.
            if (sheets.Select(x => x.Number).Distinct().Count() != sheets.Count || sheets.Select(x => x.Lasting).Distinct().Count() != sheets.Count)
                return (null, "two sheets share a number or a character");
            if (sheets.Any(x => x.Number <= 0)) return (null, "a sheet number below 1");
            return (new State(Math.Max(next, sheets.Count == 0 ? 1 : sheets.Max(x => x.Number) + 1), sheets), null);
        }
        catch (Exception e) when (e is EndOfStreamException or IOException or ArgumentException or FormatException or OverflowException
                                      or InvalidDataException)
        {
            return (null, $"damaged ({e.GetType().Name})");
        }
    }

    static int Count(BinaryReader r)
    {
        int n = r.ReadInt32();
        if (n < 0 || n > 1_000_000) throw new InvalidDataException("count");
        return n;
    }

    static void WriteSheet(BinaryWriter w, Sheet s)
    {
        w.Write(s.Lasting);
        w.Write(s.Number);
        w.Write(s.Copy);
        w.Write(s.Record);
        w.Write(s.Name);
        w.Write(s.Platoon);
        w.Write(s.Dead);
        w.Write(s.SlaveState);
        w.Write(s.SlaveOwner);
        w.Write(s.Totals.Count);
        foreach (var (faction, total) in s.Totals)
        {
            w.Write(faction);
            w.Write(total);
        }

        w.Write(s.Entries.Count);
        foreach (var e in s.Entries) WriteEntry(w, e);
    }

    static Sheet ReadSheet(BinaryReader r)
    {
        var s = new Sheet
        {
            Lasting = r.ReadUInt64(), Number = r.ReadInt32(), Copy = r.ReadInt32(), Record = r.ReadString(), Name = r.ReadString(),
            Platoon = r.ReadInt32(), Dead = r.ReadBoolean(), SlaveState = r.ReadByte(), SlaveOwner = r.ReadString(),
        };
        int totals = Count(r);
        for (int i = 0; i < totals; i++) s.Totals[r.ReadString()] = r.ReadInt64();
        int entries = Count(r);
        for (int i = 0; i < entries; i++) s.Entries.Add(ReadEntry(r));
        return s;
    }

    internal static void WriteEntry(BinaryWriter w, Entry e)
    {
        w.Write(e.Tick);
        w.Write(e.Hours);
        w.Write((ushort)e.Kind);
        w.Write(e.Code);
        w.Write(e.Number);
        w.Write(e.Town);
        w.Write(e.Faction);
        w.Write(e.Faction2);
        w.Write(e.Crime);
        w.Write(e.Item);
        w.Write(e.Count);
        w.Write(e.Amount);
        w.Write(e.Total);
        w.Write(e.Duration);
        w.Write(e.Bail);
        WritePerson(w, e.Other);
        WritePerson(w, e.Victim);
        w.Write(e.Building);
        w.Write(e.Line);
        w.Write(e.Root);
        w.Write((uint)e.Flags);
        w.Write(e.Clauses.Count);
        foreach (var c in e.Clauses)
        {
            w.Write((ushort)c.Kind);
            w.Write(c.Code);
            w.Write(c.Compare);
            w.Write(c.Value);
            w.Write(c.Ids.Length);
            foreach (string id in c.Ids) w.Write(id);
            WritePerson(w, c.Matched);
        }

        w.Write(e.Also.Count);
        foreach (var p in e.Also) WritePerson(w, p);
        w.Write(e.Note);
        w.Write(e.Quote);
        WritePerson(w, e.Speaker);
        WritePerson(w, e.Listener);
        WritePerson(w, e.Third);
    }

    internal static Entry ReadEntry(BinaryReader r)
    {
        var e = new Entry
        {
            Tick = r.ReadInt64(), Hours = r.ReadDouble(), Kind = (EntryKind)r.ReadUInt16(), Code = r.ReadInt32(), Number = r.ReadInt32(),
            Town = r.ReadString(), Faction = r.ReadString(), Faction2 = r.ReadString(), Crime = r.ReadString(), Item = r.ReadString(),
            Count = r.ReadInt64(), Amount = r.ReadInt64(), Total = r.ReadInt64(), Duration = r.ReadDouble(), Bail = r.ReadInt64(),
            Other = ReadPerson(r), Victim = ReadPerson(r), Building = r.ReadString(), Line = r.ReadString(), Root = r.ReadString(),
            Flags = (EntryFlags)r.ReadUInt32(),
        };
        int clauses = Count(r);
        for (int i = 0; i < clauses; i++)
        {
            var kind = (ClauseKind)r.ReadUInt16();
            int code = r.ReadInt32(), compare = r.ReadInt32(), value = r.ReadInt32();
            var ids = new string[Count(r)];
            for (int k = 0; k < ids.Length; k++) ids[k] = r.ReadString();
            e.Clauses.Add(new Clause(kind, code, compare, value, ids, ReadPerson(r)));
        }

        int also = Count(r);
        for (int i = 0; i < also; i++) e.Also.Add(ReadPerson(r));
        e.Note = r.ReadString();
        e.Quote = r.ReadString();
        e.Speaker = ReadPerson(r);
        e.Listener = ReadPerson(r);
        e.Third = ReadPerson(r);
        return e;
    }

    static void WritePerson(BinaryWriter w, Person p)
    {
        w.Write(p.Lasting);
        w.Write(p.Record);
        w.Write(p.Name);
    }

    static Person ReadPerson(BinaryReader r) => new(r.ReadUInt64(), r.ReadString(), r.ReadString());
}
