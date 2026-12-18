// Static 1.004 evidence: 0x46830c shield percentage; 0x468384 effective
// capacity; 0x470218 / 0x40fb2c stock capacitor transfer; 0x46e784 action.
// Read-only observations. Activation is a normal script postAction, never a write.
using System;
using System.Collections.Generic;

internal sealed class ShieldCapacitorSample
{
    public uint Id;
    public int Slot;
    public float Charge;
    public bool Ready;
}

internal static class ShieldCapacitor
{
    sealed class SampleReader
    {
        readonly Reader reader;
        readonly Dictionary<uint, byte[]> records = new Dictionary<uint, byte[]>();
        internal SampleReader(Reader value) { reader = value; }
        internal byte[] Bytes(uint address, int count)
        {
            byte[] value = reader.Bytes(address, count); records.Add(address, value); return value;
        }
        internal void Verify()
        {
            foreach (KeyValuePair<uint, byte[]> record in records)
            {
                byte[] after = reader.Bytes(record.Key, record.Value.Length);
                for (int i = 0; i < after.Length; i++)
                    if (record.Value[i] != after[i]) throw new ReadFailure("capacitor_sample_changed");
            }
        }
    }
    static uint U(byte[] b, int at) { return BitConverter.ToUInt32(b, at); }
    static float F(byte[] b, int at)
    {
        float value = BitConverter.ToSingle(b, at);
        if (Single.IsNaN(value) || Single.IsInfinity(value) || value < 0 || value > 10000000)
            throw new ReadFailure("capacitor_value_invalid");
        return value;
    }
    static uint Pointer(byte[] b, int at)
    {
        uint p = U(b, at);
        if (!Reader.Pointer(p)) throw new ReadFailure("capacitor_pointer_invalid");
        return p;
    }
    static float Component(SampleReader read, uint pointer, out bool working)
    {
        byte[] part = read.Bytes(Reader.Add(pointer, 0x18), 9);
        float maximum = F(part, 0), current = F(part, 4);
        if (maximum <= 0 || current > maximum || part[8] > 1)
            throw new ReadFailure("capacitor_component_invalid");
        working = current > 0 && part[8] == 0;
        return current;
    }
    internal static ShieldCapacitorSample Read(Reader reader, uint vehicle, uint id, int slot)
    {
        if (!Reader.Pointer(vehicle) || id == 0 || slot < 1 || slot > 3)
            throw new ReadFailure("capacitor_identity_invalid");
        SampleReader read = new SampleReader(reader);
        if (U(read.Bytes(Reader.Add(vehicle, 0x3c), 4), 0) != id)
            throw new ReadFailure("capacitor_identity_mismatch");
        byte[] definition = read.Bytes(Reader.Add(vehicle, 0xa04), 4);
        byte[] capacitor = read.Bytes(Reader.Add(vehicle, 0xac0), 16);
        ShieldCapacitorSample sample = new ShieldCapacitorSample { Id = id, Slot = slot };
        if (U(definition, 0) != 0 && U(capacitor, 4) != 0)
        {
            uint shieldDefinition = Pointer(definition, 0); Pointer(capacitor, 4);
            float nominal = F(read.Bytes(Reader.Add(shieldDefinition, 0xbc), 4), 0);
            if (nominal <= 0) throw new ReadFailure("capacitor_capacity_invalid");
            float charge = F(read.Bytes(Reader.Add(vehicle, 0xa24), 4), 0);
            byte enabled = read.Bytes(Reader.Add(vehicle, 0xa34), 1)[0];
            if (enabled > 1) throw new ReadFailure("capacitor_enabled_invalid");
            byte[] shieldPart = read.Bytes(Reader.Add(vehicle, 0xa58), 8);
            bool shieldWorking, capacitorWorking;
            float structure = Component(read, Pointer(shieldPart, 0), out shieldWorking);
            Component(read, Pointer(capacitor, 8), out capacitorWorking);
            double effective = structure * (double)F(shieldPart, 4) * nominal;
            float stored = F(capacitor, 0);
            sample.Charge = Math.Min(1, charge / nominal);
            sample.Ready = enabled == 1 && shieldWorking && capacitorWorking && stored > 0 && effective > charge;
        }
        read.Verify();
        return sample;
    }
    static SparseMemory Fixture()
    {
        SparseMemory m = new SparseMemory(); m.U(0x5003c, 101);
        m.U(0x50a04, 0x60000); m.F(0x600bc, 1000);
        m.F(0x50a24, 50); m.Zero(0x50a34, 1); m.U(0x50a34, 1);
        m.U(0x50a58, 0x70000); m.F(0x50a5c, .01f);
        m.F(0x50ac0, 1000); m.U(0x50ac4, 0x61000); m.U(0x50ac8, 0x71000); m.F(0x50acc, .01f);
        foreach (uint p in new uint[] { 0x70000, 0x71000 })
        { m.Zero(p + 0x18, 9); m.F(p + 0x18, 100); m.F(p + 0x1c, 100); }
        return m;
    }
    static ShieldCapacitorSample Sample(SparseMemory m) { return Read(new Reader(m), 0x50000, 101, 1); }
    static void Check(bool ok, string label) { if (!ok) throw new Exception("capacitor fixture: " + label); }
    internal static void RunTests()
    {
        ShieldCapacitorSample sample = Sample(Fixture());
        Check(Math.Abs(sample.Charge - .05f) < .000001 && sample.Ready, "actual shield charge");
        Action<SparseMemory>[] unavailable = {
            delegate(SparseMemory m) { m.U(0x50a04, 0); },
            delegate(SparseMemory m) { m.U(0x50ac4, 0); },
            delegate(SparseMemory m) { m.U(0x50a34, 0); },
            delegate(SparseMemory m) { m.F(0x50ac0, 0); },
            delegate(SparseMemory m) { m.U(0x71020, 1); },
            delegate(SparseMemory m) { m.U(0x70020, 1); },
            delegate(SparseMemory m) { m.F(0x50a24, 1000); },
            delegate(SparseMemory m) { m.F(0x7001c, 1); }
        };
        foreach (Action<SparseMemory> change in unavailable)
        { SparseMemory m = Fixture(); change(m); Check(!Sample(m).Ready, "unavailable equipment not used"); }
        Action<SparseMemory>[] invalid = {
            delegate(SparseMemory m) { m.U(0x5003c, 102); },
            delegate(SparseMemory m) { m.U(0x50a04, 3); },
            delegate(SparseMemory m) { m.U(0x50ac8, 3); },
            delegate(SparseMemory m) { m.F(0x50a24, Single.NaN); },
            delegate(SparseMemory m) { m.F(0x50a24, -1); },
            delegate(SparseMemory m) { m.F(0x600bc, 0); },
            delegate(SparseMemory m) { m.F(0x50ac0, Single.PositiveInfinity); },
            delegate(SparseMemory m) { m.F(0x7101c, 101); },
            delegate(SparseMemory m) { m.U(0x50a34, 2); },
            delegate(SparseMemory m) { m.U(0x50a58, 0x72000); },
            delegate(SparseMemory m) { int n=0; m.BeforeRead=delegate(uint a) { if(a==0x50a24 && ++n==2) m.F(a,60); }; },
            delegate(SparseMemory m) { int n=0; m.BeforeRead=delegate(uint a) { if(a==0x5003c && ++n==2) m.U(a,102); }; },
            delegate(SparseMemory m) { int n=0; m.BeforeRead=delegate(uint a) { if(a==0x50ac0 && ++n==2) m.U(a+8,0x70000); }; }
        };
        foreach (Action<SparseMemory> change in invalid)
        {
            SparseMemory m = Fixture(); change(m); bool rejected=false;
            try { Sample(m); } catch (ReadFailure) { rejected=true; }
            Check(rejected, "invalid, changing or missing data rejected");
        }
        Console.WriteLine("PASS 22 shield capacitor fixtures; synthetic memory only.");
    }
}
