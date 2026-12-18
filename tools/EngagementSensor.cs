// Read-only sensor adapter. This file never opens a process, launches a game,
// calls native game functions, writes memory, or issues orders.
// Build-specific layout recovered from 1.004 Sensor tick 0x5528f4 and AI
// consumer 0x47f834, HUD radar 0x51a7a0/0x51bba6 and ghost mapping
// 0x6932d0/0x6932dc/0x6932e8. Vehicle+0x314 is an ID, NOT a sensor pointer.
using System;
using System.Collections.Generic;
using System.Globalization;

internal sealed class EngagementSensorMember
{
    public uint Id, Pointer;
    public int Slot;
    public byte Team;
    public float[] Position;
}

internal sealed class EngagementSensorContact
{
    public uint Id, Pointer, TargetId;
    public uint IdentityToken;
    public bool Hostile;
    public float[] Position, Velocity;
    public float ObservedGameTime;
    internal uint NativeTargetPointer;
    internal byte NativeTeam;
    public readonly List<uint> SensedBy = new List<uint>();
    public readonly List<string> DetectionSources = new List<string>();
}

internal sealed class EngagementSensorSnapshot
{
    public string Scope;
    public uint Manager;
    public float GameTime;
    public string PlayerRadarStatus = "unavailable";
    public EngagementSensorMember Player;
    public readonly List<EngagementSensorMember> Members = new List<EngagementSensorMember>();
    public readonly List<EngagementSensorContact> Contacts = new List<EngagementSensorContact>();
    public readonly List<SurvivalHealthSample> Health = new List<SurvivalHealthSample>();
    public readonly List<ShieldCapacitorSample> Capacitors = new List<ShieldCapacitorSample>();
    public readonly List<string> Diagnostics = new List<string>();
}

internal sealed class EngagementSensorSampler
{
    const uint SensorOffset = 0xa64, RadarVisibleMask = 2, RequiredFlags = 0x10200;
    const float FreshSeconds = 3;
    readonly Reader reader;
    readonly Dictionary<uint, ClockState> clocks = new Dictionary<uint, ClockState>();
    readonly Dictionary<uint, Lifetime> lifetimes = new Dictionary<uint, Lifetime>();
    Session previousSession;
    Slot previousSlot;
    string previousMission, previousGeneration;
    uint previousManager, previousPlayer;
    float previousGameTime = -1;
    double previousObserverTime = -1;
    ulong scopeSerial, identitySerial;

    sealed class ClockState
    {
        public uint Definition, Mode, Pointer;
        public float Period, Elapsed, Started, LastGameTime, LastProgress;
        public bool Progressed, Wrapped;
        public ClockState Copy() { return (ClockState)MemberwiseClone(); }
    }
    sealed class Lifetime { public uint Pointer, Token; }
    sealed class Header
    {
        public byte[] Raw, Health;
        public uint Definition, Mode, Data, Component;
        public int Count, Capacity;
        public float Elapsed, Period;
    }
    sealed class ContactGuard
    {
        public uint Pointer, Id, Flags, LifeFlags, Target;
        public byte Team, Visible;
    }
    // Local radar blips contain CLIENT SimObject IDs. They must never be
    // looked up as server IDs. Bind the paired connection and round-trip the
    // controlled vehicle before admitting any contact from this source.
    sealed class RadarContext
    {
        public uint Manager, Control, ClientStream, ServerStream, ClientGhosts, ServerGhosts;
        public uint ClientTable, ServerTable;
        public EngagementSensorMember Vehicle;
    }
    sealed class RadarMapping
    {
        public uint ClientId, ClientPointer, ServerId, ServerPointer;
    }

    public EngagementSensorSampler(IMemory memory) { reader = new Reader(memory); }

