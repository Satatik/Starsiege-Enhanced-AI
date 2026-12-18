// Read-only diagnostic. --self-test uses synthetic memory only; --watch is user-operated.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

internal sealed class ReadFailure : Exception
{
    public readonly uint? Address;
    public ReadFailure(string text) : base(text) { }
    public ReadFailure(string text, uint address) : base(text) { Address = address; }
}
internal interface IMemory { bool Read(uint address, byte[] buffer); }

internal sealed class NativeMemory : IMemory, IDisposable
{
    // No write, VM operation, create-thread, suspend, debugger or injection permissions.
    const uint Rights = 0x0010 | 0x1000; // PROCESS_VM_READ | PROCESS_QUERY_LIMITED_INFORMATION
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadProcessMemory(IntPtr process, IntPtr address, byte[] buffer, UIntPtr count, out UIntPtr read);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    IntPtr handle;
    public NativeMemory(int pid) { handle = OpenProcess(Rights, false, pid); if (handle == IntPtr.Zero) throw new ReadFailure("open_process_read_query_failed"); }
    public bool Read(uint address, byte[] buffer)
    {
        UIntPtr count;
        return handle != IntPtr.Zero && ReadProcessMemory(handle, new IntPtr(unchecked((int)address)), buffer, new UIntPtr((uint)buffer.Length), out count) && count.ToUInt64() == (ulong)buffer.Length;
    }
    public void Dispose() { if (handle != IntPtr.Zero) { CloseHandle(handle); handle = IntPtr.Zero; } }
}

internal sealed class SparseMemory : IMemory
{
    readonly Dictionary<uint, byte> bytes = new Dictionary<uint, byte>();
    public Action<uint> BeforeRead;
    public bool Read(uint address, byte[] buffer)
    {
        if (BeforeRead != null) BeforeRead(address);
        for (int i = 0; i < buffer.Length; i++) if (!bytes.TryGetValue(address + (uint)i, out buffer[i])) return false;
        return true;
    }
    public void Put(uint address, byte[] data) { for (int i = 0; i < data.Length; i++) bytes[address + (uint)i] = data[i]; }
    public void U(uint address, uint value) { Put(address, BitConverter.GetBytes(value)); }
    public void F(uint address, float value) { Put(address, BitConverter.GetBytes(value)); }
    public void B(uint address, byte value) { bytes[address] = value; }
    public void Zero(uint address, int count) { Put(address, new byte[count]); }
}

internal sealed class Reader
{
    readonly IMemory memory;
    public Reader(IMemory source) { memory = source; }
    public static bool Pointer(uint value) { return value >= 0x10000 && value <= 0x7ffefffc && (value & 3) == 0; }
    public static uint Add(uint address, uint offset)
    {
        ulong sum = (ulong)address + offset;
        if (!Pointer(address) || sum > 0x7ffeffff) throw new ReadFailure("invalid_address");
        return (uint)sum;
    }
    public byte[] Bytes(uint address, int count)
    {
        if (count <= 0 || count > 4096 || address < 0x10000 || (ulong)address + (uint)count > 0x7fff0000) throw new ReadFailure("invalid_read_bounds");
        byte[] result = new byte[count];
        if (!memory.Read(address, result)) throw new ReadFailure("unreadable_memory");
        return result;
    }
    public uint U(uint address) { return BitConverter.ToUInt32(Bytes(address, 4), 0); }
    public int I(uint address) { return BitConverter.ToInt32(Bytes(address, 4), 0); }
    public byte B(uint address) { return Bytes(address, 1)[0]; }
    public float F(uint address)
    {
        float result = BitConverter.ToSingle(Bytes(address, 4), 0);
        if (Single.IsNaN(result) || Single.IsInfinity(result) || Math.Abs(result) > 100000000) throw new ReadFailure("invalid_float", address);
        return result;
    }
    public uint P(uint address) { uint value = U(address); if (!Pointer(value)) throw new ReadFailure("invalid_pointer"); return value; }
    public float[] Vector(uint address) { return new float[] { F(address), F(Add(address, 4)), F(Add(address, 8)) }; }
    public Dictionary<string, object> Matrix(uint address)
    {
        uint[] raw = new uint[13]; byte[] bytes = Bytes(address, 52); object[] values = new object[12]; bool valid = true;
        for (int i = 0; i < 13; i++) raw[i] = BitConverter.ToUInt32(bytes, i * 4);
        for (int i = 0; i < 12; i++)
        {
            float value = BitConverter.ToSingle(bytes, (i + 1) * 4);
            if (Single.IsNaN(value) || Single.IsInfinity(value) || Math.Abs(value) > 100000000) { values[i] = null; valid = false; }
            else values[i] = value;
        }
        return Program.Row("flags_raw", raw[0], "raw_dwords", raw, "rotation_then_position_raw", values, "valid", valid);
    }
    public uint Manager()
    {
        uint game = P(0x714afc); uint context = P(Add(game, 0x7c)); return Add(context, 4);
    }
    public uint Resolve(uint manager, uint id)
    {
        if (!Pointer(manager) || id == 0 || id > 0x7fffffff) throw new ReadFailure("invalid_identity");
        uint current = U(Add(manager, 0xb0 + 4 * (id & 0xfff)));
        HashSet<uint> seen = new HashSet<uint>();
        for (int i = 0; i < 128 && current != 0; i++)
        {
            if (!Pointer(current) || !seen.Add(current)) throw new ReadFailure("invalid_or_cyclic_id_chain");
            if (U(Add(current, 0x44)) != manager) throw new ReadFailure("id_chain_manager_mismatch");
            if (U(Add(current, 0x3c)) == id) return current;
            current = U(Add(current, 0xc));
        }
        throw new ReadFailure(current == 0 ? "object_not_found" : "id_chain_limit");
    }
    public void Identity(uint address, uint manager, uint id)
    {
        if (!Pointer(address) || U(Add(address, 0x3c)) != id || U(Add(address, 0x44)) != manager || Resolve(manager, id) != address) throw new ReadFailure("object_identity_changed");
    }
}

internal sealed class Slot
{
    public uint Id;
    public double Seen = -100;
    public float[] ScriptPosition;
    public uint CalibratedPointer;
    public uint CalibratedManager;
    public bool Dead;
    public bool Fresh(double now) { return Id > 0 && !Dead && ScriptPosition != null && now >= Seen && now - Seen <= 5; }
}

