// Read-only 1.004 damage layout, recovered from dumpDamage (0x4662f8).
// The inline damage system at vehicle+0x234 owns a pointer vector at +0x28.
// Component +0 is the stock body-part ID; +0x18/+0x1c are max/current structure.
// IDs 0..50 are external body parts in the name table at 0x6e8aac. Equipment,
// shield charge, armor pools, collision placeholders and weapons are excluded.
using System;
using System.Collections.Generic;

internal sealed class SurvivalHealthSample
{
    public uint Id;
    public int Slot, Parts;
    public float Structure, Core;
}

internal static class SurvivalHealth
{
    static bool Equal(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }
    internal static SurvivalHealthSample Read(Reader reader, uint vehicle, uint id, int slot)
    {
        uint address = Reader.Add(vehicle, 0x25c);
        byte[] header = reader.Bytes(address, 16);
        int count = BitConverter.ToInt32(header, 0), capacity = BitConverter.ToInt32(header, 4);
        uint data = BitConverter.ToUInt32(header, 12);
        if (count < 1 || count > 128 || capacity < count || capacity > 4096 || !Reader.Pointer(data))
            throw new ReadFailure("survival_damage_vector_invalid");
        byte[] pointers = reader.Bytes(data, count * 4);
        List<uint> addresses = new List<uint>(); List<byte[]> records = new List<byte[]>();
        HashSet<uint> unique = new HashSet<uint>(); HashSet<int> parts = new HashSet<int>();
        double maximum = 0, current = 0, core = 1; bool hasCore = false;
        for (int i = 0; i < count; i++)
        {
            uint pointer = BitConverter.ToUInt32(pointers, i * 4);
            if (!Reader.Pointer(pointer) || !unique.Add(pointer)) throw new ReadFailure("survival_component_pointer_invalid");
            byte[] record = reader.Bytes(pointer, 0x24);
            addresses.Add(pointer); records.Add(record);
            int part = BitConverter.ToInt32(record, 0);
            if (part < 0 || part > 50) continue;
            if (!parts.Add(part)) throw new ReadFailure("survival_duplicate_body_part");
            float max = BitConverter.ToSingle(record, 0x18), hp = BitConverter.ToSingle(record, 0x1c);
            if (Single.IsNaN(max) || Single.IsInfinity(max) || max <= 0 || max > 10000000 ||
                Single.IsNaN(hp) || Single.IsInfinity(hp) || hp < 0 || hp > max + Math.Max(.001, max * .00001))
                throw new ReadFailure("survival_structure_invalid");
            maximum += max; current += Math.Min(hp, max);
            // Herc head/pelvis, tank head/body, flyer head/body.
            if (part == 0 || part == 1 || part == 13 || part == 14 || part == 36 || part == 37)
            { hasCore = true; core = Math.Min(core, hp / max); }
        }
        if (!hasCore || maximum <= 0) throw new ReadFailure("survival_core_missing");
        // Reject concurrent vector, component identity or health changes. A
        // rejected health reading does not discard valid sensor observations.
        for (int i = 0; i < addresses.Count; i++)
            if (!Equal(records[i], reader.Bytes(addresses[i], 0x24))) throw new ReadFailure("survival_component_changed");
        if (!Equal(pointers, reader.Bytes(data, count * 4)) || !Equal(header, reader.Bytes(address, 16)))
            throw new ReadFailure("survival_damage_vector_changed");
        return new SurvivalHealthSample { Id = id, Slot = slot, Parts = parts.Count,
            Structure = (float)(current / maximum), Core = (float)Math.Min(core, 1) };
    }

    static SparseMemory Fixture()
    {
        SparseMemory m = new SparseMemory(); m.Zero(0x5025c, 16);
        m.U(0x5025c, 3); m.U(0x50260, 3); m.U(0x50268, 0x60000);
        for (uint i = 0; i < 3; i++)
        {
            uint p = 0x70000 + i * 0x100; m.U(0x60000 + i * 4, p); m.Zero(p, 0x24);
            m.U(p, i == 2 ? 100u : i); m.F(p + 0x18, 100); m.F(p + 0x1c, i == 0 ? 20 : 100);
        }
        return m;
    }
    static SurvivalHealthSample Sample(SparseMemory m) { return Read(new Reader(m), 0x50000, 101, 1); }
    static void Check(bool ok, string label) { if (!ok) throw new Exception("survival fixture: " + label); }
    internal static void RunTests()
    {
        SurvivalHealthSample value = Sample(Fixture());
        Check(Math.Abs(value.Structure - .6) < .00001 && Math.Abs(value.Core - .2) < .00001 && value.Parts == 2, "weighted structure and weakest core");
        SparseMemory equipment = Fixture(); equipment.F(0x7021c, 0);
        Check(Sample(equipment).Structure == value.Structure, "equipment damage excluded");
        SparseMemory tank = Fixture(); tank.U(0x70000, 14); tank.U(0x70100, 15);
        Check(Math.Abs(Sample(tank).Core - .2) < .00001, "tank body identified");
        Action<SparseMemory>[] corruptions = {
            delegate(SparseMemory m) { m.U(0x5025c, 129); },
            delegate(SparseMemory m) { m.U(0x50260, 1); },
            delegate(SparseMemory m) { m.U(0x60000, 3); },
            delegate(SparseMemory m) { m.U(0x60004, 0x70000); },
            delegate(SparseMemory m) { m.U(0x70100, 0); },
            delegate(SparseMemory m) { m.F(0x70018, Single.NaN); },
            delegate(SparseMemory m) { m.F(0x7001c, Single.PositiveInfinity); },
            delegate(SparseMemory m) { m.F(0x7001c, -1); },
            delegate(SparseMemory m) { m.F(0x7001c, 101); },
            delegate(SparseMemory m) { m.U(0x70000, 2); m.U(0x70100, 3); },
            delegate(SparseMemory m) { int n = 0; m.BeforeRead = delegate(uint a) { if (a == 0x70000 && ++n == 2) m.F(0x7001c, 21); }; },
            delegate(SparseMemory m) { int n = 0; m.BeforeRead = delegate(uint a) { if (a == 0x60000 && ++n == 2) m.U(0x60000, 0x70100); }; },
            delegate(SparseMemory m) { int n = 0; m.BeforeRead = delegate(uint a) { if (a == 0x5025c && ++n == 2) m.U(0x5025c, 2); }; },
            delegate(SparseMemory m) { m.U(0x60000, 0x80000); }
        };
        foreach (Action<SparseMemory> corrupt in corruptions)
        {
            SparseMemory m = Fixture(); corrupt(m); bool rejected = false;
            try { Sample(m); } catch (ReadFailure) { rejected = true; }
            Check(rejected, "invalid/torn/unreadable sample rejected");
        }
        Console.WriteLine("PASS 17 survival health fixtures; synthetic memory only.");
    }
}