    static bool Finite(double value) { return !Double.IsNaN(value) && !Double.IsInfinity(value); }
    static bool Equal(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }
    static float F(byte[] bytes, int offset)
    {
        float value = BitConverter.ToSingle(bytes, offset);
        if (!Finite(value) || Math.Abs(value) > 10000000) throw new ReadFailure("sensor_invalid_float");
        return value;
    }
    static int TeamIndex(byte team)
    {
        switch (team) { case 1: return 0; case 2: return 1; case 4: return 2; case 8: return 3; default: throw new ReadFailure("sensor_unknown_team"); }
    }
    void Invalidate()
    {
        clocks.Clear(); lifetimes.Clear(); previousSession = null; previousSlot = null;
        previousGameTime = -1; previousObserverTime = -1;
    }
    float[] Position(uint pointer)
    {
        float[] position = reader.Vector(Reader.Add(pointer, 0xbc));
        foreach (float value in position) if (Math.Abs(value) > 10000000) throw new ReadFailure("sensor_position_bounds");
        return position;
    }
    EngagementSensorMember Member(uint manager, uint id, int slot)
    {
        uint pointer = reader.Resolve(manager, id); reader.Identity(pointer, manager, id);
        if ((reader.U(Reader.Add(pointer, 0x48)) & 0x200) == 0 || (reader.U(Reader.Add(pointer, 0x10)) & 3) != 0)
            throw new ReadFailure("sensor_roster_object_not_live_vehicle");
        byte team = reader.B(Reader.Add(pointer, 0x428)); TeamIndex(team);
        return new EngagementSensorMember { Id = id, Pointer = pointer, Slot = slot, Team = team, Position = Position(pointer) };
    }
    void CheckMember(uint manager, EngagementSensorMember member)
    {
        reader.Identity(member.Pointer, manager, member.Id);
        if ((reader.U(Reader.Add(member.Pointer, 0x48)) & 0x200) == 0
            || (reader.U(Reader.Add(member.Pointer, 0x10)) & 3) != 0
            || reader.B(Reader.Add(member.Pointer, 0x428)) != member.Team)
            throw new ReadFailure("sensor_roster_changed");
    }
    Header ReadHeader(uint sensor)
    {
        Header h = new Header(); h.Raw = reader.Bytes(sensor, 0x40);
        h.Definition = BitConverter.ToUInt32(h.Raw, 0); h.Mode = BitConverter.ToUInt32(h.Raw, 4);
        h.Elapsed = F(h.Raw, 0x10); h.Period = F(h.Raw, 0x14);
        h.Count = BitConverter.ToInt32(h.Raw, 0x24); h.Capacity = BitConverter.ToInt32(h.Raw, 0x28);
        h.Data = BitConverter.ToUInt32(h.Raw, 0x30); h.Component = BitConverter.ToUInt32(h.Raw, 0x3c);
        if (!Reader.Pointer(h.Definition) || h.Mode > 1 || h.Elapsed < 0 || h.Period <= 0
            || h.Period > FreshSeconds || h.Elapsed > h.Period + .001f)
            throw new ReadFailure("sensor_header_invalid");
        if (h.Count < 0 || h.Count > 256 || h.Capacity < h.Count || h.Capacity > 4096
            || (h.Count > 0 && !Reader.Pointer(h.Data))) throw new ReadFailure("sensor_vector_bounds");
        if (!Reader.Pointer(h.Component)) throw new ReadFailure("sensor_health_missing");
        h.Health = reader.Bytes(Reader.Add(h.Component, 0x18), 12);
        float maximum = F(h.Health, 0), current = F(h.Health, 4);
        double epsilon = Math.Max(.0001, Math.Abs(maximum) * .00001);
        if (maximum <= 0 || current < maximum - epsilon || current > maximum + epsilon || h.Health[8] != 0)
            throw new ReadFailure("sensor_not_full_health");
        return h;
    }
    byte[] Data(Header header)
    {
        int length = header.Count * 32;
        byte[] result = new byte[length];
        for (int start = 0; start < length; start += 4096)
        {
            byte[] chunk = reader.Bytes(Reader.Add(header.Data, (uint)start), Math.Min(4096, length - start));
            Buffer.BlockCopy(chunk, 0, result, start, chunk.Length);
        }
        return result;
    }
    ClockState NextClock(EngagementSensorMember member, Header header, float gameTime, uint clockKey)
    {
        ClockState previous;
        if (!clocks.TryGetValue(clockKey, out previous) || previous.Pointer != member.Pointer
            || previous.Definition != header.Definition || previous.Mode != header.Mode || previous.Period != header.Period
            || gameTime < previous.LastGameTime || gameTime - previous.LastGameTime >= FreshSeconds
            || gameTime - previous.LastProgress >= FreshSeconds)
            return new ClockState { Pointer = member.Pointer, Definition = header.Definition, Mode = header.Mode,
                Period = header.Period, Elapsed = header.Elapsed, Started = gameTime,
                LastGameTime = gameTime, LastProgress = gameTime, Progressed = false };
        ClockState next = previous.Copy();
        if (gameTime > previous.LastGameTime && header.Elapsed != previous.Elapsed)
        {
            next.LastProgress = gameTime;
            next.Progressed = true;
            if (header.Elapsed < previous.Elapsed) next.Wrapped = true;
        }
        next.Elapsed = header.Elapsed; next.LastGameTime = gameTime;
        return next;
    }
    ContactGuard Guard(uint pointer, uint manager, uint id)
    {
        reader.Identity(pointer, manager, id);
        ContactGuard guard = new ContactGuard { Pointer = pointer, Id = id,
            Flags = reader.U(Reader.Add(pointer, 0x48)), LifeFlags = reader.U(Reader.Add(pointer, 0x10)),
            Target = reader.U(Reader.Add(pointer, 0x604)), Team = reader.B(Reader.Add(pointer, 0x428)),
            Visible = reader.B(Reader.Add(pointer, 0x5d4)) };
        if ((guard.Flags & RequiredFlags) != RequiredFlags || (guard.LifeFlags & 3) != 0
            || (guard.Visible & RadarVisibleMask) == 0) throw new ReadFailure("sensor_contact_ineligible");
        TeamIndex(guard.Team);
        return guard;
    }
    void Recheck(ContactGuard guard, uint manager)
    {
        ContactGuard other = Guard(guard.Pointer, manager, guard.Id);
        if (guard.Flags != other.Flags || guard.LifeFlags != other.LifeFlags || guard.Target != other.Target
            || guard.Team != other.Team || guard.Visible != other.Visible) throw new ReadFailure("sensor_contact_changed");
    }
    RadarMapping MapRadar(RadarContext context, uint serverManager, uint clientId)
    {
        uint client = reader.Resolve(context.Manager, clientId);
        reader.Identity(client, context.Manager, clientId);
        uint index = reader.U(Reader.Add(client, 0x50));
        if (index >= 1024) throw new ReadFailure("radar_ghost_index_invalid");
        uint clientEntry = Reader.Add(context.ClientTable, index * 32);
        uint serverEntry = Reader.Add(context.ServerTable, index * 32);
        if (reader.U(clientEntry) != client || (reader.U(Reader.Add(serverEntry, 0x10)) & 0x78) != 0
            || BitConverter.ToUInt16(reader.Bytes(Reader.Add(serverEntry, 0x1c), 2), 0) != index)
            throw new ReadFailure("radar_ghost_mapping_invalid");
        uint server = reader.P(Reader.Add(serverEntry, 8));
        uint serverId = reader.U(Reader.Add(server, 0x3c));
        reader.Identity(server, serverManager, serverId);
        // The server object's own GhostRef vector must name this connection
        // and entry too, preventing stale or unrelated ghost-table matches.
        byte[] vector = reader.Bytes(Reader.Add(server, 0x58), 16);
        int count = BitConverter.ToInt32(vector, 0), capacity = BitConverter.ToInt32(vector, 4);
        uint data = BitConverter.ToUInt32(vector, 12);
        if (count < 1 || count > 128 || capacity < count || capacity > 4096 || !Reader.Pointer(data))
            throw new ReadFailure("radar_ghost_refs_invalid");
        byte[] refs = reader.Bytes(data, count * 8); bool found = false;
        for (int i = 0; i < count; i++)
            if (BitConverter.ToUInt32(refs, i * 8) == context.ServerGhosts
                && BitConverter.ToUInt32(refs, i * 8 + 4) == serverEntry) found = true;
        if (!found || !Equal(vector, reader.Bytes(Reader.Add(server, 0x58), 16))
            || !Equal(refs, reader.Bytes(data, count * 8))) throw new ReadFailure("radar_ghost_refs_changed");
        return new RadarMapping { ClientId = clientId, ClientPointer = client, ServerId = serverId, ServerPointer = server };
    }
    RadarContext Radar(uint serverManager, EngagementSensorMember player)
    {
        RadarContext context = new RadarContext();
        uint game = reader.P(0x714afc);
        context.Manager = Reader.Add(reader.P(Reader.Add(game, 0x80)), 4);
        if (context.Manager == serverManager) throw new ReadFailure("radar_manager_invalid");
        uint serverId = reader.U(Reader.Add(serverManager, 0x3c));
        uint clientId = reader.U(Reader.Add(context.Manager, 0x3c));
        if (serverId == 0 || clientId == 0 || serverId == clientId) throw new ReadFailure("radar_connection_ids_invalid");
        context.ClientStream = reader.Resolve(context.Manager, serverId);
        context.ServerStream = reader.Resolve(serverManager, clientId);
        context.ClientGhosts = reader.P(Reader.Add(context.ClientStream, 0x9e0));
        context.ServerGhosts = reader.P(Reader.Add(context.ServerStream, 0x9e0));
        if (reader.U(context.ClientStream) != 0x73c93c || reader.U(context.ServerStream) != 0x73c93c
            || reader.U(Reader.Add(context.ClientStream, 0x9e8)) != 0 || reader.U(Reader.Add(context.ServerStream, 0x9e8)) != 1
            || reader.U(context.ClientGhosts) != 0x73cfb0 || reader.U(context.ServerGhosts) != 0x73cfb0
            || reader.U(Reader.Add(context.ClientGhosts, 0x44)) != context.Manager
            || reader.U(Reader.Add(context.ServerGhosts, 0x44)) != serverManager
            || reader.U(Reader.Add(context.ClientGhosts, 0x4c)) != context.ClientStream
            || reader.U(Reader.Add(context.ServerGhosts, 0x4c)) != context.ServerStream)
            throw new ReadFailure("radar_connection_pair_invalid");
        context.ClientTable = reader.P(Reader.Add(context.ClientGhosts, 0x74));
        context.ServerTable = reader.P(Reader.Add(context.ServerGhosts, 0x74));
        context.Control = reader.Resolve(context.Manager, 0x27c);
        uint controlled = reader.P(Reader.Add(context.Control, 0x70));
        uint controlledId = reader.U(Reader.Add(controlled, 0x3c));
        context.Vehicle = Member(context.Manager, controlledId, 0);
        if (context.Vehicle.Pointer != controlled || context.Vehicle.Team != player.Team
            || (reader.B(Reader.Add(controlled, 0x5d8)) & 1) == 0)
            throw new ReadFailure("radar_controlled_vehicle_invalid");
        RadarMapping mapping = MapRadar(context, serverManager, controlledId);
        if (mapping.ServerId != player.Id || mapping.ServerPointer != player.Pointer)
            throw new ReadFailure("radar_player_mapping_mismatch");
        return context;
    }
    void CheckRadar(RadarContext before, uint serverManager, EngagementSensorMember player)
    {
        RadarContext after = Radar(serverManager, player);
        if (before.Manager != after.Manager || before.Control != after.Control
            || before.ClientStream != after.ClientStream || before.ServerStream != after.ServerStream
            || before.ClientGhosts != after.ClientGhosts || before.ServerGhosts != after.ServerGhosts
            || before.ClientTable != after.ClientTable || before.ServerTable != after.ServerTable
            || before.Vehicle.Id != after.Vehicle.Id || before.Vehicle.Pointer != after.Vehicle.Pointer)
            throw new ReadFailure("radar_context_changed");
    }
    List<EngagementSensorContact> ReadSensor(EngagementSensorMember member, uint manager, float gameTime,
        Dictionary<uint, EngagementSensorMember> roster, List<string> diagnostics, RadarContext radar, EngagementSensorSnapshot snapshot)
    {
        uint clockKey = radar == null ? member.Id : 0;
        float sensorTime = radar == null ? gameTime : reader.F(Reader.Add(radar.Manager, 0x80));
        if (sensorTime < 0) throw new ReadFailure("radar_time_invalid");
        uint sensor = Reader.Add(member.Pointer, SensorOffset);
        Header header = ReadHeader(sensor);
        byte hostileMask = reader.B((uint)(0x746644 + TeamIndex(member.Team)));
        byte[] data = Data(header);
        ClockState next = NextClock(member, header, sensorTime, clockKey);
        List<EngagementSensorContact> contacts = new List<EngagementSensorContact>();
        List<ContactGuard> guards = new List<ContactGuard>();
        List<RadarMapping> mappings = new List<RadarMapping>();
        HashSet<uint> seen = new HashSet<uint>();
        bool ready = next.Progressed && next.Wrapped && sensorTime - next.Started >= header.Period
            && sensorTime - next.LastProgress < FreshSeconds && sensorTime >= header.Elapsed;
        if (ready)
        {
            for (int index = 0; index < header.Count; index++)
            {
                int offset = index * 32;
                uint flags = BitConverter.ToUInt32(data, offset + 0x10);
                // Do not resolve objects absent from a native detected Blip list.
                if ((flags & RequiredFlags) != RequiredFlags) continue;
                uint id = BitConverter.ToUInt32(data, offset + 0x14);
                if (id == 0 || id > 0x7fffffff || !seen.Add(id)) throw new ReadFailure("sensor_blip_identity_invalid");
                if (radar == null && previousSession.Destroyed.Contains(id)) continue;
                uint pointer;
                if (radar == null) pointer = reader.Resolve(manager, id);
                else
                {
                    RadarMapping mapping = MapRadar(radar, manager, id); mappings.Add(mapping);
                    id = mapping.ServerId; pointer = mapping.ServerPointer;
                }
                if (roster.ContainsKey(id) || previousSession.Destroyed.Contains(id)) continue;
                float distance = F(data, offset + 0xc);
                if (distance < 0) throw new ReadFailure("sensor_blip_distance_invalid");
                // Validate sensor-observed xyz even though current position is read
                // only after this genuine contact is resolved and admitted.
                F(data, offset); F(data, offset + 4); F(data, offset + 8);
                // +0x1c is stock AI scratch scoring, not sensor observation.
                // It may remain uninitialized for contacts outside stock aggro.
                // Never interpret or require a finite value there.
                byte team = data[offset + 0x18]; TeamIndex(team);
                ContactGuard guard;
                try { guard = Guard(pointer, manager, id); }
                catch (ReadFailure error)
                {
                    // A dead/hidden/untargetable entry can remain until the
                    // next native sweep. Its identity was checked by Guard;
                    // omit this contact without discarding surviving enemies
                    // or restarting this observer's sensor clock.
                    if (error.Message != "sensor_contact_ineligible") throw;
                    diagnostics.Add(id + ":sensor_contact_omitted");
                    continue;
                }
                guards.Add(guard);
                if (guard.Team != team) throw new ReadFailure("sensor_blip_team_changed");
                float[] velocity = reader.Vector(Reader.Add(pointer, 0x194));
                foreach (float value in velocity) if (Math.Abs(value) > 10000000) throw new ReadFailure("sensor_velocity_bounds");
                uint targetId = 0;
                // Only compare against already validated own roster pointers.
                // Never follow an enemy's unrelated target into hidden world state.
                foreach (EngagementSensorMember own in roster.Values)
                    if (own.Pointer == guard.Target) { targetId = own.Id; break; }
                EngagementSensorContact contact = new EngagementSensorContact { Id = id, Pointer = pointer,
                    Hostile = (hostileMask & team) != 0, TargetId = targetId, Position = Position(pointer),
                    Velocity = velocity, ObservedGameTime = gameTime - header.Elapsed,
                    NativeTargetPointer = guard.Target, NativeTeam = guard.Team };
                contact.SensedBy.Add(radar == null ? member.Id : previousSession.Player);
                contact.DetectionSources.Add(radar != null ? "player_radar" : member.Slot == 0 ? "player_server_sensor" : "squad_sensor");
                contacts.Add(contact);
            }
        }
        Header after = ReadHeader(sensor);
        if (!Equal(header.Raw, after.Raw) || !Equal(header.Health, after.Health)
            || !Equal(data, Data(after)) || reader.B((uint)(0x746644 + TeamIndex(member.Team))) != hostileMask)
            throw new ReadFailure("sensor_snapshot_changed");
        foreach (ContactGuard guard in guards) Recheck(guard, manager);
        foreach (RadarMapping mapping in mappings)
        {
            RadarMapping afterMapping = MapRadar(radar, manager, mapping.ClientId);
            if (afterMapping.ClientPointer != mapping.ClientPointer || afterMapping.ServerPointer != mapping.ServerPointer
                || afterMapping.ServerId != mapping.ServerId) throw new ReadFailure("radar_contact_mapping_changed");
        }
        CheckMember(radar == null ? manager : radar.Manager, member);
        if (radar != null)
        {
            CheckRadar(radar, manager, roster[previousSession.Player]);
            float endTime = reader.F(Reader.Add(radar.Manager, 0x80));
            if (endTime < sensorTime || endTime - sensorTime > .5f) throw new ReadFailure("radar_sample_time_changed");
        }
        clocks[clockKey] = next;
        if (radar != null) snapshot.PlayerRadarStatus = ready ? "ready" : "warming_up";
        if (!ready) diagnostics.Add((radar == null ? member.Id.ToString() : "player_radar") + ":"
            + (sensorTime - next.LastProgress >= FreshSeconds ? "sensor_timer_frozen" : "sensor_warmup"));
        return contacts;
    }

