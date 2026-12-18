// User-operated read-only sensor bridge. --self-test never enumerates processes.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

internal sealed class EngagementPing
{
    public string Mission, Generation, Challenge;
    public uint Controller, Cleanup, Tick, Epoch, Request, Slot;
    public double Received;
    static readonly Regex Fields = new Regex(@"generation=(\d+).*action=engagement_ping controller=(\d+) cleanup=(\d+) tick=(\d+) epoch=(\d+) request=(\d+) slot=(\d+) challenge=(.+)$");
    public static EngagementPing Parse(string mission, string line, double now)
    {
        if (!HumanCampaign.Supported(mission)) return null;
        if (!line.Contains("[SEAI" + mission + "]")) return null;
        Match match = Fields.Match(line);
        if (!match.Success || !Regex.IsMatch(match.Groups[8].Value.Trim(), @"^[A-Za-z0-9 :/.,_+\-]{1,120}$")) return null;
        uint controller, cleanup, tick, epoch, request, slot;
        if (!UInt32.TryParse(match.Groups[2].Value, out controller) || controller == 0 || controller > 10000000
            || !UInt32.TryParse(match.Groups[3].Value, out cleanup) || cleanup == 0 || cleanup > 0x7fffffff
            || !UInt32.TryParse(match.Groups[4].Value, out tick) || tick > 10000000
            || !UInt32.TryParse(match.Groups[5].Value, out epoch) || epoch == 0 || epoch > 10000000
            || !UInt32.TryParse(match.Groups[6].Value, out request) || request == 0 || request > 10000000
            || !UInt32.TryParse(match.Groups[7].Value, out slot) || slot == 0 || slot > EngagementProgram.MailboxSlots) return null;
        return new EngagementPing { Mission = mission, Generation = match.Groups[1].Value,
            Controller = controller, Cleanup = cleanup, Tick = tick, Epoch = epoch, Request = request, Slot = slot,
            Challenge = match.Groups[8].Value.Trim(), Received = now };
    }
    public bool Fresh(Session session, double now)
    {
        return session.Active && session.Mission == Mission && session.Generation == Generation
            && now >= Received && now - Received <= 2;
    }
}

