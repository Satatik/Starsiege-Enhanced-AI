using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

internal sealed class Segment { public int Offset; public int Count; public string Data; }
internal sealed class Delta { public string Source; public string Target; public string Before; public string After; public int Size; public List<Segment> Segments; }
internal sealed class Item { public string Path; public string Hash; public string Backup; public string Before; }
internal sealed class Requirement { public string Path { get; set; } public string Hash { get; set; } }
internal sealed class Bundle { public string Version { get; set; } public List<Delta> Patches { get; set; } public List<Item> Files { get; set; } public List<Requirement> Requirements { get; set; } }
internal sealed class Receipt { public string Version; public string Root; public bool Installed; public List<Item> Files = new List<Item>(); }

internal static class InstallCore
{
    internal const string Version = "0.10.0-alpha.3";
    internal static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 16000000 };
    internal static string Hash(byte[] bytes) { using (SHA256 s = SHA256.Create()) return BitConverter.ToString(s.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
    internal static string FileHash(string path) { using (SHA256 s = SHA256.Create()) using (Stream f = File.OpenRead(path)) return BitConverter.ToString(s.ComputeHash(f)).Replace("-", "").ToLowerInvariant(); }
    internal static string Root(string path)
    {
        string full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        if (full.Length < 4 || full.StartsWith("\\\\") || full.Any(c => c > 127) || full.Length > 170)
            throw new IOException("Choose a local folder with a short, English-character path (under 170 characters).");
        for (DirectoryInfo p = new DirectoryInfo(full); p != null; p = p.Parent)
            if (p.Exists && (p.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked/junction folders are not supported: " + p.FullName);
        return full;
    }
    internal static string Within(string root, string relative)
    {
        if (String.IsNullOrEmpty(relative) || Path.IsPathRooted(relative) || relative.Split('/', '\\').Any(p => p == ".." || p == "." || p.Length == 0 || p.EndsWith(".") || p.EndsWith(" ") || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new IOException("Unsafe package path: " + relative);
        string path = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new IOException("Path escaped installation folder.");
        for (DirectoryInfo p = new DirectoryInfo(Path.GetDirectoryName(path)); p != null && p.FullName.Length >= root.Length; p = p.Parent)
            if (p.Exists && (p.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked destination is not supported.");
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked file is not supported.");
        return path;
    }
    internal static void Write(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        using (FileStream stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None)) stream.Write(data, 0, data.Length);
    }
    internal static byte[] Bytes(ZipArchive zip, string name)
    {
        ZipArchiveEntry entry = zip.GetEntry(name);
        if (entry == null || entry.Length > 16000000) throw new IOException("Missing/oversized package entry: " + name);
        using (Stream input = entry.Open()) using (MemoryStream output = new MemoryStream()) { input.CopyTo(output); return output.ToArray(); }
    }
    internal static byte[] Apply(byte[] source, Delta patch)
    {
        if (Hash(source) != patch.Before || patch.Size < 0 || patch.Size > 16000000) throw new IOException("Unsupported or modified input: " + patch.Source);
        using (MemoryStream output = new MemoryStream())
        {
            foreach (Segment segment in patch.Segments)
            {
                if (segment.Data != null) { byte[] value = Convert.FromBase64String(segment.Data); output.Write(value, 0, value.Length); }
                else
                {
                    if (segment.Offset < 0 || segment.Count < 0 || (long)segment.Offset + segment.Count > source.Length) throw new IOException("Invalid patch range.");
                    output.Write(source, segment.Offset, segment.Count);
                }
                if (output.Length > patch.Size) throw new IOException("Patch output overflow.");
            }
            byte[] result = output.ToArray();
            if (result.Length != patch.Size || Hash(result) != patch.After) throw new IOException("Patch verification failed: " + patch.Target);
            return result;
        }
    }
    internal static void AssertClosed(string root)
    {
        foreach (Process p in Process.GetProcesses()) using (p)
        {
            string name;
            try { name = p.ProcessName; } catch (InvalidOperationException) { continue; }
            if (!name.StartsWith("Starsiege", StringComparison.OrdinalIgnoreCase) && name != "EngagementObserver") continue;
            try
            {
                string file = p.MainModule.FileName;
                if (file.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) throw new IOException("Close the game and its AI recorder first.");
            }
            catch (System.ComponentModel.Win32Exception) { throw new IOException("A running Starsiege/AI process could not be checked. Close it first."); }
            catch (InvalidOperationException) { }
        }
    }
    static bool Exclude(string relative, bool saves)
    {
        string[] parts = relative.Split('\\', '/');
        if (parts.Any(p => p.Equals("SEAI", StringComparison.OrdinalIgnoreCase) || p.Equals("Temp", StringComparison.OrdinalIgnoreCase) || p.Equals("Recordings", StringComparison.OrdinalIgnoreCase))) return true;
        if (!saves && parts[0].Equals("savedGames", StringComparison.OrdinalIgnoreCase)) return true;
        string name = parts[parts.Length - 1];
        return name.StartsWith("seai", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Starsiege_SensorAI", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Starsiege_MissileAI", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".log", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase);
    }
    static List<string> SourceFiles(string root, bool saves)
    {
        List<string> files = new List<string>(); Stack<string> directories = new Stack<string>(); directories.Push(root);
        while (directories.Count > 0)
        {
            string dir = directories.Pop();
            foreach (string p in Directory.GetFileSystemEntries(dir))
            {
                string relative = p.Substring(root.Length + 1);
                if (Exclude(relative, saves)) continue;
                FileAttributes a = File.GetAttributes(p);
                if ((a & FileAttributes.ReparsePoint) != 0) throw new IOException("Source contains a linked file/folder: " + relative);
                if ((a & FileAttributes.Directory) != 0) directories.Push(p); else files.Add(relative);
            }
        }
        return files;
    }
    static void RecordWrite(string root, Receipt receipt, string relative, byte[] data)
    {
        string path = Within(root, relative); Item item = new Item { Path = relative, Hash = Hash(data) };
        if (File.Exists(path))
        {
            item.Backup = "SEAI/backups/" + relative; item.Before = FileHash(path);
            string backup = Within(root, item.Backup);
            if (File.Exists(backup)) throw new IOException("Backup already exists: " + relative);
            Write(backup, File.ReadAllBytes(path));
        }
        Write(path, data);
        if (FileHash(path) != item.Hash) throw new IOException("Write verification failed: " + relative);
        receipt.Files.Add(item);
    }
    internal static string ReceiptPath(string root) { return Within(root, "SEAI/installed.json"); }
    internal static void EnsureRuntimeDirectories(string root)
    {
        // Exclude the source's temporary files and personal recordings, but not
        // the writable directories required by the legacy engine itself.
        // Never clear existing contents: they can belong to the current player.
        foreach (string relative in new[] { "Temp", "Recordings", "savedGames" })
        {
            string path = Within(root, relative);
            if (Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked runtime directory is not supported: " + relative);
            Directory.CreateDirectory(path);
        }
    }
    internal static Receipt Load(string root)
    {
        Receipt r = Json.Deserialize<Receipt>(File.ReadAllText(ReceiptPath(root)));
        if (r == null || !String.Equals(r.Root, root, StringComparison.OrdinalIgnoreCase) || r.Version != Version) throw new IOException("Installation record does not match this folder/version. Reinstall into a new folder.");
        return r;
    }
    internal static void Install(string sourcePath, string targetPath, bool saves, bool laptop, bool graphics, Action<string> status)
    {
        string source = Root(sourcePath), target = Root(targetPath);
        if (!Directory.Exists(source) || Directory.Exists(target) || File.Exists(target)) throw new IOException("Select an existing game folder and a NEW destination folder.");
        if (target.StartsWith(source + "\\", StringComparison.OrdinalIgnoreCase) || source.StartsWith(target + "\\", StringComparison.OrdinalIgnoreCase) || source.Equals(target, StringComparison.OrdinalIgnoreCase)) throw new IOException("Source and destination must be separate, non-nested folders.");
        AssertClosed(source);
        if (File.Exists(ReceiptPath(source)) || Directory.GetFiles(Path.Combine(source, "Campaign", "Human"), "seai*.cs").Length > 0) throw new IOException("Use the unmodified community installation as the source, not an AI Lab or an existing modded copy.");
        using (Stream embedded = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))
        using (ZipArchive zip = new ZipArchive(embedded, ZipArchiveMode.Read))
        {
            Bundle bundle = Json.Deserialize<Bundle>(Encoding.UTF8.GetString(Bytes(zip, "release.json")));
            if (bundle.Version != Version) throw new IOException("Package version mismatch.");
            status("Checking the supported 1.004 executable and stock campaign files...");
            foreach (Requirement required in bundle.Requirements)
            {
                string path = Within(source, required.Path);
                if (!File.Exists(path) || FileHash(path) != required.Hash) throw new IOException("Unsupported or modified game file: " + required.Path + ". Use the July 1, 2021 Starsiege Players installer linked in README.txt.");
            }
            Dictionary<string, byte[]> patched = new Dictionary<string, byte[]>();
            foreach (Delta delta in bundle.Patches) patched.Add(delta.Target, Apply(File.ReadAllBytes(Within(source, delta.Source)), delta));
            foreach (Item item in bundle.Files) if (Hash(Bytes(zip, "files/" + item.Path)) != item.Hash) throw new IOException("Package checksum mismatch: " + item.Path);
            List<string> files = SourceFiles(source, saves);
            long needed = files.Sum(p => new FileInfo(Within(source, p)).Length) + 150000000;
            if (new DriveInfo(Path.GetPathRoot(target)).AvailableFreeSpace < needed) throw new IOException("Not enough free space for a separate game copy and AI data.");
            Directory.CreateDirectory(target);
            Receipt receipt = new Receipt { Version = Version, Root = target, Installed = false };
            Write(Within(target, "SEAI/INSTALL-INCOMPLETE.txt"), Encoding.UTF8.GetBytes("Setup did not finish. Original game is untouched. Use a new destination for another attempt. This partial copy is safe to remove after checking its contents."));
            for (int i = 0; i < files.Count; i++)
            {
                string from = Within(source, files[i]), to = Within(target, files[i]);
                Directory.CreateDirectory(Path.GetDirectoryName(to)); File.Copy(from, to, false); File.SetAttributes(to, FileAttributes.Normal);
                if (i % 150 == 0) status("Copying your game: " + i + " / " + files.Count);
            }
            EnsureRuntimeDirectories(target);
            foreach (KeyValuePair<string, byte[]> p in patched) RecordWrite(target, receipt, p.Key, p.Value);
            foreach (Item item in bundle.Files) RecordWrite(target, receipt, item.Path, Bytes(zip, "files/" + item.Path));
            Dictionary<string, object> manifest = Json.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(Bytes(zip, "native-manifest.json")));
            manifest["installed_path"] = Path.Combine(target, "Starsiege_SensorAI.exe");
            RecordWrite(target, receipt, "SEAI/docs/engagement-gate-install.json", Encoding.UTF8.GetBytes(Json.Serialize(manifest)));
            if (laptop)
            {
                const string map = "Keymaps/keyboard_mouse.cs";
                string text = File.ReadAllText(Within(target, map));
                text += "\r\n// SEAI optional laptop shield controls.\r\neditActionMap(Herc);\r\nbindAction(keyboard, make, u, TO, IDACTION_SHIELD_FOCUS_ADJ, \"0.2\");\r\nbindAction(keyboard, make, k, TO, IDACTION_SHIELD_FOCUS_ADJ, \"-0.2\");\r\n";
                RecordWrite(target, receipt, map, Encoding.ASCII.GetBytes(text));
            }
            if (graphics)
            {
                string pref = Within(target, "defaultPrefs.cs"); string text = File.ReadAllText(pref);
                string[,] values = { {"3DCardType","Other"}, {"GWC::SIM_FS_DEVICE","OpenGL"}, {"GWC::SIM_IS_FULLSCREEN","True"},
                    {"OpenGL::NoPalettedTextures","True"} };
                for (int i=0;i<values.GetLength(0);i++)
                {
                    string pattern = @"(?m)^\$pref::" + Regex.Escape(values[i,0]) + @"\s*=.*;\s*$";
                    string replacement = "$pref::" + values[i,0] + " = \"" + values[i,1] + "\";";
                    text = Regex.IsMatch(text, pattern) ? Regex.Replace(text, pattern, delegate(Match m) { return replacement; }) : text + "\r\n" + replacement;
                }
                RecordWrite(target, receipt, "defaultPrefs.cs", Encoding.ASCII.GetBytes(text));
                // Retain the source's chosen resolution and bundled DxWnd
                // wrapper. Removing the wrapper broke campaign startup on the
                // reported Windows 11 installation; restoration fixed it.
            }
            RecordWrite(target, receipt, "SEAI/SEAI.exe", File.ReadAllBytes(Assembly.GetExecutingAssembly().Location));
            RecordWrite(target, receipt, "Play Enhanced AI.cmd", Encoding.ASCII.GetBytes("@echo off\r\nstart \"Starsiege Enhanced AI\" \"%~dp0SEAI\\SEAI.exe\" --launch\r\n"));
            RecordWrite(target, receipt, "Manage Enhanced AI.cmd", Encoding.ASCII.GetBytes("@echo off\r\nstart \"Starsiege Enhanced AI\" \"%~dp0SEAI\\SEAI.exe\"\r\n"));
            status("Checking the installed sensor bridge (synthetic tests only)...");
            RunTool(Within(target,"SEAI/tools/EngagementObserver.exe"),"--self-test",target,60000);
            receipt.Installed=true;
            Write(ReceiptPath(target),Encoding.UTF8.GetBytes(Json.Serialize(receipt)));
            Verify(target);
            File.Delete(Within(target,"SEAI/INSTALL-INCOMPLETE.txt"));
            status("Installed. No game was launched. Open Play Enhanced AI.cmd in the new folder.");
        }
    }
    internal static void Verify(string directory)
    {
        string root=Root(directory); Receipt receipt=Load(root);
        if(!receipt.Installed) throw new IOException("This installation has been uninstalled or is incomplete.");
        foreach(Item item in receipt.Files)
        {
            // Preferences/key bindings may legitimately be changed by the player/game.
            if(item.Path=="defaultPrefs.cs" || item.Path=="Keymaps/keyboard_mouse.cs") continue;
            string path=Within(root,item.Path);
            if(item.Hash==null ? File.Exists(path) : !File.Exists(path) || FileHash(path)!=item.Hash)
                throw new IOException("Installed file changed or missing: " + item.Path + ". Reinstall into a new folder.");
        }
    }
    internal static void Uninstall(string directory, Action<string> status)
    {
        string root=Root(directory); Receipt receipt=Load(root); AssertClosed(root);
        if(!receipt.Installed) throw new IOException("AI is already uninstalled.");
        // Verify every backup before making changes. Never recursively delete a game folder.
        foreach(Item item in receipt.Files) if(item.Backup!=null && FileHash(Within(root,item.Backup))!=item.Before) throw new IOException("Backup is damaged: " + item.Backup);
        List<string> preserved=new List<string>();
        foreach(Item item in receipt.Files)
        {
            if(item.Path=="SEAI/SEAI.exe" || item.Path=="Manage Enhanced AI.cmd") continue;
            string path=Within(root,item.Path);
            bool originalOutput = item.Hash==null ? !File.Exists(path) : File.Exists(path) && FileHash(path)==item.Hash;
            if(!originalOutput && File.Exists(path)) { preserved.Add(item.Path); continue; }
            if(item.Backup!=null) Write(path,File.ReadAllBytes(Within(root,item.Backup)));
            else if(File.Exists(path)) File.Delete(path);
        }
        // Delete only the known mailbox pool; keep logs, saves and unrelated files.
        for(int i=1;i<=32;i++) { string p=Within(root,"seai-engagement-ring-"+i+".cs"); if(File.Exists(p)) File.Delete(p); }
        receipt.Installed=false; Write(ReceiptPath(root),Encoding.UTF8.GetBytes(Json.Serialize(receipt)));
        string report="AI uninstalled. Game copy, saves, logs and backups retained. Original source installation was never changed.\r\nModified files preserved:\r\n"+String.Join("\r\n",preserved.ToArray());
        Write(Within(root,"SEAI/UNINSTALL-REPORT.txt"),Encoding.UTF8.GetBytes(report)); status(report);
    }
    internal static void RunTool(string file,string args,string cwd,int timeout)
    {
        ProcessStartInfo start=new ProcessStartInfo(file,args) { WorkingDirectory=cwd,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true };
        using(Process p=Process.Start(start))
        {
            var output=p.StandardOutput.ReadToEndAsync(); var error=p.StandardError.ReadToEndAsync();
            if(!p.WaitForExit(timeout)) { p.Kill(); p.WaitForExit(); throw new IOException("AI preparation timed out."); }
            if(p.ExitCode!=0) throw new IOException("AI preparation failed: "+error.Result+output.Result);
        }
    }
    internal static void Launch(string directory,Action<string> status)
    {
        string root=Root(directory); Verify(root); AssertClosed(root);
        EnsureRuntimeDirectories(root);
        string observer=Within(root,"SEAI/tools/EngagementObserver.exe");
        status("Preparing the sensor data files..."); RunTool(observer,"--prepare-mailboxes",root,120000);
        string token=Guid.NewGuid().ToString("N"), ready=Within(root,"seai-engagement-ready-"+token+".txt");
        ProcessStartInfo info=new ProcessStartInfo(observer,"--watch --ready-token "+token) { WorkingDirectory=root,UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true };
        using(Process recorder=Process.Start(info))
        {
            var errors=recorder.StandardError.ReadToEndAsync();
            try
            {
                Stopwatch wait=Stopwatch.StartNew();
                while(!File.Exists(ready))
                {
                    if(recorder.HasExited) throw new IOException("Sensor bridge could not start: "+errors.Result);
                    if(wait.Elapsed.TotalSeconds>30) throw new IOException("Sensor bridge startup timed out.");
                    Thread.Sleep(100);
                }
                if(File.ReadAllLines(ready)[0]!="READY") throw new IOException("Invalid recorder readiness message.");
                File.Delete(ready);
                ProcessStartInfo game=new ProcessStartInfo(Within(root,"Starsiege_SensorAI.exe")) { WorkingDirectory=root,UseShellExecute=false };
                game.EnvironmentVariables["__COMPAT_LAYER"]="HIGHDPIAWARE";
                using(Process p=Process.Start(game))
                {
                    status("Game running. Keep this launcher open. Sensor coordination stays active until you close the game.");
                    while(!p.WaitForExit(1000))
                        if(recorder.HasExited) { status("AI recorder stopped. Finish safely, exit the game, then relaunch to restore coordination. "+errors.Result); p.WaitForExit(); break; }
                }
                if(!recorder.WaitForExit(5000)) recorder.Kill();
                status("Game closed. Local logs are in the alpha game folder.");
            }
            finally { if(!recorder.HasExited) { recorder.Kill(); recorder.WaitForExit(); } if(File.Exists(ready)) File.Delete(ready); }
        }
    }
}