    static void MergeContacts(IEnumerable<EngagementSensorContact> contacts,
        Dictionary<uint, EngagementSensorContact> union, HashSet<uint> conflicting, List<string> diagnostics)
    {
        foreach (EngagementSensorContact contact in contacts)
        {
            if (conflicting.Contains(contact.Id)) continue;
            EngagementSensorContact existing;
            if (!union.TryGetValue(contact.Id, out existing)) union.Add(contact.Id, contact);
            else
            {
                if (existing.Pointer != contact.Pointer || existing.NativeTargetPointer != contact.NativeTargetPointer || existing.NativeTeam != contact.NativeTeam)
                {
                    union.Remove(contact.Id); conflicting.Add(contact.Id);
                    diagnostics.Add(contact.Id + ":sensor_union_identity_changed"); continue;
                }
                existing.Hostile |= contact.Hostile;
                foreach (uint observer in contact.SensedBy)
                    if (!existing.SensedBy.Contains(observer)) existing.SensedBy.Add(observer);
                foreach (string source in contact.DetectionSources)
                    if (!existing.DetectionSources.Contains(source)) existing.DetectionSources.Add(source);
                existing.ObservedGameTime = Math.Max(existing.ObservedGameTime, contact.ObservedGameTime);
            }
        }
    }