internal static class HumanCampaign
{
    internal static readonly string[] Missions = new string[] {
        "HA0", "HA1", "HA2", "HA3", "HA4", "HA5", "HA6", "HB1", "HB3", "HB4",
        "HC1", "HC2", "HC3", "HD1", "HD2", "HE1", "HE2", "HE3" };
    internal static bool Supported(string mission) { return Array.IndexOf(Missions, mission) >= 0; }
    internal static string Source(string line)
    {
        foreach (string mission in Missions) if (line.Contains("[SEAI" + mission + "]")) return mission;
        return null;
    }
    internal static string Controller(string mission)
    {
        if (!Supported(mission)) throw new ReadFailure("unsupported_human_mission");
        return mission == "HA3" ? "SEAI" : mission == "HA4" ? "SEAI4" : "SEAIHuman";
    }
}

internal sealed class Session
{
    public string Mission, Generation;
    public uint Player;
    public readonly Slot[] Slots = new Slot[] { new Slot(), new Slot(), new Slot(), new Slot() };
    public bool Active;
    public readonly HashSet<uint> Destroyed = new HashSet<uint>();
    static readonly Regex Tokens = new Regex(@"(?:^|\s)([A-Za-z_][A-Za-z_0-9]*)=([^\s]*)", RegexOptions.Compiled);
    static uint Id(Dictionary<string, string> fields, string name) { uint result; return fields.ContainsKey(name) && UInt32.TryParse(fields[name], out result) && result <= 0x7fffffff ? result : 0; }
    public void Clear() { Active = false; Mission = null; Generation = null; Player = 0; Destroyed.Clear(); for (int i = 1; i <= 3; i++) Slots[i] = new Slot(); }
    public bool Parse(string source, string text, double now)
    {
        if (!HumanCampaign.Supported(source) || !text.Contains("[SEAI" + source + "]")) return false;
        Dictionary<string, string> fields = new Dictionary<string, string>();
        foreach (Match match in Tokens.Matches(text)) fields[match.Groups[1].Value] = match.Groups[2].Value;
        string action, generation;
        if (!fields.TryGetValue("event", out action) || !fields.TryGetValue("generation", out generation)) return false;
        if (action == "begin")
        {
            Clear();
            string mission; if (!fields.TryGetValue("mission", out mission) || !String.Equals(mission, source, StringComparison.OrdinalIgnoreCase)) return false;
            Player = Id(fields, "player"); if (Player == 0) return false;
            HashSet<uint> members = new HashSet<uint>(); members.Add(Player);
            for (int i = 1; i <= 3; i++) { Slots[i].Id = Id(fields, "squad" + i); if (Slots[i].Id != 0 && !members.Add(Slots[i].Id)) { Clear(); return false; } }
            Mission = source; Generation = generation; Active = true; return true;
        }
        if (!Active || Mission != source || Generation != generation) return false;
        if (action == "stop" || action == "end" || action == "sampling_complete") { Clear(); return true; }
        if (action == "destroyed")
        {
            uint victim = Id(fields, "subject");
            if (victim > 0) Destroyed.Add(victim);
            if (victim == Player) Clear();
            else for (int i = 1; i <= 3; i++) if (Slots[i].Id == victim) { Slots[i].Dead = true; Slots[i].CalibratedPointer = 0; Slots[i].CalibratedManager = 0; Slots[i].Seen = -100; }
            return true;
        }
        if (action != "mate") return false;
        uint index = Id(fields, "slot"); if (index < 1 || index > 3) return false;
        Slot slot = Slots[index]; if (slot.Dead || Id(fields, "id") != slot.Id || slot.Id == 0 || slot.Id == Player) return false;
        float[] position = new float[3]; string[] names = { "x", "y", "z" };
        for (int i = 0; i < 3; i++) { string value; if (!fields.TryGetValue(names[i], out value) || !Single.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out position[i]) || Single.IsNaN(position[i]) || Single.IsInfinity(position[i]) || Math.Abs(position[i]) > 10000000) return false; }
        slot.Seen = now; slot.ScriptPosition = position; return true;
    }
}

internal sealed class Tail : IDisposable
{
    readonly string path;
    long offset;
    string pending = "";
    public Tail(string filename)
    {
        path = filename;
        // Do not keep a reader handle open: legacy exclusive writers would fail.
        if (File.Exists(path)) offset = new FileInfo(path).Length;
    }
    public void Poll(Action<string> consume, Action reset)
    {
        if (!File.Exists(path)) return;
        // Metadata check avoids opening unchanged logs at every sample interval.
        long length = new FileInfo(path).Length;
        if (length == offset) return;
        if (length < offset || length - offset > 262144) { pending = ""; offset = length; reset(); return; }
        byte[] buffer; int read;
        using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            length = stream.Length;
            if (length < offset || length - offset > 262144) { pending = ""; offset = length; reset(); return; }
            buffer = new byte[(int)(length - offset)]; stream.Position = offset;
            read = stream.Read(buffer, 0, buffer.Length);
        }
        // Release the handle before processing records or reading native state.
        offset += read;
        pending += Encoding.ASCII.GetString(buffer, 0, read);
        int end;
        while ((end = pending.IndexOf('\n')) >= 0) { string line = pending.Substring(0, end).TrimEnd('\r'); pending = pending.Substring(end + 1); consume(line); }
        if (pending.Length > 8192) { pending = ""; reset(); }
    }
    public void Dispose() { }
}

