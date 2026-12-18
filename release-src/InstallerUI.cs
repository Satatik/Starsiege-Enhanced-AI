using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

[assembly: AssemblyTitle("Starsiege Enhanced AI Alpha Installer")]
[assembly: AssemblyDescription("Unofficial Human campaign squad AI; separate-copy installer")]
[assembly: AssemblyVersion("0.10.0.3")]
[assembly: AssemblyFileVersion("0.10.0.3")]

internal sealed class SetupForm : Form
{
    readonly TextBox source = new TextBox(), destination = new TextBox(), log = new TextBox();
    readonly CheckBox saves = new CheckBox(), laptop = new CheckBox(), graphics = new CheckBox();
    readonly Button install = new Button();
    readonly string installedRoot;
    bool busy;
    internal SetupForm(bool launch)
    {
        Text="Starsiege Enhanced AI | Alpha 3"; ClientSize=new Size(760,650); MinimumSize=Size; MaximumSize=Size;
        StartPosition=FormStartPosition.CenterScreen; Font=new Font("Segoe UI",10); BackColor=Color.FromArgb(242,245,248);
        AutoScaleMode=AutoScaleMode.Dpi;
        Label title=new Label { Text="STARSIEGE  /  ENHANCED AI", Font=new Font("Segoe UI",19,FontStyle.Bold), Left=25,Top=22,Width=700,Height=40 }; Controls.Add(title);
        string app=Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        if(File.Exists(Path.Combine(app,"installed.json"))) installedRoot=Directory.GetParent(app).FullName;
        Label intro=new Label { Left=27,Top=72,Width=700,Height=62,Text=installedRoot==null ?
            "Alpha 3 • Human campaign\r\nCreates a separate game copy. Your original installation stays untouched." :
            "Alpha 3 • Installed game manager\r\nStart the game here so the shared sensors and AI recorder run together." }; Controls.Add(intro);
        if(installedRoot==null)
        {
            AddLabel("Existing game folder — July 1, 2021 community build",145);
            source.SetBounds(28,170,615,29); source.Text=@"C:\Dynamix\Starsiege"; Controls.Add(source); Browse(source,170);
            AddLabel("New alpha folder — must not already exist",212);
            destination.SetBounds(28,237,615,29); destination.Text=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"Starsiege Enhanced AI Alpha 3"); Controls.Add(destination); Browse(destination,237);
            saves.SetBounds(28,282,700,27); saves.Text="Copy my existing campaign saves (original saves remain untouched)"; Controls.Add(saves);
            laptop.SetBounds(28,315,700,27); laptop.Text="Add U / K shield focus controls to the keyboard + mouse keymap"; Controls.Add(laptop);
            graphics.SetBounds(28,348,700,48); graphics.Text="Use the optional Windows 11 OpenGL preset\r\nKeeps your chosen resolution and the bundled compatibility wrapper."; Controls.Add(graphics);
            install.SetBounds(28,414,200,38); install.Text="Install Alpha 3"; Controls.Add(install);
            install.Click+=delegate { string a=source.Text,b=destination.Text; bool s=saves.Checked,l=laptop.Checked,g=graphics.Checked; Work(delegate { InstallCore.Install(a,b,s,l,g,Status); }); };
            Button download=new Button { Left=244,Top=414,Width=210,Height=38,Text="Game download page" }; Controls.Add(download);
            download.Click+=delegate { Process.Start("https://www.starsiegemeninblack.com/downloads.html"); };
        }
        else
        {
            AddLabel(installedRoot,150);
            Button play=ActionButton("Play Enhanced AI",28,205,delegate { Work(delegate { InstallCore.Launch(installedRoot,Status); }); });
            ActionButton("Verify installation",263,205,delegate { Work(delegate { InstallCore.Verify(installedRoot); Status("Installed AI files verified."); }); });
            ActionButton("Open game folder",498,205,delegate { Process.Start("explorer.exe", "\""+installedRoot+"\""); });
            ActionButton("Read setup / testing notes",28,268,delegate { Process.Start("notepad.exe","\""+Path.Combine(installedRoot,"SEAI","README.txt")+"\""); });
            ActionButton("Uninstall AI",263,268,delegate {
                if(MessageBox.Show(this,"Restore backed-up files and remove unchanged AI files?\nYour original game, saves, logs and this game copy will be kept.","Uninstall Enhanced AI",MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes)
                    Work(delegate { InstallCore.Uninstall(installedRoot,Status); });
            });
            AddLabel("Use the original installation for multiplayer. Read README.txt before testing.",345);
            if(launch) Shown+=delegate { play.PerformClick(); };
        }
        log.SetBounds(28,475,700,145); log.Multiline=true; log.ReadOnly=true; log.ScrollBars=ScrollBars.Vertical; log.BackColor=Color.White; Controls.Add(log);
        log.Text="Requires Starsiege_1004.exe from the supported community build.\r\nNo game files are downloaded by this installer.";
        FormClosing+=delegate(object sender,FormClosingEventArgs e) { if(busy) { e.Cancel=true; MessageBox.Show(this,"Wait for the current operation to finish. If the game is running, close the game first."); } };
    }
    void AddLabel(string text,int top) { Controls.Add(new Label { Left=28,Top=top,Width=700,Height=28,Text=text }); }
    void Browse(TextBox field,int top)
    {
        Button button=new Button { Left=650,Top=top-1,Width=80,Height=30,Text="Browse" }; Controls.Add(button);
        button.Click+=delegate { using(FolderBrowserDialog d=new FolderBrowserDialog()) { d.Description=field==destination ? "Select the parent folder for a NEW alpha subfolder" : "Select your original Starsiege installation"; if(d.ShowDialog(this)==DialogResult.OK) field.Text=field==destination ? Path.Combine(d.SelectedPath,"Starsiege Enhanced AI Alpha 3") : d.SelectedPath; } };
    }
    Button ActionButton(string text,int left,int top,Action action)
    { Button b=new Button { Text=text,Left=left,Top=top,Width=220,Height=42 }; Controls.Add(b); b.Click+=delegate { action(); }; return b; }
    void Status(string message) { if(InvokeRequired) { BeginInvoke(new Action<string>(Status),message); return; } log.AppendText("\r\n"+message); }
    void Work(Action action)
    {
        if(busy) return; busy=true;
        foreach(Control c in Controls) if(c!=log) c.Enabled=false;
        BackgroundWorker worker=new BackgroundWorker(); worker.DoWork+=delegate { action(); };
        worker.RunWorkerCompleted+=delegate(object sender,RunWorkerCompletedEventArgs e) {
            busy=false; foreach(Control c in Controls) c.Enabled=true;
            if(e.Error!=null) { Status("Stopped: "+e.Error.Message); MessageBox.Show(this,e.Error.Message,"Starsiege Enhanced AI",MessageBoxButtons.OK,MessageBoxIcon.Error); }
            worker.Dispose();
        }; worker.RunWorkerAsync();
    }
}