    public EngagementSensorSnapshot Read(Session session, double observerNow)
    {
        if (session == null || !session.Active || session.Player == 0 || String.IsNullOrEmpty(session.Mission)
            || String.IsNullOrEmpty(session.Generation) || !Finite(observerNow) || observerNow < 0)
        { Invalidate(); throw new ReadFailure("sensor_session_inactive"); }
        try
        {
            uint manager = reader.Manager(); float gameTime = reader.F(Reader.Add(manager, 0x80));
            if (gameTime < 0) throw new ReadFailure("sensor_game_time_invalid");
            EngagementSensorMember player = Member(manager, session.Player, 0);
            bool reset = previousSession != session || previousSlot != session.Slots[1]
                || previousMission != session.Mission || previousGeneration != session.Generation
                || previousManager != manager || previousPlayer != player.Pointer
                || gameTime < previousGameTime || observerNow < previousObserverTime;
            if (reset) { clocks.Clear(); lifetimes.Clear(); scopeSerial++; }
            previousSession = session; previousSlot = session.Slots[1]; previousMission = session.Mission;
            previousGeneration = session.Generation; previousManager = manager; previousPlayer = player.Pointer;
            previousGameTime = gameTime; previousObserverTime = observerNow;
            EngagementSensorSnapshot result = new EngagementSensorSnapshot { Manager = manager, GameTime = gameTime, Player = player,
                Scope = session.Mission + ":" + session.Generation + ":" + manager.ToString("x8") + ":" + scopeSerial.ToString(CultureInfo.InvariantCulture) };
            Dictionary<uint, EngagementSensorMember> roster = new Dictionary<uint, EngagementSensorMember>();
            roster.Add(player.Id, player);
            for (int index = 1; index <= 3; index++)
            {
                Slot slot = session.Slots[index];
                if (!slot.Fresh(observerNow)) { if (slot.Id != 0) result.Diagnostics.Add(slot.Id + ":stale_or_missing_heartbeat"); continue; }
                try
                {
                    EngagementSensorMember mate = Member(manager, slot.Id, index);
                    if (roster.ContainsKey(mate.Id)) throw new ReadFailure("sensor_duplicate_roster_id");
                    if (slot.CalibratedPointer != mate.Pointer || slot.CalibratedManager != manager)
                    {
                        slot.CalibratedPointer = 0; slot.CalibratedManager = 0;
                        double difference = 0;
                        for (int axis = 0; axis < 3; axis++) difference += Math.Pow(mate.Position[axis] - slot.ScriptPosition[axis], 2);
                        if (!Finite(difference) || difference > 100) throw new ReadFailure("initial_position_calibration_mismatch");
                    }
                    CheckMember(manager, mate);
                    slot.CalibratedPointer = mate.Pointer; slot.CalibratedManager = manager;
                    result.Members.Add(mate); roster.Add(mate.Id, mate);
                }
                catch (ReadFailure error) { clocks.Remove(slot.Id); result.Diagnostics.Add(slot.Id + ":" + error.Message); }
            }
            List<uint> retiredClocks = new List<uint>();
            foreach (uint id in clocks.Keys) if (id != 0 && !roster.ContainsKey(id)) retiredClocks.Add(id);
            foreach (uint id in retiredClocks) clocks.Remove(id);
            Dictionary<uint, EngagementSensorContact> union = new Dictionary<uint, EngagementSensorContact>();
            HashSet<uint> conflicting = new HashSet<uint>();
            foreach (EngagementSensorMember observer in roster.Values)
            {
                try
                {
                    MergeContacts(ReadSensor(observer, manager, gameTime, roster, result.Diagnostics, null, result), union, conflicting, result.Diagnostics);
                }
                catch (ReadFailure error)
                {
                    // A concurrent native tick can tear a read. Keep only the
                    // previous validated clock, never the tentative new header
                    // or any contacts from this failed observer snapshot.
                    if (error.Message != "sensor_snapshot_changed" && error.Message != "sensor_contact_ineligible") clocks.Remove(observer.Id);
                    result.Diagnostics.Add(observer.Id + ":" + error.Message);
                }
            }
            try
            {
                RadarContext radar = Radar(manager, player);
                MergeContacts(ReadSensor(radar.Vehicle, manager, gameTime, roster, result.Diagnostics, radar, result), union, conflicting, result.Diagnostics);
            }
            catch (ReadFailure error)
            {
                if (error.Message != "sensor_snapshot_changed" && error.Message != "sensor_contact_ineligible") clocks.Remove(0);
                result.Diagnostics.Add("player_radar:" + error.Message);
            }
            foreach (EngagementSensorMember mate in result.Members)
            {
                try { result.Health.Add(SurvivalHealth.Read(reader, mate.Pointer, mate.Id, mate.Slot)); }
                catch (ReadFailure error) { result.Diagnostics.Add(mate.Id + ":" + error.Message); }
                try { result.Capacitors.Add(ShieldCapacitor.Read(reader, mate.Pointer, mate.Id, mate.Slot)); }
                catch (ReadFailure error) { result.Diagnostics.Add(mate.Id + ":" + error.Message); }
            }
            if (reader.Manager() != manager) throw new ReadFailure("sensor_manager_changed");
            float endTime = reader.F(Reader.Add(manager, 0x80));
            if (endTime < gameTime || endTime - gameTime > .5f) throw new ReadFailure("sensor_sample_time_changed");
            foreach (EngagementSensorMember member in roster.Values) CheckMember(manager, member);
            // Remember identity, never absent contacts or their positions. A
            // sensor dropout is not destruction and must not revoke permission.
            foreach (uint id in session.Destroyed) lifetimes.Remove(id);
            List<uint> ids = new List<uint>(union.Keys); ids.Sort();
            foreach (uint id in ids)
            {
                if (session.Destroyed.Contains(id)) continue;
                EngagementSensorContact contact = union[id]; ContactGuard final;
                try { final = Guard(contact.Pointer, manager, id); }
                catch (ReadFailure error)
                {
                    if (error.Message != "sensor_contact_ineligible") throw;
                    result.Diagnostics.Add(id + ":sensor_contact_omitted");
                    continue;
                }
                if (final.Target != contact.NativeTargetPointer || final.Team != contact.NativeTeam)
                    throw new ReadFailure("sensor_contact_changed");
                Lifetime lifetime;
                if (!lifetimes.TryGetValue(id, out lifetime) || lifetime.Pointer != contact.Pointer)
                {
                    if (identitySerial >= 10000000) throw new ReadFailure("sensor_identity_token_exhausted");
                    identitySerial++;
                    lifetime = new Lifetime { Pointer = contact.Pointer, Token = (uint)identitySerial };
                    lifetimes[id] = lifetime;
                }
                contact.IdentityToken = lifetime.Token; contact.SensedBy.Sort(); result.Contacts.Add(contact);
            }
            return result;
        }
        // A failed read resets sensor trust. The next successful read still
        // validates mission/manager/player/time before retaining identity.
        catch (ReadFailure) { clocks.Clear(); throw; }
    }