internal sealed class Sampler
{
    readonly Reader reader;
    // Source catalog values: weapon ID -> lock time, projectile range, min range.
    static readonly Dictionary<uint, float[]> Expected = new Dictionary<uint, float[]> {
        {124,new float[]{4,800,50}}, {125,new float[]{4,800,50}},
        {126,new float[]{3,1000,20}}, {127,new float[]{3,1000,20}},
        {128,new float[]{3.5f,800,35}}, {129,new float[]{5,1200,25}},
        {130,new float[]{3,750,40}}, {147,new float[]{4,3000,25}}
    };
    public Sampler(IMemory memory) { reader = new Reader(memory); }
    public Dictionary<string, object> Sample(Session session, int index, double now)
    {
        if (!session.Active || index < 1 || index > 3 || !session.Slots[index].Fresh(now)) throw new ReadFailure("stale_or_missing_heartbeat");
        Slot slot = session.Slots[index]; uint manager = reader.Manager();
        uint player = reader.Resolve(manager, session.Player); reader.Identity(player, manager, session.Player);
        uint vehicle = reader.Resolve(manager, slot.Id); reader.Identity(vehicle, manager, slot.Id);
        if ((reader.U(Reader.Add(vehicle, 0x48)) & 0x200) == 0) throw new ReadFailure("squad_object_not_vehicle");
        if (slot.CalibratedPointer != vehicle || slot.CalibratedManager != manager) { slot.CalibratedPointer = 0; slot.CalibratedManager = 0; }
        float[] position = reader.Vector(Reader.Add(vehicle, 0xbc));
        double difference = 0; for (int i = 0; i < 3; i++) difference += Math.Pow(position[i] - slot.ScriptPosition[i], 2); difference = Math.Sqrt(difference);
        if (slot.CalibratedPointer == 0 && difference > 10) throw new ReadFailure("initial_position_calibration_mismatch");
        uint target = reader.U(Reader.Add(vehicle, 0x604)); uint targetId = 0; object targetInfo = null;
        if (target != 0)
        {
            if (!Reader.Pointer(target)) throw new ReadFailure("invalid_target_pointer");
            targetId = reader.U(Reader.Add(target, 0x3c)); reader.Identity(target, manager, targetId);
            bool targetVehicle = (reader.U(Reader.Add(target, 0x48)) & 0x200) != 0;
            targetInfo = Program.Row("pointer", target, "id", targetId, "position", reader.Vector(Reader.Add(target, 0xbc)), "is_vehicle_flag", targetVehicle,
                "velocity_raw", targetVehicle ? reader.Vector(Reader.Add(target, 0x194)) : null);
        }
        // Native 0x47e23f/0x47e36d load a POINTER from vehicle+0x318.
        // Native 0x47e283 loads a separate AI-table POINTER from vehicle+0x82c.
        uint array = reader.P(Reader.Add(vehicle, 0x318)); int count = reader.I(Reader.Add(array, 0x60));
        if (count < 0 || count > 12) throw new ReadFailure("invalid_mounted_slot_count");
        uint data = count > 0 ? reader.P(Reader.Add(array, 0x6c)) : 0;
        uint aiTable = reader.U(Reader.Add(vehicle, 0x82c));
        List<object> weapons = new List<object>(); List<uint[]> identities = new List<uint[]>();
        for (int weaponIndex = 0; weaponIndex < count; weaponIndex++)
        {
            uint mount = Reader.Add(data, (uint)(weaponIndex * 0x138)); uint weapon = reader.U(Reader.Add(mount, 0xc8));
            if (weapon == 0) continue;
            if (!Reader.Pointer(weapon)) throw new ReadFailure("invalid_weapon_pointer");
            uint id = reader.U(Reader.Add(weapon, 0x4c));
            identities.Add(new uint[] {mount, weapon, id});
            float[] expected; if (!Expected.TryGetValue(id, out expected)) continue;
            uint definition = reader.P(Reader.Add(weapon, 0x54)); uint projectile = reader.P(Reader.Add(weapon, 0x194));
            float lockTime = reader.F(Reader.Add(definition, 0x12c)); float maxRange = reader.F(Reader.Add(projectile, 0x6c)); float minRange = reader.F(Reader.Add(projectile, 0x70));
            if (Math.Abs(lockTime - expected[0]) > .01 || Math.Abs(maxRange - expected[1]) > .1 || Math.Abs(minRange - expected[2]) > .1) throw new ReadFailure("catalog_definition_mismatch");
            int ammo = reader.I(Reader.Add(weapon, 0x1a0)), capacity = reader.I(Reader.Add(weapon, 0x1a4));
            if (ammo < 0 || capacity < 0 || ammo > capacity || capacity > 1000000) throw new ReadFailure("implausible_ammo");
            uint aim = Reader.Add(aiTable, (uint)(weaponIndex * 0x38));
            byte aimValid = reader.B(Reader.Add(aim, 0x30));
            weapons.Add(Program.Row("mounted_index", weaponIndex, "weapon_pointer", weapon, "weapon_id", id,
                "definition_pointer", definition, "projectile_definition_pointer", projectile,
                "mount_allowed_raw", reader.B(Reader.Add(weapon, 0x58)), "reload_ready_time_raw", reader.F(Reader.Add(weapon, 0x80)), "lock_start_time_raw", reader.F(Reader.Add(weapon, 0x84)),
                "ammo", ammo, "ammo_capacity", capacity, "lock_seconds_definition", lockTime,
                "locking_flag_raw", reader.B(Reader.Add(definition, 0xd5)), "rounds_per_volley_raw", reader.I(Reader.Add(definition, 0x138)),
                "maximum_range_definition", maxRange, "minimum_range_definition", minRange,
                "mount_matrix_dirty", reader.B(Reader.Add(mount, 0x28)), "mount_cached_matrix_raw", reader.Matrix(Reader.Add(mount, 0x94)),
                "ai_aim_vector_raw", aimValid != 0 ? reader.Vector(Reader.Add(aim, 4)) : null, "ai_second_aim_vector_raw", aimValid != 0 ? reader.Vector(Reader.Add(aim, 0x10)) : null,
                "ai_range_score_raw", aimValid != 0 ? (object)reader.F(Reader.Add(aim, 0x1c)) : null, "ai_lock_timing_score_raw", aimValid != 0 ? (object)reader.F(Reader.Add(aim, 0x20)) : null,
                "ai_launch_score_raw", aimValid != 0 ? (object)reader.F(Reader.Add(aim, 0x24)) : null, "ai_final_score_raw", aimValid != 0 ? (object)reader.F(Reader.Add(aim, 0x28)) : null, "ai_valid_raw", aimValid));
            if (reader.U(Reader.Add(weapon, 0x54)) != definition || reader.U(Reader.Add(weapon, 0x194)) != projectile) throw new ReadFailure("weapon_definition_changed");
        }
        Dictionary<string, object> result = Program.Row("event", "sample", "mission", session.Mission, "generation", session.Generation, "slot", index, "id", slot.Id,
            "vehicle_pointer", vehicle, "manager_pointer", manager, "sim_time_raw", reader.F(Reader.Add(manager, 0x80)),
            "heartbeat_age_seconds", now - slot.Seen, "position", position, "script_position", slot.ScriptPosition,
            "script_position_difference", difference, "velocity_raw", reader.Vector(Reader.Add(vehicle, 0x194)),
            "vehicle_matrix_raw", reader.Matrix(Reader.Add(vehicle, 0x478)), "target", targetInfo, "mounted_slot_count", count,
            "weapon_array_pointer", array, "ai_table_pointer", aiTable, "mounted_weapon_identity_raw", identities, "missile_weapons", weapons);
        if (reader.Manager() != manager || reader.U(Reader.Add(vehicle, 0x318)) != array || reader.U(Reader.Add(vehicle, 0x82c)) != aiTable || reader.I(Reader.Add(array, 0x60)) != count || (count > 0 && reader.U(Reader.Add(array, 0x6c)) != data) || reader.U(Reader.Add(vehicle, 0x604)) != target) throw new ReadFailure("sample_context_changed");
        reader.Identity(player, manager, session.Player); reader.Identity(vehicle, manager, slot.Id);
        if (target != 0) reader.Identity(target, manager, targetId);
        foreach (uint[] identity in identities) if (reader.U(Reader.Add(identity[0], 0xc8)) != identity[1] || reader.U(Reader.Add(identity[1], 0x4c)) != identity[2]) throw new ReadFailure("weapon_identity_changed");
        slot.CalibratedPointer = vehicle;
        slot.CalibratedManager = manager;
        return result;
    }
}

