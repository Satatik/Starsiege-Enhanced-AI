using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;

internal static class InstallerTests
{
    static int count;
    static void Check(bool condition,string name) { if(!condition) throw new Exception("Installer fixture failed: "+name); count++; }
    static void Fails(Action action,string name) { bool failed=false; try { action(); } catch(IOException) { failed=true; } Check(failed,name); }
    internal static int Run()
    {
        byte[] original=Encoding.ASCII.GetBytes("original data"); byte[] expected=Encoding.ASCII.GetBytes("original AI");
        Delta p=new Delta { Source="test.bin",Target="result.bin",Before=InstallCore.Hash(original),After=InstallCore.Hash(expected),Size=expected.Length,
            Segments=new List<Segment> { new Segment {Offset=0,Count=9},new Segment {Data=Convert.ToBase64String(Encoding.ASCII.GetBytes("AI"))} } };
        Check(InstallCore.Hash(InstallCore.Apply(original,p))==p.After,"copy/literal patch");
        Fails(delegate { InstallCore.Apply(new byte[0],p); },"modified source rejected");
        p.Segments[0].Count=999; Fails(delegate { InstallCore.Apply(original,p); },"out-of-bounds patch rejected"); p.Segments[0].Count=9;
        p.After=new string('0',64); Fails(delegate { InstallCore.Apply(original,p); },"modified output rejected"); p.After=InstallCore.Hash(expected);
        p.Size=1; Fails(delegate { InstallCore.Apply(original,p); },"overflow rejected");
        string root=Path.Combine(Path.GetTempPath(),"SEAI-path-fixture").TrimEnd('\\');
        Check(InstallCore.Within(root,"Campaign/Human/ha4.cs").StartsWith(root+"\\"),"nested safe path");
        foreach(string bad in new[] { "../outside",@"C:\outside",@"a\..\outside","/outside","file:stream","trailing. ","a//b","." })
            Fails(delegate { InstallCore.Within(root,bad); },"unsafe path rejected");
        string runtime=Path.Combine(Path.GetTempPath(),"SEAI-runtime-fixture-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(runtime);
        try
        {
            InstallCore.EnsureRuntimeDirectories(runtime);
            foreach(string name in new[] { "Temp", "Recordings", "savedGames" })
            {
                Check(Directory.Exists(Path.Combine(runtime,name)),"required runtime directory created");
                File.WriteAllText(Path.Combine(runtime,name,"preserve.txt"),"existing player data");
            }
            InstallCore.EnsureRuntimeDirectories(runtime);
            foreach(string name in new[] { "Temp", "Recordings", "savedGames" })
                Check(File.ReadAllText(Path.Combine(runtime,name,"preserve.txt"))=="existing player data","runtime repair preserves contents");
        }
        finally
        {
            foreach(string name in new[] { "Temp", "Recordings", "savedGames" })
            {
                string dir=Path.Combine(runtime,name); File.Delete(Path.Combine(dir,"preserve.txt"));
                if(Directory.Exists(dir)) Directory.Delete(dir);
            }
            Directory.Delete(runtime);
        }
        using(Stream stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))
        using(ZipArchive zip=new ZipArchive(stream,ZipArchiveMode.Read))
        {
            Bundle bundle=InstallCore.Json.Deserialize<Bundle>(Encoding.UTF8.GetString(InstallCore.Bytes(zip,"release.json")));
            Check(bundle.Version==InstallCore.Version && bundle.Patches.Count==19,"18 missions plus native patch");
            HashSet<string> paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(Item item in bundle.Files)
            {
                InstallCore.Within(root,item.Path);
                Check(paths.Add(item.Path) && InstallCore.Hash(InstallCore.Bytes(zip,"files/"+item.Path))==item.Hash,"packaged file hash and uniqueness");
            }
            foreach(Delta delta in bundle.Patches) { InstallCore.Within(root,delta.Source); InstallCore.Within(root,delta.Target); Check(paths.Add(delta.Target),"patch target uniqueness"); }
            string readme=Encoding.UTF8.GetString(InstallCore.Bytes(zip,"files/SEAI/README.txt"));
            Check(readme.Contains("Starsiege_1004.exe") && readme.Contains("7-1-2021") && readme.Contains("https://www.starsiegemeninblack.com/downloads.html"),"version and download in README");
            Check(!readme.Contains(@"Documents\Codex"),"no development workspace path");
        }
        Console.WriteLine("PASS "+count+" installer/package checks. No game launched or accessed."); return 0;
    }
}