    // Synthetic fixtures below exercise only caller-provided SparseMemory.
    // Lifetime metadata survives missing observations within the same mission;
    // this NEVER publishes cached contacts or bypasses fresh sensor validation.
    // Changed pointers receive a new token; recorded deaths are excluded. This cannot detect an
    // unseen destroy/recreate ABA between reads at the same ID and address.
    const uint TestManager = 0x30004, TestPlayer = 0x40000, TestMate = 0x50000, TestEnemy = 0x60000;
    static void TestObject(SparseMemory m, uint address, uint id, byte team, float y)
    {
        m.Zero(address, 0xb00); m.U(TestManager + 0xb0 + 4 * (id & 0xfff), address);
        m.U(address + 0x3c, id); m.U(address + 0x44, TestManager); m.U(address + 0x48, RequiredFlags);
        m.B(address + 0x428, team); m.B(address + 0x5d4, 2); m.F(address + 0xc0, y);
    }
    static void TestSensor(SparseMemory m, uint vehicle, uint data, uint component)
    {
        uint s = vehicle + SensorOffset; m.U(s, 0xb0000); m.F(s + 0x10, .1f); m.F(s + 0x14, 2);
        m.U(s + 0x24, 1); m.U(s + 0x28, 1); m.U(s + 0x30, data); m.U(s + 0x3c, component);
        m.Zero(component, 0x24); m.F(component + 0x18, 100); m.F(component + 0x1c, 100);
        m.Zero(data, 32); m.F(data + 4, 200); m.F(data + 0xc, 200); m.U(data + 0x10, RequiredFlags);
        m.U(data + 0x14, 200); m.B(data + 0x18, 2); m.F(data + 0x1c, 1);
    }
    static SparseMemory TestMemory()
    {
        SparseMemory m = new SparseMemory(); m.Zero(TestManager, 0x4100);
        m.U(0x714afc, 0x20000); m.U(0x2007c, 0x30000); m.F(TestManager + 0x80, 100);
        TestObject(m, TestPlayer, 100, 1, 0); TestObject(m, TestMate, 101, 1, 10); TestObject(m, TestEnemy, 200, 2, 200);
        m.U(TestEnemy + 0x604, TestPlayer); m.F(TestEnemy + 0x198, -10); m.B(0x746644, 2); m.B(0x746645, 1);
        TestSensor(m, TestPlayer, 0x70000, 0x90000); TestSensor(m, TestMate, 0x80000, 0xa0000);
        return m;
    }
    static Session TestSession()
    {
        Session session = new Session(); session.Parse("HA3", "[SEAIHA3] generation=1 event=begin mission=HA3 player=100 squad1=101 squad2= squad3=", 0);
        session.Parse("HA3", "[SEAIHA3] generation=1 event=mate slot=1 id=101 x=0 y=10 z=0", 1);
        return session;
    }
    static void Tick(SparseMemory m, float time, float elapsed)
    { m.F(TestManager + 0x80, time); m.F(TestPlayer + SensorOffset + 0x10, elapsed); m.F(TestMate + SensorOffset + 0x10, elapsed); }
    static void Assert(bool value, string message) { if (!value) throw new Exception(message); }
    static EngagementSensorSnapshot Warm(EngagementSensorSampler sampler, SparseMemory m, Session session)
    {
        Assert(sampler.Read(session, 1).Contacts.Count == 0, "first sample trusted");
        Tick(m, 100.9f, 1.0f); Assert(sampler.Read(session, 1.5).Contacts.Count == 0, "partial period trusted");
        Tick(m, 102.1f, .2f); return sampler.Read(session, 2);
    }
    static void Test(string name, Action action, ref int count) { action(); count++; Console.WriteLine("PASS sensor " + name); }

    const uint TestClientManager = 0xd0004, TestClientPlayer = 0xe0000, TestClientEnemy = 0xf0000;
    static void ClientObject(SparseMemory m, uint address, uint id, byte team, float y)
    {
        m.Zero(address, 0xb00); m.U(TestClientManager + 0xb0 + 4 * (id & 0xfff), address);
        m.U(address + 0x3c, id); m.U(address + 0x44, TestClientManager); m.U(address + 0x48, RequiredFlags);
        m.B(address + 0x428, team); m.B(address + 0x5d4, 2); m.F(address + 0xc0, y);
    }
    static void GhostPair(SparseMemory m, uint client, uint server, uint index, uint refs)
    {
        uint entry = 0x160000 + index * 32;
        m.U(client + 0x50, index); m.U(0x150000 + index * 32, client);
        m.U(entry + 8, server); m.U(entry + 0x1c, index);
        m.U(server + 0x58, 1); m.U(server + 0x5c, 1); m.U(server + 0x64, refs);
        m.U(refs, 0x140000); m.U(refs + 4, entry);
    }
    static SparseMemory RadarMemory()
    {
        SparseMemory m = TestMemory(); m.Zero(TestClientManager, 0x4100);
        m.U(0x20080, TestClientManager - 4); m.U(TestManager + 0x3c, 2048); m.U(TestClientManager + 0x3c, 2049);
        ClientObject(m, TestClientPlayer, 301, 1, 0); ClientObject(m, TestClientEnemy, 302, 2, 200);
        m.B(TestClientPlayer + 0x5d8, 1);
        ClientObject(m, 0x100000, 0x27c, 1, 0); m.U(0x100070, TestClientPlayer);
        ClientObject(m, 0x110000, 2048, 1, 0); TestObject(m, 0x120000, 2049, 1, 0);
        m.U(0x110000, 0x73c93c); m.U(0x120000, 0x73c93c);
        m.U(0x1109e0, 0x130000); m.U(0x1209e0, 0x140000); m.U(0x1209e8, 1);
        m.Zero(0x130000, 0xc0); m.Zero(0x140000, 0xc0);
        m.U(0x130000, 0x73cfb0); m.U(0x140000, 0x73cfb0);
        m.U(0x130044, TestClientManager); m.U(0x140044, TestManager);
        m.U(0x13004c, 0x110000); m.U(0x14004c, 0x120000);
        m.U(0x130074, 0x150000); m.U(0x140074, 0x160000);
        m.Zero(0x150000, 0x8000); m.Zero(0x160000, 0x8000);
        GhostPair(m, TestClientPlayer, TestPlayer, 3, 0x170000);
        GhostPair(m, TestClientEnemy, TestEnemy, 7, 0x170100);
        TestSensor(m, TestClientPlayer, 0x180000, 0x190000); m.U(0x180014, 302);
        m.U(TestMate + SensorOffset + 0x24, 0);
        m.F(TestClientManager + 0x80, 50);
        return m;
    }
    static void RadarTick(SparseMemory m, float time, float elapsed)
    {
        Tick(m, time + 50, .1f); // Server-player sensor deliberately never ticks.
        m.F(TestClientManager + 0x80, time); m.F(TestClientPlayer + SensorOffset + 0x10, elapsed);
    }
    static EngagementSensorSnapshot WarmRadar(EngagementSensorSampler sampler, SparseMemory m, Session s)
    {
        Assert(sampler.Read(s, 1).Contacts.Count == 0, "first radar sample trusted");
        RadarTick(m, 50.9f, 1); Assert(sampler.Read(s, 1.5).Contacts.Count == 0, "partial radar period trusted");
        RadarTick(m, 52.1f, .2f); return sampler.Read(s, 2);
    }