internal sealed class JsonLog : IDisposable
{
    StreamWriter writer;
    readonly string path;
    readonly long maximumBytes;
    long writtenBytes;
    readonly JavaScriptSerializer serializer = new JavaScriptSerializer();
    readonly Dictionary<string, int> errors = new Dictionary<string, int>();
    int errorTotal;
    public JsonLog(string path, long maximumBytes = 0)
    {
        this.path = path; this.maximumBytes = maximumBytes;
        Open();
    }
    void Open() { writer = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(false)); writer.AutoFlush = true; writtenBytes = 0; }
    public void Write(Dictionary<string, object> row)
    {
        row["utc"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
        string line = serializer.Serialize(row); int bytes = Encoding.UTF8.GetByteCount(line + Environment.NewLine);
        if (maximumBytes > 0 && writtenBytes > 0 && writtenBytes + bytes > maximumBytes)
        {
            writer.Dispose();
            // Only this session's files are rotated; retain the latest four parts.
            if (File.Exists(path + ".3")) File.Delete(path + ".3");
            for (int i = 2; i >= 1; i--) if (File.Exists(path + "." + i)) File.Move(path + "." + i, path + "." + (i + 1));
            File.Move(path, path + ".1"); Open();
        }
        writer.WriteLine(line); writtenBytes += bytes;
    }
    public void Skip(string reason, int slot, uint? address = null)
    {
        string key = reason + ":" + slot; int count; errors.TryGetValue(key, out count); errors[key] = count + 1; errorTotal++;
        if (errorTotal <= 100 && count < 3) Write(Program.Row("event", "sample_skipped", "reason", reason, "slot", slot, "address", address));
    }
    public void Dispose() { Write(Program.Row("event", "skip_totals", "counts", errors, "total", errorTotal)); writer.Dispose(); }
}

internal sealed class GateAdmission
{
    public string Executable, Hash;
    public uint StatsAddress;
    static uint Number(Dictionary<string, object> data, string key)
    {
        object value; if (!data.TryGetValue(key, out value) || !(value is int || value is long)) throw new ReadFailure("gate_manifest_number");
        return Convert.ToUInt32(value, CultureInfo.InvariantCulture);
    }
    public static GateAdmission Parse(string json, string lab, string originalHash)
    {
        Dictionary<string, object> data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
        string expected = Path.GetFullPath(Path.Combine(lab, "Starsiege_MissileAI.exe"));
        if (data == null || !data.ContainsKey("installed_path") || !(data["installed_path"] is string) ||
            !String.Equals(Path.GetFullPath((string)data["installed_path"]), expected, StringComparison.OrdinalIgnoreCase)) throw new ReadFailure("gate_manifest_path");
        if (!data.ContainsKey("original_sha256") || !String.Equals(data["original_sha256"] as string, originalHash, StringComparison.Ordinal)) throw new ReadFailure("gate_manifest_original_hash");
        string hash = data.ContainsKey("output_sha256") ? data["output_sha256"] as string : null;
        if (hash == null || !Regex.IsMatch(hash, "^[a-f0-9]{64}$") || Number(data, "image_base") != 0x400000 || Number(data, "schema") != 1) throw new ReadFailure("gate_manifest_identity");
        Dictionary<string, object> section = data.ContainsKey("new_section") ? data["new_section"] as Dictionary<string, object> : null;
        Dictionary<string, object> symbols = data.ContainsKey("symbols") ? data["symbols"] as Dictionary<string, object> : null;
        if (section == null || symbols == null) throw new ReadFailure("gate_manifest_layout");
        uint address = Number(symbols, "_g_seai_gate"), start = Number(section, "va"), size = Number(section, "virtual_size");
        if (!Reader.Pointer(address) || start != 0x8c1000 || size == 0 || size > 0x100000 || address < start || (ulong)address + 224 > (ulong)start + size) throw new ReadFailure("gate_manifest_stats_bounds");
        return new GateAdmission { Executable = expected, Hash = hash, StatsAddress = address };
    }
}

internal sealed class GateStatsReader
{
    readonly Reader reader;
    readonly uint address;
    public GateStatsReader(IMemory memory, uint statsAddress) { reader = new Reader(memory); address = statsAddress; }
    static uint U(byte[] data, int offset) { return BitConverter.ToUInt32(data, offset); }
    public Dictionary<string, object> Sample()
    {
        byte[] bytes = reader.Bytes(address, 224);
        if (U(bytes, 0) != 0x53454149 || U(bytes, 4) != 1) throw new ReadFailure("gate_stats_header");
        uint sequence = U(bytes, 8);
        if ((sequence & 1) != 0 || reader.U(Reader.Add(address, 8)) != sequence) throw new ReadFailure("gate_stats_busy_retry");
        List<object> slots = new List<object>();
        for (int slot = 0; slot < 3; slot++)
        {
            int at = 32 + slot * 64;
            Dictionary<string, object> entry = Program.Row("slot", slot + 1, "id", U(bytes, at), "evaluations", U(bytes, at + 4), "approved", U(bytes, at + 8), "denied", U(bytes, at + 12),
                "last_reason", U(bytes, at + 16), "last_weapon", U(bytes, at + 20), "last_target", U(bytes, at + 24),
                "vehicle_pointer", U(bytes, at + 56), "input_invalid_mask", U(bytes, at + 60));
            string[] names = { "range", "predicted_range", "minimum_safe_range", "alignment_cos", "required_cos", "flight_time", "sim_time" };
            Dictionary<string, object> raw = new Dictionary<string, object>(); List<string> invalid = new List<string>();
            for (int field = 0; field < names.Length; field++)
            {
                int offset = at + 28 + field * 4; float value = BitConverter.ToSingle(bytes, offset);
                raw[names[field]] = U(bytes, offset);
                if (Single.IsNaN(value) || Single.IsInfinity(value) || Math.Abs(value) > 100000000) { entry[names[field]] = null; invalid.Add(names[field]); }
                else entry[names[field]] = value;
            }
            entry["float_raw_dwords"] = raw; entry["invalid_fields"] = invalid; slots.Add(entry);
        }
        return Program.Row("event", "missile_gate_stats", "sequence", sequence, "evaluations", U(bytes, 12), "approved", U(bytes, 16), "denied", U(bytes, 20),
            "native_control_word", U(bytes, 24), "last_native_tag", U(bytes, 28), "slots", slots, "note", "Approvals are gate decisions, not proof of launches or hits.");
    }
}