internal static class Entry
{
    [STAThread] static int Main(string[] args)
    {
        try
        {
            if(args.Length==3 && args[0]=="--install") { InstallCore.Install(args[1],args[2],false,false,false,Console.WriteLine); return 0; }
            if(args.Length==3 && args[0]=="--install-with-saves") { InstallCore.Install(args[1],args[2],true,false,false,Console.WriteLine); return 0; }
            if(args.Length==6 && args[0]=="--install-options") { InstallCore.Install(args[1],args[2],Boolean.Parse(args[3]),Boolean.Parse(args[4]),Boolean.Parse(args[5]),Console.WriteLine); return 0; }
            if(args.Length==2 && args[0]=="--verify") { InstallCore.Verify(args[1]); Console.WriteLine("Verified"); return 0; }
            if(args.Length==2 && args[0]=="--uninstall") { InstallCore.Uninstall(args[1],Console.WriteLine); return 0; }
            if(args.Length==1 && args[0]=="--self-test") return InstallerTests.Run();
            if(args.Length>0 && !(args.Length==1 && args[0]=="--launch")) throw new ArgumentException("Unknown installer arguments.");
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new SetupForm(args.Length==1)); return 0;
        }
        catch(Exception e) { Console.Error.WriteLine(e.Message); if(args.Length==0 || args[0]=="--launch") MessageBox.Show(e.Message,"Starsiege Enhanced AI"); return 1; }
    }
}