internal static class EngagementProgram
{
    static string GameDirectory(string project)
    {
#if PUBLIC_RELEASE
        return Directory.GetParent(project).FullName;
#else
        return Path.GetFullPath(Path.Combine(project, "../../work/starsiege-ai/dev-game"));
#endif
    }
    const string OriginalHash = "59f6d94e38d3e8a98598bea2714aec06127aa253635613d1001dcd18a69b2e37";
    internal const uint MailboxSlots = 32;
    internal const int MailboxBytes = 16384;
    internal static string MailboxName(EngagementPing ping)
    {
        if (ping.Slot == 0 || ping.Slot > MailboxSlots) throw new ReadFailure("bridge_slot_invalid");
        return "seai-engagement-ring-" + ping.Slot.ToString(CultureInfo.InvariantCulture) + ".cs";
    }
    internal static string PadMailbox(string text)
    {
        // Fixed bytes preserve the pre-indexed loose-resource size. ASCII only.
        if (Encoding.UTF8.GetByteCount(text) != text.Length || text.Length + 4 > MailboxBytes)
            throw new ReadFailure("bridge_frame_size");
        StringBuilder padded = new StringBuilder(text, MailboxBytes);
        // Keep comment lines short for the legacy script scanner as well.
        while (MailboxBytes - padded.Length > 132)
            padded.Append("//" + new string(' ', 124) + "\r\n");
        padded.Append("//" + new string(' ', MailboxBytes - padded.Length - 4) + "\r\n");
        return padded.ToString();
    }
    static int PrepareMailboxes()
    {
        string project = Directory.GetParent(AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).FullName;
        string lab = GameDirectory(project);
        string empty = PadMailbox("// No response published for this request.\r\n");
        Stopwatch elapsed = Stopwatch.StartNew();
        double nextProgress = 2;
        uint reset = 0;
        Console.WriteLine("Preparing sensor test data: 0 / 32. Please leave this window open.");
        for (uint request = 1; request <= MailboxSlots; request++)
        {
            if (PrepareMailbox(Path.Combine(lab, MailboxName(new EngagementPing { Slot = request })), empty)) reset++;
            if (request % 512 == 0 || elapsed.Elapsed.TotalSeconds >= nextProgress)
            {
                Console.WriteLine("Preparing sensor test data: {0} / {1} ({2:0}s)", request, MailboxSlots, elapsed.Elapsed.TotalSeconds);
                nextProgress = elapsed.Elapsed.TotalSeconds + 2;
            }
        }
        Console.WriteLine("Sensor test data ready: {0} already prepared, {1} reset or created. No game process accessed.", MailboxSlots - reset, reset);
        return 0;
    }
    internal static bool PrepareMailbox(string path, string empty)
    {
        // Verify exact contents and byte size before skipping. Old observations
        // must still be reset, even when their length matches the empty slot.
        if (File.Exists(path) && new FileInfo(path).Length == MailboxBytes
            && String.Equals(File.ReadAllText(path), empty, StringComparison.Ordinal))
        {
            string temporary = path + ".observer-tmp";
            if (File.Exists(temporary)) File.Delete(temporary);
            return false;
        }
        Atomic(path, empty);
        return true;
    }
    static string N(float value)
    {
        if (Single.IsNaN(value) || Single.IsInfinity(value) || Math.Abs(value) > 10000000) throw new ReadFailure("bridge_invalid_float");
        return value.ToString("0.######", CultureInfo.InvariantCulture);
    }
    internal static string Frame(EngagementPing ping, EngagementSensorSnapshot snapshot, uint sequence)
    {
        if (sequence == 0 || sequence > 10000000) throw new ReadFailure("bridge_sequence_exhausted");
        string prefix = HumanCampaign.Controller(ping.Mission) + "Engage";
        StringBuilder text = new StringBuilder("// Fresh sensor observations only; no direct orders.\r\n");
        text.AppendFormat(CultureInfo.InvariantCulture, "{0}::beginMailboxFrame({1},{2},{3},{4},\"{5}\",{6});\r\n", prefix,
            ping.Controller, ping.Cleanup, sequence, ping.Tick, ping.Challenge, ping.Request);
        List<EngagementSensorContact> contacts = new List<EngagementSensorContact>(snapshot.Contacts);
        contacts.Sort(delegate(EngagementSensorContact a, EngagementSensorContact b) { return a.Id.CompareTo(b.Id); });
        int count = 0;
        foreach (EngagementSensorContact contact in contacts)
        {
            if (!contact.Hostile || contact.IdentityToken == 0 || contact.IdentityToken > 10000000) continue;
            if (count++ == 64) break;
            text.AppendFormat(CultureInfo.InvariantCulture, "{0}::contact({1},{2},{3},{4},{5},{6},{7},{8},{9},{10});\r\n",
                prefix, sequence, contact.Id, contact.IdentityToken, contact.TargetId,
                N(contact.Position[0]), N(contact.Position[1]), N(contact.Position[2]),
                N(contact.Velocity[0]), N(contact.Velocity[1]), N(contact.Velocity[2]));
        }
        string survival = HumanCampaign.Controller(ping.Mission) + "Survival";
        HashSet<int> healthSlots = new HashSet<int>();
        foreach (SurvivalHealthSample health in snapshot.Health)
        {
            if (health.Slot < 1 || health.Slot > 3 || health.Id == 0 || !healthSlots.Add(health.Slot))
                throw new ReadFailure("bridge_health_identity_invalid");
            if (Single.IsNaN(health.Structure) || Single.IsNaN(health.Core) || health.Structure < 0 ||
                health.Structure > 1 || health.Core < 0 || health.Core > 1) throw new ReadFailure("bridge_health_invalid");
            text.AppendFormat(CultureInfo.InvariantCulture, "{0}::observe({1},{2},{3},{4},{5});\r\n",
                survival, sequence, health.Slot, health.Id, N(health.Structure), N(health.Core));
        }
        HashSet<int> capacitorSlots = new HashSet<int>();
        foreach (ShieldCapacitorSample capacitor in snapshot.Capacitors)
        {
            if (capacitor.Slot < 1 || capacitor.Slot > 3 || capacitor.Id == 0 || !capacitorSlots.Add(capacitor.Slot) ||
                Single.IsNaN(capacitor.Charge) || capacitor.Charge < 0 || capacitor.Charge > 1)
                throw new ReadFailure("bridge_capacitor_invalid");
            text.AppendFormat(CultureInfo.InvariantCulture, "{0}Shield::observeCapacitor({1},{2},{3},{4},{5});\r\n",
                HumanCampaign.Controller(ping.Mission), sequence, capacitor.Slot, capacitor.Id,
                N(capacitor.Charge), capacitor.Ready ? 1 : 0);
        }
        text.AppendFormat(CultureInfo.InvariantCulture, "{0}::endFrame({1});\r\n", prefix, sequence);
        return PadMailbox(text.ToString());
    }
    static void Atomic(string path, string text)
    {
        string temporary = path + ".observer-tmp";
        try
        {
            File.WriteAllText(temporary, text, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    static uint ManifestNumber(Dictionary<string, object> manifest, string key)
    {
        object value;
        if (!manifest.TryGetValue(key, out value) || !(value is int || value is long)) throw new ReadFailure("engagement_manifest_number");
        return Convert.ToUInt32(value, CultureInfo.InvariantCulture);
    }
    static Dictionary<string, object> ConsentStats(Reader reader, uint address)
    {
        byte[] data = reader.Bytes(address, 32);
        uint sequence = BitConverter.ToUInt32(data, 8);
        if (BitConverter.ToUInt32(data, 0) != 0x53454145 || BitConverter.ToUInt32(data, 4) != 1
            || (sequence & 1) != 0 || reader.U(address + 8) != sequence) throw new ReadFailure("consent_stats_busy_or_invalid");
        return Program.Row("event", "consent_stats", "sequence", sequence,
            "evaluations", BitConverter.ToUInt32(data, 12), "denied", BitConverter.ToUInt32(data, 16),
            "approved", BitConverter.ToUInt32(data, 20), "last_slot", BitConverter.ToUInt32(data, 24),
            "last_target", BitConverter.ToUInt32(data, 28));
    }
    static Dictionary<string, object> PositionStats(Reader reader, uint address)
    {
        byte[] data = reader.Bytes(address, 128);
        uint sequence = BitConverter.ToUInt32(data, 8);
        if (BitConverter.ToUInt32(data, 0) != 0x53454150 || BitConverter.ToUInt32(data, 4) != 1
            || (sequence & 1) != 0 || reader.U(address + 8) != sequence) throw new ReadFailure("position_stats_busy_or_invalid");
        List<object> slots = new List<object>();
        for (int i = 0; i < 3; i++)
        {
            int at = 32 + i * 32;
            float range = BitConverter.ToSingle(data, at + 28);
            if (Single.IsNaN(range) || Single.IsInfinity(range) || range < 0 || range > 10000000)
                throw new ReadFailure("position_stats_invalid_range");
            slots.Add(Program.Row("slot", i + 1, "id", BitConverter.ToUInt32(data, at),
                "target", BitConverter.ToUInt32(data, at + 4), "held", BitConverter.ToUInt32(data, at + 8),
                "released", BitConverter.ToUInt32(data, at + 12), "active", BitConverter.ToUInt32(data, at + 16),
                "reason", BitConverter.ToUInt32(data, at + 20), "stock_mode", BitConverter.ToUInt32(data, at + 24), "range", range));
        }
        return Program.Row("event", "position_stats", "sequence", sequence,
            "evaluations", BitConverter.ToUInt32(data, 12), "held", BitConverter.ToUInt32(data, 16),
            "released", BitConverter.ToUInt32(data, 20), "last_slot", BitConverter.ToUInt32(data, 24),
            "last_reason", BitConverter.ToUInt32(data, 28), "slots", slots,
            "note", "Movement evaluations and requested native strategy; not proof of movement or shots.");
    }
    static Dictionary<string, object> AimStats(Reader reader, uint address)
    {
        byte[] data = reader.Bytes(address, 104); uint sequence = BitConverter.ToUInt32(data, 8);
        if (BitConverter.ToUInt32(data, 0) != 0x53454141 || BitConverter.ToUInt32(data, 4) != 1
            || (sequence & 1) != 0 || reader.U(address + 8) != sequence) throw new ReadFailure("aim_stats_busy_or_invalid");
        List<object> slots = new List<object>();
        for (int i = 0; i < 3; i++)
        {
            int at = 32 + i * 24, part = BitConverter.ToInt32(data, at + 8);
            if (part < -1 || part > 50) throw new ReadFailure("aim_stats_invalid_part");
            slots.Add(Program.Row("slot", i + 1, "vehicle", BitConverter.ToUInt32(data, at),
                "target", BitConverter.ToUInt32(data, at + 4), "part", part,
                "evaluations", BitConverter.ToUInt32(data, at + 12), "precision", BitConverter.ToUInt32(data, at + 16),
                "weak_component", BitConverter.ToUInt32(data, at + 20)));
        }
        return Program.Row("event", "precision_aim_stats", "sequence", sequence,
            "evaluations", BitConverter.ToUInt32(data, 12), "precision", BitConverter.ToUInt32(data, 16),
            "weak_component", BitConverter.ToUInt32(data, 20), "slots", slots,
            "note", "Native aim evaluations and requested body parts; not confirmed shots or hits.");
    }
    static int Watch(string token)
    {
        string project = Directory.GetParent(AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).FullName;
        string lab = GameDirectory(project);
        string executable = Path.Combine(lab, "Starsiege_SensorAI.exe");
        Dictionary<string, object> manifest = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(
            File.ReadAllText(Path.Combine(project, "docs/engagement-gate-install.json")));
        if (manifest == null || !manifest.ContainsKey("installed_path")
            || !String.Equals(Path.GetFullPath((string)manifest["installed_path"]), executable, StringComparison.OrdinalIgnoreCase)
            || (string)manifest["original_sha256"] != OriginalHash || ManifestNumber(manifest, "image_base") != 0x400000
            || ManifestNumber(manifest, "schema") != 1) throw new ReadFailure("engagement_manifest_identity");
        string hash = (string)manifest["output_sha256"];
        if (!Regex.IsMatch(hash, "^[a-f0-9]{64}$")) throw new ReadFailure("engagement_manifest_hash");
        Dictionary<string, object> symbols = (Dictionary<string, object>)manifest["symbols"];
        Dictionary<string, object> section = (Dictionary<string, object>)manifest["new_section"];
        uint start = ManifestNumber(section, "va"), size = ManifestNumber(section, "virtual_size");
        uint consent = ManifestNumber(symbols, "_g_seai_engagement"), missile = ManifestNumber(symbols, "_g_seai_gate");
        uint position = ManifestNumber(symbols, "_g_seai_position");
        uint aim = ManifestNumber(symbols, "_g_seai_aim");
        if (start != 0x8c1000 || size == 0 || size > 0x100000 || consent < start || missile < start
            || position < start || (ulong)position + 128 > (ulong)start + size
            || aim < start || (ulong)aim + 104 > (ulong)start + size
            || (ulong)consent + 32 > (ulong)start + size || (ulong)missile + 224 > (ulong)start + size) throw new ReadFailure("engagement_manifest_layout");
        string ready = Path.Combine(lab, "seai-engagement-ready-" + token + ".txt");
        HashSet<string> published = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string output = Path.Combine(lab, "seai-engagement-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + ".jsonl");
        using (FileStream admitted = new FileStream(executable, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (SHA256 sha = SHA256.Create())
        {
            if (BitConverter.ToString(sha.ComputeHash(admitted)).Replace("-", "").ToLowerInvariant() != hash) throw new ReadFailure("engagement_executable_hash");
            using (JsonLog log = new JsonLog(output, 32 * 1024 * 1024))
            using (Tail ha3 = new Tail(Path.Combine(lab, "seai-ha3.log")))
            using (Tail ha4 = new Tail(Path.Combine(lab, "seai-ha4.log")))
            using (Tail human = new Tail(Path.Combine(lab, "seai-human.log")))
            {
                Session session = new Session(); EngagementPing ping = null;
                Process process = null; NativeMemory memory = null; EngagementSensorSampler sampler = null;
                Stopwatch clock = Stopwatch.StartNew(); uint sequence = 0, lastPublishedRequest = 0; double nextStats = 0;
                log.Write(Program.Row("event", "observer_start", "mode", "sensor_permission_test", "executable_sha256", hash,
                    "memory_access", "read_only", "game_actions", "validated mission script mailbox"));
                Atomic(ready, "READY\n" + output);
                try
                {
                    while (true)
                    {
                        double now = clock.Elapsed.TotalSeconds;
                        Action<string, string> receive = delegate(string source, string line)
                        {
                            session.Parse(source, line, now);
                            EngagementPing candidate = EngagementPing.Parse(source, line, now);
                            if (candidate != null && candidate.Fresh(session, now)) ping = candidate;
                            if ((line.Contains("action=engagement_") && !line.Contains("action=engagement_ping"))
                                || line.Contains("action=lane_recovery_") || line.Contains("action=shield_capacitor_"))
                                log.Write(Program.Row("event", "script_event", "mission", source, "text", line));
                        };
                        try { ha3.Poll(delegate(string line) { receive("HA3", line); }, delegate { session.Clear(); ping = null; }); }
                        catch (IOException) { log.Skip("ha3_tail_retry", 0); }
                        try { ha4.Poll(delegate(string line) { receive("HA4", line); }, delegate { session.Clear(); ping = null; }); }
                        catch (IOException) { log.Skip("ha4_tail_retry", 0); }
                        try { human.Poll(delegate(string line) {
                            string source = HumanCampaign.Source(line);
                            if (source != null && source != "HA3" && source != "HA4") receive(source, line);
                        }, delegate { if (session.Mission != "HA3" && session.Mission != "HA4") { session.Clear(); ping = null; } }); }
                        catch (IOException) { log.Skip("human_tail_retry", 0); }
                        if (process == null)
                        {
                            if (StartupExpired(now, false)) throw new ReadFailure("game_start_timeout");
                            foreach (Process candidate in Process.GetProcessesByName("Starsiege_SensorAI"))
                            {
                                bool selected = false;
                                try
                                {
                                    if (String.Equals(Path.GetFullPath(candidate.MainModule.FileName), executable, StringComparison.OrdinalIgnoreCase))
                                    {
                                        memory = new NativeMemory(candidate.Id); sampler = new EngagementSensorSampler(memory);
                                        process = candidate; selected = true; log.Write(Program.Row("event", "process_admitted", "pid", process.Id)); break;
                                    }
                                }
                                catch (System.ComponentModel.Win32Exception) { log.Skip("process_admission_retry", 0); }
                                catch (InvalidOperationException) { log.Skip("process_exited_during_admission", 0); }
                                finally { if (!selected) candidate.Dispose(); }
                            }
                        }
                        else if (process.HasExited) { log.Write(Program.Row("event", "observer_stop", "reason", "process_exit")); return 0; }
                        if (sampler != null && ping != null && ping.Fresh(session, now))
                        {
                            try
                            {
                                EngagementSensorSnapshot snapshot = sampler.Read(session, now);
                                string mailbox = Path.Combine(lab, MailboxName(ping));
                                // One response per request; bounded filenames are safely reused.
                                // Keep sampling between publications so sensor clock validation progresses.
                                if (ping.Request > lastPublishedRequest)
                                {
                                    string text = Frame(ping, snapshot, ++sequence);
                                    Atomic(mailbox, text);
                                    published.Add(mailbox); lastPublishedRequest = ping.Request;
                                    log.Write(Program.Row("event", "sensor_frame", "mission", session.Mission, "generation", session.Generation,
                                        "sequence", sequence, "echo_tick", ping.Tick, "epoch", ping.Epoch, "request", ping.Request, "slot", ping.Slot,
                                        "mailbox", Path.GetFileName(mailbox), "controller", ping.Controller,
                                        "cleanup", ping.Cleanup, "script_bytes", text.Length,
                                        "game_time", snapshot.GameTime, "player_radar_status", snapshot.PlayerRadarStatus, "contacts", snapshot.Contacts,
                                        "members", snapshot.Members, "health", snapshot.Health, "capacitors", snapshot.Capacitors, "diagnostics", snapshot.Diagnostics));
                                }
                                if (now >= nextStats)
                                {
                                    nextStats = now + 1;
                                    log.Write(ConsentStats(new Reader(memory), consent));
                                    log.Write(new GateStatsReader(memory, missile).Sample());
                                    log.Write(PositionStats(new Reader(memory), position));
                                    log.Write(AimStats(new Reader(memory), aim));
                                }
                            }
                            catch (ReadFailure error) { log.Skip(error.Message, 0, error.Address); }
                            catch (IOException) { log.Skip("mailbox_replace_retry", 0); }
                        }
                        Thread.Sleep(200);
                    }
                }
                finally
                {
                    if (memory != null) memory.Dispose();
                    // Never remove resources while the game might still hold them.
                    if (process != null && process.HasExited)
                        foreach (string mailbox in published)
                            try { File.Delete(mailbox); } catch (IOException) { }
                    if (process != null) process.Dispose();
                    if (File.Exists(ready)) File.Delete(ready);
                }
            }
        }
    }
    static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    internal static bool StartupExpired(double elapsed, bool admitted) { return !admitted && elapsed > 60; }

    static int SelfTest()
    {
        foreach (double elapsed in new double[] { 0, 60, 2700, 4096, 86400, 604800 })
            Check(!StartupExpired(elapsed, true), "admitted game has no elapsed-time cutoff");
        Check(StartupExpired(61, false) && !StartupExpired(60, false), "startup timeout applies only before game admission");
        Check(EngagementSensorSampler.RunTests() >= 17, "sensor fixture coverage missing");
        SurvivalHealth.RunTests();
        ShieldCapacitor.RunTests();
        Session session = new Session(); session.Active = true; session.Mission = "HA4"; session.Generation = "3";
        string line = "[SEAIHA4] generation=3 event=tactics action=engagement_ping controller=4 cleanup=90 tick=12 epoch=1 request=12 slot=12 challenge=2026-12-02 15:20:21_1";
        EngagementPing ping = EngagementPing.Parse("HA4", line, 5);
        Check(ping != null && ping.Fresh(session, 6), "ping admission");
        Check(!ping.Fresh(session, 7.01) && !ping.Fresh(session, 4), "stale/future ping");
        Check(EngagementPing.Parse("HA3", line, 5) == null && EngagementPing.Parse("HA4", line + "\";evil();", 5) == null, "ping context and text sanitization");
        EngagementSensorSnapshot snapshot = new EngagementSensorSnapshot();
        snapshot.Contacts.Add(new EngagementSensorContact { Id = 44, IdentityToken = 2, Hostile = true, TargetId = 55,
            Position = new float[] { 1, 2, 3 }, Velocity = new float[] { 0, -4, 0 } });
        snapshot.Health.Add(new SurvivalHealthSample { Id = 101, Slot = 1, Structure = .6f, Core = .2f, Parts = 2 });
        snapshot.Capacitors.Add(new ShieldCapacitorSample { Id = 101, Slot = 1, Charge = .05f, Ready = true });
        string frame = Frame(ping, snapshot, 1);
        Check(frame.Contains("SEAI4Shield::observeCapacitor(1,1,101,0.05,1)") &&
            frame.IndexOf("::observeCapacitor(") < frame.IndexOf("::endFrame("), "capacitor shares authenticated frame");
        Check(frame.Contains("SEAI4Survival::observe(1,1,101,0.6,0.2)") &&
            frame.IndexOf("::observe(") < frame.IndexOf("::endFrame("), "health shares authenticated frame");
        Check(frame.Contains("SEAI4Engage::beginMailboxFrame(4,90,1,12,\"2026-12-02 15:20:21_1\",12)")
            && frame.Contains("SEAI4Engage::contact(1,44,2,55,1,2,3,0,-4,0)") && frame.Contains("SEAI4Engage::endFrame(1)"), "frame formatting");
        snapshot.Contacts[0].Hostile = false; Check(!Frame(ping, snapshot, 2).Contains("::contact("), "neutral not forwarded");
        snapshot.Contacts[0].Hostile = true; snapshot.Contacts[0].TargetId = 0;
        Check(Frame(ping, snapshot, 3).Contains("::contact(3,44,2,0,"), "detected hostile without squad target forwarded for count only");
        string name = MailboxName(ping);
        Check(name == "seai-engagement-ring-12.cs", "request filename");
        ping.Request++; Check(MailboxName(ping) == name, "request identity is independent of bounded resource name");
        Check(EngagementPing.Parse("HA4", line.Replace("epoch=1", "epoch=0"), 5) == null, "epoch admission");
        Check(EngagementPing.Parse("HA4", line.Replace("slot=12", "slot=33"), 5) == null, "invalid slot rejected");
        Check(frame.Length == MailboxBytes && Frame(ping, snapshot, 2).Length == MailboxBytes
            && PadMailbox("// Empty\r\n").Length == MailboxBytes, "constant indexed size");
        HashSet<string> ring = new HashSet<string>();
        for (uint request = 1; request <= 43200; request++)
        {
            ping.Request = request; ping.Slot = ((request - 1) % MailboxSlots) + 1;
            ring.Add(MailboxName(ping));
        }
        Check(ring.Count == 32, "12 hours of requests use only 32 filenames");
        ping.Request = 43201; ping.Slot = 1;
        Check(Frame(ping, snapshot, 43201).Contains(",43201);"), "long-session request identity serialized");
        string scratch = Path.Combine(Path.GetTempPath(), "seai-log-fixture-" + Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            using (JsonLog rotating = new JsonLog(scratch, 512))
                for (int i = 0; i < 100; i++) rotating.Write(Program.Row("event", "rotation_fixture", "index", i, "text", new string('x', 80)));
            Check(File.Exists(scratch + ".3") && !File.Exists(scratch + ".4"), "bounded log archive count");
            for (int i = 0; i <= 3; i++)
            {
                string part = scratch + (i == 0 ? "" : "." + i);
                Check(new FileInfo(part).Length <= 512, "bounded log part size");
                foreach (string row in File.ReadAllLines(part)) new JavaScriptSerializer().DeserializeObject(row);
            }
            Check(File.ReadAllText(scratch).Contains("skip_totals"), "rotation retains final summary");
        }
        finally { for (int i = 0; i <= 3; i++) { string part = scratch + (i == 0 ? "" : "." + i); if (File.Exists(part)) File.Delete(part); } }
        Console.WriteLine("PASS long-session lifetime, 12-hour bounded mailbox, and log rotation checks; synthetic only.");
        snapshot.Contacts.Clear();
        for (uint id = 1; id <= 64; id++) snapshot.Contacts.Add(new EngagementSensorContact {
            Id = id, IdentityToken = 10000000, Hostile = true, TargetId = 2147483647,
            Position = new float[] { -9999999, -9999999, -9999999 }, Velocity = new float[] { -9999999, -9999999, -9999999 } });
        snapshot.Health.Add(new SurvivalHealthSample { Id = 2147483647, Slot = 2, Structure = .123456f, Core = .123456f });
        snapshot.Health.Add(new SurvivalHealthSample { Id = 2147483646, Slot = 3, Structure = .123456f, Core = .123456f });
        snapshot.Capacitors.Add(new ShieldCapacitorSample { Id = 2147483647, Slot = 2, Charge = .123456f });
        snapshot.Capacitors.Add(new ShieldCapacitorSample { Id = 2147483646, Slot = 3, Charge = .123456f });
        Check(Frame(ping, snapshot, 10000000).Length == MailboxBytes, "maximum contact and health frame fits");
        Console.WriteLine("PASS 12 bridge admission/serialization checks; no process enumeration or game access.");
        Session campaign = new Session();
        EngagementPing previousPing = null;
        foreach (string mission in HumanCampaign.Missions)
        {
            string marker = "[SEAI" + mission + "]";
            Check(campaign.Parse(mission, marker + " generation=9 event=begin mission=" + mission + " player=100 squad1=101 squad2=102 squad3=", 1), "campaign begin " + mission);
            Check(campaign.Parse(mission, marker + " generation=9 event=mate slot=1 id=101 x=1 y=2 z=3", 1), "campaign heartbeat " + mission);
            EngagementPing next = EngagementPing.Parse(mission, line.Replace("[SEAIHA4]", marker).Replace("generation=3", "generation=9"), 1);
            Check(next != null && next.Fresh(campaign, 1), "campaign ping " + mission);
            Check(previousPing == null || !previousPing.Fresh(campaign, 1), "old mission ping rejected " + mission);
            Check(Frame(next, snapshot, 20).Contains(HumanCampaign.Controller(mission) + "Engage::beginMailboxFrame"), "campaign dispatch " + mission);
            Check(Frame(next, snapshot, 20).Contains(HumanCampaign.Controller(mission) + "Shield::observeCapacitor"), "campaign capacitor dispatch " + mission);
            Check(HumanCampaign.Source(marker + " generation=9") == mission, "campaign log routing " + mission);
            previousPing = next;
        }
        Check(!campaign.Parse("CA0", "[SEAICA0] generation=9 event=begin mission=CA0 player=100", 1), "Cybrid campaign excluded");
        Check(EngagementPing.Parse("HB2", line.Replace("[SEAIHA4]", "[SEAIHB2]"), 1) == null, "unlisted mission excluded");
        Check(HumanCampaign.Source("[SEAIHE30] generation=9") == null, "mission marker exactness");
        Console.WriteLine("PASS 18 Human campaign mission routes and cross-mission isolation; synthetic data only.");
        SparseMemory memory = new SparseMemory(); uint address = 0x90000;
        memory.Zero(address, 128); memory.U(address, 0x53454150); memory.U(address + 4, 1);
        memory.U(address + 32, 101); memory.U(address + 36, 201); memory.U(address + 40, 7); memory.F(address + 60, 400);
        Dictionary<string, object> position = PositionStats(new Reader(memory), address);
        List<object> positionSlots = (List<object>)position["slots"];
        Check((uint)((Dictionary<string, object>)positionSlots[0])["held"] == 7
            && (uint)((Dictionary<string, object>)positionSlots[1])["held"] == 0, "position slot isolation");
        for (int test = 0; test < 3; test++)
        {
            memory.U(address + 8, 0); memory.F(address + 60, 400); memory.BeforeRead = null;
            if (test == 0) memory.U(address + 8, 1);
            if (test == 1) memory.BeforeRead = delegate(uint read) { if (read == address + 8) memory.U(address + 8, 2); };
            if (test == 2) memory.F(address + 60, Single.NaN);
            bool rejected = false;
            try { PositionStats(new Reader(memory), address); } catch (ReadFailure) { rejected = true; }
            Check(rejected, "position busy/torn/nonfinite rejected " + test);
        }
        Console.WriteLine("PASS 4 position telemetry fixture checks; no game access.");
        memory = new SparseMemory(); memory.Zero(address, 104); memory.U(address, 0x53454141); memory.U(address + 4, 1);
        memory.U(address + 32, 101); memory.U(address + 36, 201); memory.U(address + 40, 2); memory.U(address + 52, 7);
        List<object> aimSlots = (List<object>)AimStats(new Reader(memory), address)["slots"];
        Check((uint)((Dictionary<string, object>)aimSlots[0])["weak_component"] == 7
            && (uint)((Dictionary<string, object>)aimSlots[1])["weak_component"] == 0, "aim slot isolation");
        for (int test = 0; test < 3; test++)
        {
            memory.U(address + 8, 0); memory.U(address + 40, 2); memory.BeforeRead = null;
            if (test == 0) memory.U(address + 8, 1);
            if (test == 1) memory.BeforeRead = delegate(uint read) { if (read == address + 8) memory.U(address + 8, 2); };
            if (test == 2) memory.U(address + 40, 51);
            bool rejected = false;
            try { AimStats(new Reader(memory), address); } catch (ReadFailure) { rejected = true; }
            Check(rejected, "aim busy/torn/invalid part rejected " + test);
        }
        Console.WriteLine("PASS 4 precision aim telemetry checks; no game access.");
        return 0;
    }
    static int Main(string[] args)
    {
        try
        {
            if (args.Length == 1 && args[0] == "--self-test") return SelfTest();
            if (args.Length == 1 && args[0] == "--prepare-mailboxes") return PrepareMailboxes();
            if (args.Length == 3 && args[0] == "--watch" && args[1] == "--ready-token" && Regex.IsMatch(args[2], "^[a-f0-9]{32}$")) return Watch(args[2]);
            Console.Error.WriteLine("Use --self-test, or start the user-operated Sensor Engagement Test launcher."); return 2;
        }
        catch (Exception error) { Console.Error.WriteLine("Sensor bridge stopped: " + error.Message); return 1; }
    }
}