internal static class Program
{
    const string ExpectedHash = "59f6d94e38d3e8a98598bea2714aec06127aa253635613d1001dcd18a69b2e37";
    internal static Dictionary<string, object> Row(params object[] pairs) { Dictionary<string, object> result = new Dictionary<string, object>(); for (int i = 0; i < pairs.Length; i += 2) result[(string)pairs[i]] = pairs[i + 1]; return result; }
    static int Main(string[] args)
    {
        // This branch does not call Watch, process enumeration, native APIs or game files.
        if (args.Length == 1 && args[0] == "--self-test") return SelfTests.Run();
        if (args.Length == 2 && args[0] == "--check-gate-build")
        {
            // Admission integration regression: reads only the build JSON, never a game file or process.
            try
            {
                string project = Directory.GetParent(AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).FullName;
                string lab = Path.GetFullPath(Path.Combine(project, "../../work/starsiege-ai/dev-game"));
                JavaScriptSerializer json = new JavaScriptSerializer();
                Dictionary<string, object> data = json.Deserialize<Dictionary<string, object>>(File.ReadAllText(args[1]));
                data["installed_path"] = Path.Combine(lab, "Starsiege_MissileAI.exe");
                GateAdmission admitted = GateAdmission.Parse(json.Serialize(data), lab, ExpectedHash);
                Console.WriteLine("PASS current native build manifest admitted; stats address=0x" + admitted.StatsAddress.ToString("x"));
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine("Build manifest admission failed: " + error.Message); return 1; }
        }
        if ((args.Length == 1 || args.Length == 3) && (args[0] == "--watch" || args[0] == "--watch-gate"))
        {
            string token = args.Length == 3 && args[1] == "--ready-token" ? args[2] : null;
            if (args.Length == 3 && (token == null || !Regex.IsMatch(token, "^[a-f0-9]{32}$"))) return 2;
            try { return Watch(token, args[0] == "--watch-gate"); } catch (Exception error) { Console.Error.WriteLine("Observer stopped: " + error.Message); return 1; }
        }
        Console.WriteLine("Use --self-test for offline fixtures; --watch or --watch-gate only for user-operated sessions."); return 2;
    }
    static int Watch(string token, bool gateMode)
    {
        string project = Directory.GetParent(AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).FullName;
        string lab = Path.GetFullPath(Path.Combine(project, "../../work/starsiege-ai/dev-game"));
        string executable = Path.Combine(lab, "Starsiege_1004.exe");
        GateAdmission gate = gateMode ? GateAdmission.Parse(File.ReadAllText(Path.Combine(project, "docs/missile-gate-install.json")), lab, ExpectedHash) : null;
        if (gate != null) executable = gate.Executable;
        string expectedHash = gate == null ? ExpectedHash : gate.Hash;
        string ready = token == null ? null : Path.Combine(lab, "seai-missile-ready-" + token + ".txt");
        string output = Path.Combine(lab, "seai-missile-native-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + ".jsonl");
        // Hold this read-only file handle so the admitted executable cannot be replaced while observing.
        using (FileStream admittedFile = new FileStream(executable, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (SHA256 hash = SHA256.Create())
        {
            string digest = BitConverter.ToString(hash.ComputeHash(admittedFile)).Replace("-", "").ToLowerInvariant();
            if (digest != expectedHash) throw new ReadFailure("executable_sha256_mismatch");
            using (JsonLog log = new JsonLog(output))
            using (Tail ha3 = new Tail(Path.Combine(lab, "seai-ha3.log")))
            using (Tail ha4 = new Tail(Path.Combine(lab, "seai-ha4.log")))
            {
                Session session = new Session(); Stopwatch clock = Stopwatch.StartNew(); Process process = null; NativeMemory memory = null; Sampler sampler = null;
                GateStatsReader gateStats = null; double nextGateStats = 0;
                log.Write(Row("event", "observer_start", "schema", 1, "executable", executable, "sha256", digest, "read_only", true, "sample_period_seconds", .2,
                    "limit_seconds", 2700, "gate_build", gateMode, "note", "Observer only reads memory. Cached mount matrix may be stale when dirty. The separate gate build can veto missile launches."));
                if (ready != null) { File.WriteAllText(ready + ".tmp", "READY\n" + output, Encoding.UTF8); File.Move(ready + ".tmp", ready); }
                try
                {
                    while (clock.Elapsed.TotalSeconds < 2700)
                    {
                        double now = clock.Elapsed.TotalSeconds;
                        try { ha3.Poll(delegate(string line) { if (session.Parse("HA3", line, now) && line.Contains("event=begin")) log.Write(Row("event", "mission_begin", "mission", session.Mission, "generation", session.Generation, "player", session.Player)); }, delegate { session.Clear(); log.Skip("ha3_tail_reset", 0); }); }
                        catch (IOException) { log.Skip("ha3_tail_io_retry", 0); }
                        try { ha4.Poll(delegate(string line) { if (session.Parse("HA4", line, now) && line.Contains("event=begin")) log.Write(Row("event", "mission_begin", "mission", session.Mission, "generation", session.Generation, "player", session.Player)); }, delegate { session.Clear(); log.Skip("ha4_tail_reset", 0); }); }
                        catch (IOException) { log.Skip("ha4_tail_io_retry", 0); }
                        if (process == null)
                        {
                            foreach (Process candidate in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable)))
                            {
                                bool selected = false;
                                try
                                {
                                    if (String.Equals(Path.GetFullPath(candidate.MainModule.FileName), executable, StringComparison.OrdinalIgnoreCase))
                                    {
                                        memory = new NativeMemory(candidate.Id); sampler = new Sampler(memory); process = candidate; selected = true;
                                        if (gate != null) gateStats = new GateStatsReader(memory, gate.StatsAddress);
                                        log.Write(Row("event", "process_admitted", "pid", process.Id)); break;
                                    }
                                    log.Skip("different_executable_path_rejected", 0);
                                }
                                catch (Exception error) { if (!(error is System.ComponentModel.Win32Exception || error is InvalidOperationException || error is ReadFailure)) throw; log.Skip("process_admission_failed", 0); }
                                finally { if (!selected) candidate.Dispose(); }
                            }
                        }
                        else if (process.HasExited) { session.Clear(); log.Write(Row("event", "observer_stop", "reason", "process_exit")); return 0; }
                        if (gateStats != null && now >= nextGateStats)
                        {
                            nextGateStats = now + 1;
                            try { log.Write(gateStats.Sample()); }
                            catch (ReadFailure error) { log.Skip(error.Message, 0, error.Address); }
                        }
                        if (sampler != null && session.Active)
                        {
                            for (int slot = 1; slot <= 3; slot++)
                            {
                                if (session.Slots[slot].Id == 0 || session.Slots[slot].Dead) continue;
                                try { log.Write(sampler.Sample(session, slot, now)); }
                                catch (ReadFailure error)
                                {
                                    if (error.Message.Contains("identity") || error.Message.Contains("manager") || error.Message.Contains("context") || error.Message.Contains("id_chain"))
                                    { session.Slots[slot].CalibratedPointer = 0; session.Slots[slot].CalibratedManager = 0; }
                                    log.Skip(error.Message, slot, error.Address);
                                }
                            }
                        }
                        Thread.Sleep(200);
                    }
                    session.Clear(); log.Write(Row("event", "observer_stop", "reason", "forty_five_minute_limit")); return 0;
                }
                finally { if (memory != null) memory.Dispose(); if (process != null) process.Dispose(); if (ready != null && File.Exists(ready)) File.Delete(ready); }
            }
        }
    }
}

internal static class SelfTests
{
    static int passed;
    static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    static void Test(string name, Action action) { action(); passed++; Console.WriteLine("PASS " + name); }
    static void Fails(Action action, string reason) { try { action(); } catch (ReadFailure error) { Check(error.Message == reason, "Expected " + reason + ", got " + error.Message); return; } throw new Exception("Expected failure: " + reason); }
    static string Begin(string generation) { return "[SEAIHA3] generation=" + generation + " event=begin mission=HA3 player=100 squad1=101 squad2=102 squad3="; }
    static string Mate(int slot, int id) { return "[SEAIHA3] generation=1 event=mate slot=" + slot + " id=" + id + " x=1 y=2 z=3"; }
    static Session State() { Session s = new Session(); s.Parse("HA3", Begin("1"), 0); s.Parse("HA3", Mate(1, 101), 1); return s; }
    static void Object(SparseMemory memory, uint manager, uint pointer, uint id)
    { memory.U(manager + 0xb0 + 4 * (id & 0xfff), pointer); memory.U(pointer + 0x3c, id); memory.U(pointer + 0x44, manager); memory.U(pointer + 0xc, 0); }
    static SparseMemory Fixture()
    {
        SparseMemory m = new SparseMemory(); const uint manager = 0x30004, vehicle = 0x50000, mount = 0x70000, weapon = 0x80000, definition = 0x90000, projectile = 0xa0000;
        m.U(0x714afc, 0x20000); m.U(0x2007c, 0x30000); m.F(manager + 0x80, 100);
        Object(m, manager, 0x40000, 100); Object(m, manager, vehicle, 101);
        m.U(vehicle + 0x48, 0x200); m.F(vehicle + 0xbc, 1); m.F(vehicle + 0xc0, 2); m.F(vehicle + 0xc4, 3); m.Zero(vehicle + 0x194, 12);
        m.Zero(vehicle + 0x478, 52); m.U(vehicle + 0x604, 0);
        // Independently transcribed from AI-loop MOV instructions in retained
        // evidence ev_8df18ece12eccdc003aa1d3a9a029ae5c720fcbbeccc54f2ed67f6b0bdae1aaf.
        // Deliberately poison the old inline-count address to detect regression.
        m.U(vehicle + 0x318, 0x60000); m.U(0x60060, 1); m.U(0x6006c, mount); m.U(vehicle + 0x378, 999);
        m.B(mount + 0x28, 0); m.Zero(mount + 0x94, 52); m.U(mount + 0xc8, weapon);
        m.U(weapon + 0x4c, 124); m.U(weapon + 0x54, definition); m.U(weapon + 0x194, projectile); m.B(weapon + 0x58, 1);
        m.F(weapon + 0x80, 100); m.F(weapon + 0x84, 96); m.U(weapon + 0x1a0, 8); m.U(weapon + 0x1a4, 8);
        m.F(definition + 0x12c, 4); m.B(definition + 0xd5, 1); m.U(definition + 0x138, 1); m.F(projectile + 0x6c, 800); m.F(projectile + 0x70, 50);
        m.U(vehicle + 0x82c, 0xb0000); m.Zero(0xb0000, 0x38); m.F(0xb0028, .75f); m.B(0xb0030, 1);
        return m;
    }
    public static int Run()
    {
        try
        {
            Test("valid synthetic missile sample", delegate { Session s = State(); Dictionary<string, object> row = new Sampler(Fixture()).Sample(s, 1, 1.2); Check(((List<object>)row["missile_weapons"]).Count == 1, "missile missing"); Check(s.Slots[1].CalibratedPointer == 0x50000, "calibration missing"); });
            Test("invalid diagnostic matrices retain ammo and raw bits", delegate {
                SparseMemory m = Fixture(); m.U(0x70098, 0x7fc00001); m.F(0x7009c, Single.PositiveInfinity); m.F(0x5047c, 1000000010f);
                Dictionary<string, object> row = new Sampler(m).Sample(State(), 1, 1.2);
                Dictionary<string, object> weapon = (Dictionary<string, object>)((List<object>)row["missile_weapons"])[0];
                Dictionary<string, object> mount = (Dictionary<string, object>)weapon["mount_cached_matrix_raw"];
                Dictionary<string, object> vehicle = (Dictionary<string, object>)row["vehicle_matrix_raw"];
                Check((int)weapon["ammo"] == 8, "diagnostic matrix suppressed ammo");
                Check(!(bool)mount["valid"] && !(bool)vehicle["valid"], "invalid matrices marked valid");
                Check(((object[])mount["rotation_then_position_raw"])[0] == null && ((object[])mount["rotation_then_position_raw"])[1] == null && ((object[])vehicle["rotation_then_position_raw"])[0] == null, "invalid matrix values not null");
                Check(((uint[])mount["raw_dwords"])[1] == 0x7fc00001, "matrix raw bits changed");
                new JavaScriptSerializer().Serialize(row);
            });
            Test("invalid gate floats retain counters and native diagnostics", delegate {
                SparseMemory m = new SparseMemory(); const uint address = 0x8c1100; m.Zero(address, 224);
                m.U(address, 0x53454149); m.U(address + 4, 1); m.U(address + 8, 2); m.U(address + 12, 13); m.U(address + 16, 8); m.U(address + 20, 5);
                m.U(address + 24, 0x37f); m.U(address + 28, 17); m.U(address + 32, 101); m.U(address + 36, 13); m.U(address + 40, 8); m.U(address + 44, 5);
                m.U(address + 60, 0x7fc00001); m.F(address + 64, Single.NegativeInfinity); m.U(address + 92, 9);
                Dictionary<string, object> row = new GateStatsReader(m, address).Sample(); Dictionary<string, object> slot = (Dictionary<string, object>)((List<object>)row["slots"])[0];
                Check((uint)row["evaluations"] == 13 && (uint)row["approved"] == 8 && (uint)row["denied"] == 5 && (uint)slot["evaluations"] == 13 && (uint)slot["denied"] == 5, "invalid float suppressed counters");
                Check(slot["range"] == null && slot["predicted_range"] == null && ((List<string>)slot["invalid_fields"]).Contains("range"), "invalid gate values not reported");
                Check((uint)((Dictionary<string, object>)slot["float_raw_dwords"])["range"] == 0x7fc00001, "gate raw bits changed");
                Check((uint)slot["input_invalid_mask"] == 9 && (uint)row["native_control_word"] == 0x37f && (uint)row["last_native_tag"] == 17, "native diagnostics missing");
                new JavaScriptSerializer().Serialize(row);
            });
            Test("native pointer layout reads separate weapon and AI allocations", delegate { Dictionary<string, object> row=new Sampler(Fixture()).Sample(State(),1,1.2); Check((uint)row["weapon_array_pointer"]==0x60000 && (uint)row["ai_table_pointer"]==0xb0000,"pointer not followed"); Dictionary<string, object> weapon=(Dictionary<string, object>)((List<object>)row["missile_weapons"])[0]; Check((float)weapon["ai_final_score_raw"]==.75f,"AI score read from inline vehicle memory"); });
            Test("changing weapon array rejected", delegate { SparseMemory m=Fixture(); int reads=0; m.BeforeRead=delegate(uint address){if(address==0x50318 && ++reads==2)m.U(address,0x60004);}; Fails(delegate{new Sampler(m).Sample(State(),1,1.2);},"sample_context_changed"); });
            Test("changing AI table rejected", delegate { SparseMemory m=Fixture(); int reads=0; m.BeforeRead=delegate(uint address){if(address==0x5082c && ++reads==2)m.U(address,0xb0004);}; Fails(delegate{new Sampler(m).Sample(State(),1,1.2);},"sample_context_changed"); });
            Test("idle AI fields are absent rather than interpreted", delegate { SparseMemory m=Fixture(); m.B(0xb0030,0); m.F(0xb0004,Single.NaN); m.F(0xb0028,Single.PositiveInfinity); Dictionary<string,object> row=new Sampler(m).Sample(State(),1,1.2); Dictionary<string,object> weapon=(Dictionary<string,object>)((List<object>)row["missile_weapons"])[0]; Check(weapon["ai_aim_vector_raw"]==null && weapon["ai_final_score_raw"]==null,"idle AI garbage interpreted"); });
            Test("active invalid AI float reports its address", delegate { SparseMemory m=Fixture(); m.F(0xb0004,Single.NaN); try { new Sampler(m).Sample(State(),1,1.2); } catch(ReadFailure error) { Check(error.Message=="invalid_float" && error.Address==0xb0004,"missing float address"); return; } throw new Exception("active NaN accepted"); });
            Test("gate manifest constrains executable hash path and stats", delegate { string lab=Path.Combine(Path.GetTempPath(),"seai-fixture-lab"); string digest=new String('a',64); Dictionary<string,object> section=Program.Row("va",0x8c1000,"virtual_size",4096); Dictionary<string,object> data=Program.Row("schema",1,"installed_path",Path.Combine(lab,"Starsiege_MissileAI.exe"),"original_sha256",digest,"output_sha256",new String('b',64),"image_base",0x400000,"new_section",section,"symbols",Program.Row("_g_seai_gate",0x8c1100)); JavaScriptSerializer json=new JavaScriptSerializer(); Check(GateAdmission.Parse(json.Serialize(data),lab,digest).StatsAddress==0x8c1100,"stats not admitted"); data["installed_path"]=Path.Combine(lab,"Starsiege_1004.exe"); Fails(delegate{GateAdmission.Parse(json.Serialize(data),lab,digest);},"gate_manifest_path"); data["installed_path"]=Path.Combine(lab,"Starsiege_MissileAI.exe"); section["virtual_size"]=100; Fails(delegate{GateAdmission.Parse(json.Serialize(data),lab,digest);},"gate_manifest_stats_bounds"); });
            Test("gate counters reject torn state and preserve slot separation", delegate { SparseMemory m=new SparseMemory(); m.Zero(0x8c1100,224); m.U(0x8c1100,0x53454149); m.U(0x8c1104,1); m.U(0x8c1108,2); m.U(0x8c110c,8); m.U(0x8c1120,101); m.U(0x8c1160,102); GateStatsReader stats=new GateStatsReader(m,0x8c1100); Dictionary<string,object> row=stats.Sample(); List<object> slots=(List<object>)row["slots"]; Check((uint)((Dictionary<string,object>)slots[0])["id"]==101 && (uint)((Dictionary<string,object>)slots[1])["id"]==102,"stats slots mixed"); m.U(0x8c1108,3); Fails(delegate{stats.Sample();},"gate_stats_busy_retry"); m.U(0x8c1108,4); m.BeforeRead=delegate(uint address){if(address==0x8c1108)m.U(address,6);}; Fails(delegate{stats.Sample();},"gate_stats_busy_retry"); });
            Test("short or missing reads rejected", delegate { SparseMemory m = new SparseMemory(); Reader r = new Reader(m); Fails(delegate { r.U(0x10000); }, "unreadable_memory"); m.B(0x10000,1); Fails(delegate { r.U(0x10000); }, "unreadable_memory"); });
            Test("invalid pointers rejected", delegate { Check(!Reader.Pointer(0) && !Reader.Pointer(0x10001) && !Reader.Pointer(0xffffffff), "pointer boundary"); });
            Test("object ID mismatch rejected", delegate { SparseMemory m = Fixture(); m.U(0x5003c, 999); Fails(delegate { new Sampler(m).Sample(State(), 1, 1.2); }, "object_not_found"); });
            Test("hash chain cycle rejected", delegate { SparseMemory m = Fixture(); m.U(0x5003c, 999); m.U(0x5000c, 0x50000); Fails(delegate { new Reader(m).Resolve(0x30004, 101); }, "invalid_or_cyclic_id_chain"); });
            Test("manager mismatch rejected", delegate { SparseMemory m = Fixture(); m.U(0x50044, 0x30008); Fails(delegate { new Sampler(m).Sample(State(), 1, 1.2); }, "id_chain_manager_mismatch"); });
            Test("stale heartbeat rejected", delegate { Fails(delegate { new Sampler(Fixture()).Sample(State(), 1, 6.01); }, "stale_or_missing_heartbeat"); });
            Test("slot heartbeat isolation", delegate { Session s = State(); Check(!s.Slots[2].Fresh(1.2), "slot2 inherited heartbeat"); s.Parse("HA3", Mate(2, 999), 1.2); Check(!s.Slots[2].Fresh(1.2), "wrong ID accepted"); });
            Test("stop death generation and restart clear state", delegate { Session s = State(); s.Slots[1].CalibratedPointer = 0x50000; s.Parse("HA3", "[SEAIHA3] generation=1 event=destroyed subject=101", 2); Check(!s.Slots[1].Fresh(2), "dead fresh"); s.Parse("HA3", Mate(1,101), 2); Check(!s.Slots[1].Fresh(2), "dead revived"); s.Parse("HA3", Begin("2"), 3); s.Parse("HA3", Mate(1,101), 3); Check(!s.Slots[1].Fresh(3), "old generation accepted"); s.Parse("HA3", "[SEAIHA3] generation=2 event=stop", 4); Check(!s.Active && s.Slots[1].CalibratedPointer == 0, "stop retained state"); });
            Test("initial position agreement and later motion", delegate { SparseMemory m = Fixture(); Session s = State(); Sampler sampler = new Sampler(m); m.F(0x500bc, 100); Fails(delegate { sampler.Sample(s,1,1.2); }, "initial_position_calibration_mismatch"); m.F(0x500bc,1); sampler.Sample(s,1,1.3); m.F(0x500bc,100); sampler.Sample(s,1,1.4); });
            Test("catalog mismatch rejected", delegate { SparseMemory m = Fixture(); m.F(0xa006c, 900); Fails(delegate { new Sampler(m).Sample(State(),1,1.2); }, "catalog_definition_mismatch"); });
            Test("player death and new mission invalidate calibration", delegate { Session s = State(); new Sampler(Fixture()).Sample(s,1,1.2); s.Parse("HA3","[SEAIHA3] generation=1 event=destroyed subject=100",2); Check(!s.Active && s.Slots[1].CalibratedPointer==0,"player death retained mission"); s.Parse("HA3",Begin("2"),3); Check(s.Slots[1].CalibratedPointer==0 && !s.Slots[1].Fresh(3),"restart retained calibration"); });
            Test("changed manager requires new position calibration", delegate { SparseMemory m=Fixture(); Session s=State(); Sampler sampler=new Sampler(m); sampler.Sample(s,1,1.2); s.Slots[1].CalibratedManager=0x60004; m.F(0x500bc,100); Fails(delegate{sampler.Sample(s,1,1.3);},"initial_position_calibration_mismatch"); });
            Test("torn weapon identity rejected", delegate { SparseMemory m = Fixture(); int reads=0; m.BeforeRead=delegate(uint address) { if (address==0x700c8 && ++reads==2) m.U(address,0x80004); }; Fails(delegate { new Sampler(m).Sample(State(),1,1.2); }, "weapon_identity_changed"); });
            Test("tail ignores preexisting session and joins partial lines", delegate { string path=Path.GetTempFileName(); try { File.WriteAllText(path, Begin("0")+"\n"); using(Tail tail=new Tail(path)) { int lines=0; tail.Poll(delegate(string line){lines++;},delegate{}); Check(lines==0,"old line replayed"); File.AppendAllText(path,"fresh"); tail.Poll(delegate(string line){lines++;},delegate{}); Check(lines==0,"partial line consumed"); File.AppendAllText(path,"\n"); tail.Poll(delegate(string line){Check(line=="fresh","partial corrupted");lines++;},delegate{}); Check(lines==1,"new line missed"); } } finally { File.Delete(path); } });
            Test("exclusive legacy writer remains available between polls", delegate { string path=Path.GetTempFileName(); try { using(Tail tail=new Tail(path)) { for(int i=0;i<3;i++) { using(FileStream writer=new FileStream(path,FileMode.Append,FileAccess.Write,FileShare.None)) { byte[] data=Encoding.ASCII.GetBytes("line\n"); writer.Write(data,0,data.Length); } int lines=0; tail.Poll(delegate(string line){lines++;},delegate{}); Check(lines==1,"exclusive writer line missing"); } } } finally { File.Delete(path); } });
            Test("busy writer retries without losing unread records", delegate { string path=Path.GetTempFileName(); try { using(Tail tail=new Tail(path)) { int lines=0; using(FileStream writer=new FileStream(path,FileMode.Append,FileAccess.Write,FileShare.None)) { byte[] data=Encoding.ASCII.GetBytes("pending\n"); writer.Write(data,0,data.Length); writer.Flush(); bool busy=false; try { tail.Poll(delegate(string line){lines++;},delegate{throw new Exception("unexpected reset");}); } catch(IOException) { busy=true; } Check(busy && lines==0,"busy writer was not deferred"); } tail.Poll(delegate(string line){Check(line=="pending","unread data lost");lines++;},delegate{throw new Exception("unexpected reset");}); Check(lines==1,"retry missed record"); } } finally { File.Delete(path); } });
            Console.WriteLine("SELF-TEST: " + passed + " passed; synthetic memory/logs only; no process enumeration or game access."); return 0;
        }
        catch (Exception error) { Console.Error.WriteLine("SELF-TEST FAILED: " + error); return 1; }
    }
}