    public static int RunTests()
    {
        int passed = 0;
        Test("capacitor charge joins canonical roster and fails independently", delegate {
            SparseMemory m = TestMemory();
            m.U(TestMate + 0xa04, 0x1c0000); m.F(0x1c00bc, 1000);
            m.F(TestMate + 0xa24, 50); m.U(TestMate + 0xa34, 1);
            m.U(TestMate + 0xa58, 0x1d0000); m.F(TestMate + 0xa5c, .01f);
            m.F(TestMate + 0xac0, 1000); m.U(TestMate + 0xac4, 0x1c1000);
            m.U(TestMate + 0xac8, 0x1d0100); m.F(TestMate + 0xacc, .01f);
            foreach (uint p in new uint[] { 0x1d0000, 0x1d0100 })
            { m.Zero(p + 0x18, 9); m.F(p + 0x18, 100); m.F(p + 0x1c, 100); }
            EngagementSensorSnapshot row = Warm(new EngagementSensorSampler(m), m, TestSession());
            Assert(row.Capacitors.Count == 1 && row.Capacitors[0].Id == 101 && row.Capacitors[0].Slot == 1 &&
                Math.Abs(row.Capacitors[0].Charge - .05f) < .000001f && row.Capacitors[0].Ready && row.Contacts.Count == 1,
                "capacitor/roster integration");
            m.F(TestMate + 0xa24, Single.NaN); Tick(m, 100, .1f);
            row = Warm(new EngagementSensorSampler(m), m, TestSession());
            Assert(row.Capacitors.Count == 0 && row.Contacts.Count == 1 && row.Members.Count == 1 &&
                row.Diagnostics.Contains("101:capacitor_value_invalid"), "bad capacitor sample suppressed sensors");
        }, ref passed);
        Test("body health joins canonical roster without suppressing contacts", delegate {
            SparseMemory m = TestMemory();
            m.U(TestMate + 0x25c, 2); m.U(TestMate + 0x260, 2); m.U(TestMate + 0x268, 0x1a0000);
            m.U(0x1a0000, 0x1b0000); m.U(0x1a0004, 0x1b0100);
            m.Zero(0x1b0000, 0x24); m.Zero(0x1b0100, 0x24);
            m.U(0x1b0100, 1); m.F(0x1b0018, 100); m.F(0x1b001c, 20);
            m.F(0x1b0118, 100); m.F(0x1b011c, 100);
            EngagementSensorSnapshot row = Warm(new EngagementSensorSampler(m), m, TestSession());
            Assert(row.Health.Count == 1 && row.Health[0].Id == 101 && row.Health[0].Slot == 1 &&
                Math.Abs(row.Health[0].Core - .2f) < .00001f && row.Contacts.Count == 1, "health/roster integration");
            m.F(0x1b001c, Single.NaN);
            Tick(m, 100, .1f);
            row = Warm(new EngagementSensorSampler(m), m, TestSession());
            Assert(row.Health.Count == 0 && row.Contacts.Count == 1 && row.Members.Count == 1 &&
                row.Diagnostics.Contains("101:survival_structure_invalid"), "bad health suppressed valid sensors");
        }, ref passed);
        Test("real inline sensor union and native hostility", delegate {
            SparseMemory m = TestMemory(); Session s = TestSession(); EngagementSensorSnapshot row = Warm(new EngagementSensorSampler(m), m, s);
            Assert(row.Player.Id == 100 && row.Members.Count == 1 && row.Contacts.Count == 1, "roster/union mismatch");
            EngagementSensorContact c = row.Contacts[0]; Assert(c.Hostile && c.TargetId == 100 && c.SensedBy.Count == 2 && c.Velocity[1] == -10, "contact fields wrong");
            Assert(Math.Abs(c.ObservedGameTime - 101.9f) < .001 && c.IdentityToken > 0, "freshness/identity missing");
        }, ref passed);
        Test("period wait and timer progress required", delegate {
            SparseMemory m = TestMemory(); EngagementSensorSampler sampler = new EngagementSensorSampler(m); Session s = TestSession(); sampler.Read(s, 1);
            Tick(m, 100.5f, .6f); Assert(sampler.Read(s, 1.5).Contacts.Count == 0, "less than period trusted");
            Tick(m, 102.1f, .2f); Assert(sampler.Read(s, 2).Contacts.Count == 1, "full-period progress rejected");
        }, ref passed);
        Test("frozen timer expires despite fresh reads", delegate {
            SparseMemory m = TestMemory(); EngagementSensorSampler sampler = new EngagementSensorSampler(m); Session s = TestSession(); Warm(sampler, m, s);
            Tick(m, 103.1f, .2f); sampler.Read(s, 2.5); Tick(m, 104.1f, .2f); sampler.Read(s, 3);
            Tick(m, 105.2f, .2f); Assert(sampler.Read(s, 3.5).Contacts.Count == 0, "frozen list admitted");
        }, ref passed);
        Test("different teams are not automatically hostile", delegate {
            SparseMemory m = TestMemory(); m.B(0x746644, 0); EngagementSensorSnapshot row = Warm(new EngagementSensorSampler(m), m, TestSession());
            Assert(row.Contacts.Count == 1 && !row.Contacts[0].Hostile, "team inequality treated as hostility");
        }, ref passed);
        Test("unused AI scratch score does not hide distant sensor contacts", delegate {
            SparseMemory m = TestMemory(); m.F(0x7001c, Single.NaN); m.F(0x8001c, Single.PositiveInfinity);
            EngagementSensorSnapshot row = Warm(new EngagementSensorSampler(m), m, TestSession());
            Assert(row.Contacts.Count == 1 && row.Contacts[0].SensedBy.Count == 2, "uninitialized scratch score rejected genuine blip");
        }, ref passed);
        Test("only listed visible live targetable vehicles resolved", delegate {
            foreach (uint field in new uint[] { 0x48, 0x10, 0x5d4 }) {
                SparseMemory m = TestMemory(); m.U(TestEnemy + field, field == 0x10 ? 1u : 0u);
                Assert(Warm(new EngagementSensorSampler(m), m, TestSession()).Contacts.Count == 0, "ineligible contact accepted");
            }
            SparseMemory clean = TestMemory(); TestObject(clean, 0xc0000, 201, 2, 50);
            Assert(Warm(new EngagementSensorSampler(clean), clean, TestSession()).Contacts.Count == 1, "unlisted world object discovered");
        }, ref passed);
        Test("one damaged sensor does not hide another valid observer", delegate {
            SparseMemory m = TestMemory(); m.F(0x9001c, 99); EngagementSensorSnapshot row = Warm(new EngagementSensorSampler(m), m, TestSession());
            Assert(row.Contacts.Count == 1 && row.Contacts[0].SensedBy.Count == 1 && row.Contacts[0].SensedBy[0] == 101, "damaged sensor trusted or other observer lost");
        }, ref passed);
        Test("disabled and invalid-period sensors excluded", delegate {
            SparseMemory m = TestMemory(); m.B(0x90020, 1); m.F(TestMate + SensorOffset + 0x14, 3.1f);
            Assert(Warm(new EngagementSensorSampler(m), m, TestSession()).Contacts.Count == 0, "disabled/slow sensor trusted");
        }, ref passed);
        Test("stale or uncalibrated mate cannot contribute", delegate {
            SparseMemory m = TestMemory(); m.F(0x9001c, 99); Session s = TestSession(); s.Slots[1].ScriptPosition[1] = 1000;
            Assert(Warm(new EngagementSensorSampler(m), m, s).Contacts.Count == 0, "uncalibrated mate admitted");
            s = TestSession(); EngagementSensorSampler sampler = new EngagementSensorSampler(m); sampler.Read(s, 1); Tick(m, 102.1f, .2f);
            Assert(sampler.Read(s, 7).Contacts.Count == 0, "stale heartbeat admitted");
        }, ref passed);
        Test("vector bounds and torn header fail per observer", delegate {
            SparseMemory m = TestMemory(); m.U(TestPlayer + SensorOffset + 0x24, 257); m.U(TestMate + SensorOffset + 0x28, 0);
            Assert(Warm(new EngagementSensorSampler(m), m, TestSession()).Contacts.Count == 0, "invalid vector admitted");
            m = TestMemory(); int reads = 0; m.BeforeRead = delegate(uint address) { if (address == TestPlayer + SensorOffset && ++reads == 2) m.U(address + 0x1c, 1); };
            EngagementSensorSnapshot row = Warm(new EngagementSensorSampler(m), m, TestSession());
            Assert(row.Contacts.Count == 1 && row.Contacts[0].SensedBy.Count == 1, "torn observer trusted");
        }, ref passed);
        Test("torn vector data rejected", delegate {
            SparseMemory m = TestMemory(); int reads = 0; m.BeforeRead = delegate(uint address) { if (address == 0x70000 && ++reads == 2) m.F(address + 4, 201); };
            EngagementSensorSnapshot row = Warm(new EngagementSensorSampler(m), m, TestSession());
            Assert(row.Contacts.Count == 1 && row.Contacts[0].SensedBy.Count == 1, "torn blips trusted");
        }, ref passed);
        Test("native object identity changing during read rejected", delegate {
            SparseMemory m = TestMemory(); Session s = TestSession(); EngagementSensorSampler sampler = new EngagementSensorSampler(m);
            Warm(sampler, m, s); int reads = 0;
            m.BeforeRead = delegate(uint address) { if (address == TestEnemy + 0x3c && ++reads == 2) m.U(address, 201); };
            Tick(m, 102.2f, .3f); Assert(sampler.Read(s, 2.1).Contacts.Count == 0, "torn live identity trusted");
        }, ref passed);
        Test("progress without observed timer wrap never trusted", delegate {
            SparseMemory m = TestMemory(); Session s = TestSession(); EngagementSensorSampler sampler = new EngagementSensorSampler(m);
            sampler.Read(s, 1); Tick(m, 101, .2f); sampler.Read(s, 1.5); Tick(m, 102.1f, .3f);
            Assert(sampler.Read(s, 2).Contacts.Count == 0, "period elapsed without observed native wrap trusted");
        }, ref passed);
        Test("brief contact loss retains identity but publishes no stale contact", delegate {
            SparseMemory m = TestMemory(); Session s = TestSession(); EngagementSensorSampler sampler = new EngagementSensorSampler(m);
            uint first = Warm(sampler, m, s).Contacts[0].IdentityToken;
            m.U(TestPlayer + SensorOffset + 0x24, 0); m.U(TestMate + SensorOffset + 0x24, 0); Tick(m, 102.2f, .3f);
            Assert(sampler.Read(s, 2.1).Contacts.Count == 0, "empty sensor retained contact");
            m.U(TestPlayer + SensorOffset + 0x24, 1); m.U(TestMate + SensorOffset + 0x24, 1); Tick(m, 102.3f, .4f);
            Assert(sampler.Read(s, 2.2).Contacts[0].IdentityToken == first, "brief sensor dropout changed identity");
        }, ref passed);
        Test("long contact loss retains identity without publishing absent contacts", delegate {
            SparseMemory m = TestMemory(); Session s = TestSession(); EngagementSensorSampler sampler = new EngagementSensorSampler(m);
            uint first = Warm(sampler, m, s).Contacts[0].IdentityToken;
            m.U(TestPlayer + SensorOffset + 0x24, 0); m.U(TestMate + SensorOffset + 0x24, 0);
            for (int i = 0; i < 4; i++)
            {
                Tick(m, 102.2f + i, i % 2 == 0 ? .3f : 1.3f);
                Assert(sampler.Read(s, 2.1 + i * .1).Contacts.Count == 0, "cached contact published during loss");
            }
            m.U(TestPlayer + SensorOffset + 0x24, 1); m.U(TestMate + SensorOffset + 0x24, 1); Tick(m, 105.3f, 1.4f);
            Assert(sampler.Read(s, 2.5).Contacts[0].IdentityToken == first, "long absence revoked identity");
        }, ref passed);
        Test("recorded enemy death cannot regain approval through stale sensor entry", delegate {
            SparseMemory m = TestMemory(); Session s = TestSession(); EngagementSensorSampler sampler = new EngagementSensorSampler(m);
            Warm(sampler, m, s);
            s.Parse(s.Mission, "[SEAI" + s.Mission + "] generation=" + s.Generation + " event=destroyed subject=200", 2.1);
            Tick(m, 102.2f, .3f);
            Assert(sampler.Read(s, 2.2).Contacts.Count == 0, "destroyed enemy reappeared");
            s.Clear(); Assert(s.Destroyed.Count == 0, "death leaked across mission reset");
        }, ref passed);
        Test("transient torn snapshots retain validated clocks and identity only", delegate {
            SparseMemory m = TestMemory(); Session s = TestSession(); EngagementSensorSampler sampler = new EngagementSensorSampler(m);
            uint first = Warm(sampler, m, s).Contacts[0].IdentityToken;
            int playerReads = 0, mateReads = 0;
            m.BeforeRead = delegate(uint address) {
                if (address == 0x70000 && ++playerReads == 2) m.F(address + 4, 201);
                if (address == 0x80000 && ++mateReads == 2) m.F(address + 4, 201);
            };
            Tick(m, 102.2f, .3f); Assert(sampler.Read(s, 2.1).Contacts.Count == 0, "torn read published stale contacts");
            m.BeforeRead = null; Tick(m, 102.3f, .4f);
            EngagementSensorSnapshot next = sampler.Read(s, 2.2);
            Assert(next.Contacts.Count == 1 && next.Contacts[0].IdentityToken == first && next.Contacts[0].SensedBy.Count == 2,
                "transient read tear reset clock qualification or contact identity");
        }, ref passed);
        Test("same-ID replacement and session reset invalidate tokens", delegate {
            SparseMemory m = TestMemory(); Session s = TestSession(); EngagementSensorSampler sampler = new EngagementSensorSampler(m);
            uint first = Warm(sampler, m, s).Contacts[0].IdentityToken;
            TestObject(m, 0xc0000, 200, 2, 200); Tick(m, 102.2f, .3f);
            Assert(sampler.Read(s, 2.1).Contacts[0].IdentityToken != first, "replacement pointer inherited token");
            Session newSession = TestSession(); Assert(sampler.Read(newSession, 2.2).Contacts.Count == 0, "new session bypassed warmup");
        }, ref passed);
        Test("unrelated enemy target is not followed", delegate {
            SparseMemory m = TestMemory(); m.U(TestEnemy + 0x604, 0xdeadbeef);
            Assert(Warm(new EngagementSensorSampler(m), m, TestSession()).Contacts[0].TargetId == 0, "unrelated target followed");
        }, ref passed);
        Test("inactive session and backwards game clock clear trust", delegate {
            SparseMemory m = TestMemory(); Session s = TestSession(); EngagementSensorSampler sampler = new EngagementSensorSampler(m);
            Warm(sampler, m, s); Tick(m, 50, .1f); Assert(sampler.Read(s, 2.1).Contacts.Count == 0, "clock reset inherited sensor trust");
            s.Clear(); bool rejected = false;
            try { sampler.Read(s, 2.2); } catch (ReadFailure error) { rejected = error.Message == "sensor_session_inactive"; }
            Assert(rejected, "inactive session admitted");
        }, ref passed);
        Test("player radar maps different client IDs with frozen server sensor", delegate {
            SparseMemory m = RadarMemory();
            // A coincidentally matching SERVER ID is an unrelated vehicle.
            TestObject(m, 0x1a0000, 302, 2, 400);
            EngagementSensorSnapshot row = WarmRadar(new EngagementSensorSampler(m), m, TestSession());
            Assert(row.Contacts.Count == 1, "radar-only enemy missing: " + String.Join(",", row.Diagnostics.ToArray()));
            EngagementSensorContact c = row.Contacts[0];
            Assert(c.Id == 200 && c.Pointer == TestEnemy && c.TargetId == 100 && c.Hostile
                && c.SensedBy.Count == 1 && c.SensedBy[0] == 100 && c.DetectionSources.Contains("player_radar"), "wrong radar identity/source");
        }, ref passed);
        Test("radar and squad sightings deduplicate canonical identity", delegate {
            SparseMemory m = RadarMemory(); m.U(TestMate + SensorOffset + 0x24, 1);
            EngagementSensorSampler sampler = new EngagementSensorSampler(m); Session s = TestSession(); sampler.Read(s, 1);
            RadarTick(m, 50.9f, 1); m.F(TestMate + SensorOffset + 0x10, 1); sampler.Read(s, 1.5);
            RadarTick(m, 52.1f, .2f); m.F(TestMate + SensorOffset + 0x10, .2f);
            EngagementSensorSnapshot row = sampler.Read(s, 2);
            Assert(row.Contacts.Count == 1 && row.Contacts[0].SensedBy.Count == 2
                && row.Contacts[0].DetectionSources.Contains("player_radar") && row.Contacts[0].DetectionSources.Contains("squad_sensor"), "radar/squad union wrong");
        }, ref passed);
        Test("radar requires paired connection and exact controlled player", delegate {
            foreach (uint address in new uint[] { 0x13004c, 0x140044, 0x1109e8, 0x100070,
                TestClientPlayer + 0x5d8, 0x160068, 0x170000 })
            {
                SparseMemory m = RadarMemory(); m.U(address, address == 0x1109e8 ? 2u : 0u);
                Assert(WarmRadar(new EngagementSensorSampler(m), m, TestSession()).Contacts.Count == 0, "bad radar context admitted " + address.ToString("x"));
            }
        }, ref passed);
        Test("unavailable radar preserves valid squad sensor feed", delegate {
            SparseMemory m = RadarMemory(); m.U(TestMate + SensorOffset + 0x24, 1); m.U(0x13004c, 0);
            EngagementSensorSampler sampler = new EngagementSensorSampler(m); Session s = TestSession(); sampler.Read(s, 1);
            RadarTick(m, 50.9f, 1); m.F(TestMate + SensorOffset + 0x10, 1); sampler.Read(s, 1.5);
            RadarTick(m, 52.1f, .2f); m.F(TestMate + SensorOffset + 0x10, .2f);
            EngagementSensorSnapshot row = sampler.Read(s, 2);
            Assert(row.Contacts.Count == 1 && row.Contacts[0].SensedBy.Count == 1
                && row.Contacts[0].SensedBy[0] == 101 && row.PlayerRadarStatus == "unavailable", "radar failure suppressed squad feed");
        }, ref passed);
        Test("radar rejects stale invalid and unpaired ghost entries", delegate {
            foreach (uint address in new uint[] { TestClientEnemy + 0x50, 0x1500e0, 0x1600f0, 0x1600fc, 0x170104 })
            {
                SparseMemory m = RadarMemory(); m.U(address, address == TestClientEnemy + 0x50 ? 1024u : address == 0x1600f0 ? 8u : 0u);
                Assert(WarmRadar(new EngagementSensorSampler(m), m, TestSession()).Contacts.Count == 0, "invalid ghost admitted " + address.ToString("x"));
            }
        }, ref passed);
        Test("radar does not enumerate unlisted ghosts", delegate {
            SparseMemory m = RadarMemory(); m.U(TestClientPlayer + SensorOffset + 0x24, 0);
            Assert(WarmRadar(new EngagementSensorSampler(m), m, TestSession()).Contacts.Count == 0, "unlisted ghost discovered");
        }, ref passed);
        Test("radar visibility does not imply targeting or hostility", delegate {
            SparseMemory m = RadarMemory(); m.U(TestEnemy + 0x604, 0xdeadbeef); m.B(0x746644, 0);
            EngagementSensorSnapshot row = WarmRadar(new EngagementSensorSampler(m), m, TestSession());
            Assert(row.Contacts.Count == 1 && row.Contacts[0].TargetId == 0 && !row.Contacts[0].Hostile, "radar invented threat");
        }, ref passed);
        Test("radar damaged sensor excluded", delegate {
            SparseMemory m = RadarMemory(); m.F(0x19001c, 99);
            Assert(WarmRadar(new EngagementSensorSampler(m), m, TestSession()).Contacts.Count == 0, "damaged radar admitted");
        }, ref passed);
        Test("radar client timer freezing and rewinding clear trust", delegate {
            SparseMemory m = RadarMemory(); Session s = TestSession(); EngagementSensorSampler sampler = new EngagementSensorSampler(m);
            WarmRadar(sampler, m, s);
            for (int i = 1; i <= 3; i++) { RadarTick(m, 52.1f + i, .2f); sampler.Read(s, 2 + i * .1); }
            RadarTick(m, 55.2f, .2f); Assert(sampler.Read(s, 2.4).Contacts.Count == 0, "frozen radar trusted");
            m.F(TestClientManager + 0x80, 10); Assert(sampler.Read(s, 2.5).Contacts.Count == 0, "rewound radar trusted");
        }, ref passed);
        Test("radar torn ghost mapping cannot publish contact", delegate {
            SparseMemory m = RadarMemory(); Session s = TestSession(); EngagementSensorSampler sampler = new EngagementSensorSampler(m);
            WarmRadar(sampler, m, s); int reads = 0;
            m.BeforeRead = delegate(uint address) { if (address == 0x1600e8 && ++reads == 2) m.U(address, TestPlayer); };
            RadarTick(m, 52.2f, .3f); Assert(sampler.Read(s, 2.1).Contacts.Count == 0, "torn mapping published");
        }, ref passed);
        Test("radar torn sensor list cannot publish contact", delegate {
            SparseMemory m = RadarMemory(); Session s = TestSession(); EngagementSensorSampler sampler = new EngagementSensorSampler(m);
            WarmRadar(sampler, m, s); int reads = 0;
            m.BeforeRead = delegate(uint address) { if (address == 0x180000 && ++reads == 2) m.F(address + 4, 201); };
            RadarTick(m, 52.2f, .3f); Assert(sampler.Read(s, 2.1).Contacts.Count == 0, "torn radar data published");
        }, ref passed);
        Test("radar loss and reacquisition preserve identity without cached contacts", delegate {
            SparseMemory m = RadarMemory(); Session s = TestSession(); EngagementSensorSampler sampler = new EngagementSensorSampler(m);
            uint token = WarmRadar(sampler, m, s).Contacts[0].IdentityToken;
            m.U(TestClientPlayer + SensorOffset + 0x24, 0); RadarTick(m, 52.2f, .3f);
            Assert(sampler.Read(s, 2.1).Contacts.Count == 0, "cached radar contact published");
            m.U(TestClientPlayer + SensorOffset + 0x24, 1); RadarTick(m, 52.3f, .4f);
            Assert(sampler.Read(s, 2.2).Contacts[0].IdentityToken == token, "radar dropout changed permission identity");
        }, ref passed);
        Test("dead entry does not hide surviving squad detections or restart warmup", delegate {
            SparseMemory m = TestMemory(); Session s = TestSession(); EngagementSensorSampler sampler = new EngagementSensorSampler(m);
            TestObject(m, 0xc0000, 201, 2, 300); m.U(0xc0604, TestPlayer);
            foreach (uint vehicle in new uint[] { TestPlayer, TestMate })
            {
                uint data = vehicle == TestPlayer ? 0x70000u : 0x80000u;
                m.U(vehicle + SensorOffset + 0x24, 2); m.U(vehicle + SensorOffset + 0x28, 2);
                m.Zero(data + 32, 32); m.F(data + 36, 300); m.F(data + 44, 300);
                m.U(data + 48, RequiredFlags); m.U(data + 52, 201); m.B(data + 56, 2);
            }
            EngagementSensorSnapshot first = Warm(sampler, m, s); Assert(first.Contacts.Count == 2, "two contact setup failed");
            uint token = first.Contacts[1].IdentityToken;
            m.U(TestEnemy + 0x10, 1); Tick(m, 102.2f, .3f);
            EngagementSensorSnapshot next = sampler.Read(s, 2.1);
            Assert(next.Contacts.Count == 1 && next.Contacts[0].Id == 201 && next.Contacts[0].IdentityToken == token
                && next.Contacts[0].SensedBy.Count == 2, "dead enemy reset surviving sensor contact");
            s.Destroyed.Add(200); m.U(TestManager + 0xb0 + 4 * 200, 0); Tick(m, 102.3f, .4f);
            Assert(sampler.Read(s, 2.2).Contacts.Count == 1, "recorded destroyed ID required stale object resolution");
        }, ref passed);
        Test("dead radar entry does not erase live mapped enemy", delegate {
            SparseMemory m = RadarMemory(); Session s = TestSession(); EngagementSensorSampler sampler = new EngagementSensorSampler(m);
            TestObject(m, 0x1a0000, 201, 2, 300); m.U(0x1a0604, TestPlayer);
            ClientObject(m, 0x1b0000, 303, 2, 300); GhostPair(m, 0x1b0000, 0x1a0000, 8, 0x170200);
            m.U(TestClientPlayer + SensorOffset + 0x24, 2); m.U(TestClientPlayer + SensorOffset + 0x28, 2);
            m.Zero(0x180020, 32); m.F(0x180024, 300); m.F(0x18002c, 300);
            m.U(0x180030, RequiredFlags); m.U(0x180034, 303); m.B(0x180038, 2);
            EngagementSensorSnapshot first = WarmRadar(sampler, m, s); Assert(first.Contacts.Count == 2, "two radar contacts missing");
            uint token = first.Contacts[1].IdentityToken;
            m.U(TestEnemy + 0x10, 1); RadarTick(m, 52.2f, .3f);
            EngagementSensorSnapshot next = sampler.Read(s, 2.1);
            Assert(next.PlayerRadarStatus == "ready" && next.Contacts.Count == 1 && next.Contacts[0].Id == 201
                && next.Contacts[0].IdentityToken == token, "radar enemy death reset whole source");
        }, ref passed);
        Console.WriteLine("SENSOR SELF-TEST: " + passed + " passed; synthetic memory only.");
        return passed;
    }
}
