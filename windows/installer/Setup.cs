// Installateur et désinstallateur de Gaugee. Compilé pour .NET Framework 4.8, présent d'office dans Windows 11.
// Avec l'archive embarquée : installe. Sans elle (Uninstall.exe) : désinstalle. Option /S : sans fenêtre.
// Avec /S, /restart relance l'app à la fin, dans la zone de notification si /tray est présent : c'est ainsi que Gaugee se met à jour.
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

// Sans cette déclaration, .NET Framework ne sait pas lire les images PNG de app.ico.
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

static class Setup
{
    const string App = "Gaugee";
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + App;
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", App);
    static readonly string Exe = Path.Combine(Dir, App + ".exe");
    static readonly string Shortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), App + ".lnk");
    static readonly string SettingsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), App);

    // L'app s'appelait Pereeph jusqu'à la 1.2 : l'installation la remplace et reprend ses réglages.
    const string Former = "Pereeph";
    static readonly string FormerDir = Path.Combine(Path.GetDirectoryName(Dir), Former);

    [DllImport("user32")] static extern bool SetProcessDPIAware();

    [STAThread]
    static int Main(string[] args)
    {
        bool silent = args.Contains("/S"), install = Assembly.GetExecutingAssembly().GetManifestResourceInfo("payload.zip") != null;
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        if (!Environment.Is64BitOperatingSystem) return Fail("Gaugee nécessite un Windows 64 bits.", silent);

        // Un programme ne peut pas supprimer son propre fichier : la désinstallation se poursuit depuis une copie temporaire.
        if (!install && !args.Contains("/temp"))
        {
            if (!silent && MessageBox.Show("Désinstaller Gaugee et ses réglages ?", App, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 1;
            var copy = Path.Combine(Path.GetTempPath(), App + "-Uninstall.exe");
            File.Copy(Application.ExecutablePath, copy, true);
            Process.Start(new ProcessStartInfo(copy, "/temp" + (silent ? " /S" : "")) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
            return 0;
        }
        if (install && !silent) { Application.Run(new SetupForm()); return 0; }
        try
        {
            if (install) Install(); else Uninstall();
        }
        catch (Exception e) { return Fail(e.Message, silent); }
        finally { if (install && args.Contains("/restart")) Restart(args.Contains("/tray")); }
        if (!install && !silent) MessageBox.Show("Gaugee a été désinstallé.", App, MessageBoxButtons.OK, MessageBoxIcon.Information);
        return 0;
    }

    // Après un échec aussi : l'ancienne version est alors toujours en place.
    static void Restart(bool tray)
    {
        CloseApp(App, Dir); // si l'installation a échoué avant de la fermer
        if (File.Exists(Exe)) Process.Start(new ProcessStartInfo(Exe, tray ? "--tray" : "") { UseShellExecute = false, WorkingDirectory = Dir });
    }

    static int Fail(string message, bool silent)
    {
        if (!silent) MessageBox.Show(message, App, MessageBoxButtons.OK, MessageBoxIcon.Error);
        return 2;
    }

    static void Install()
    {
        string next = Dir + ".new", old = Dir + ".old";
        DeleteDir(next);
        DeleteDir(old);
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))
        using (var zip = new ZipArchive(stream)) zip.ExtractToDirectory(next);

        // L'ancienne version n'est retirée qu'une fois la nouvelle entièrement copiée.
        CloseApp(App, Dir);
        CloseApp(Former, null);
        if (Directory.Exists(Dir)) Retry(() => Directory.Move(Dir, old));
        try { Retry(() => Directory.Move(next, Dir)); }
        catch { if (Directory.Exists(old)) Directory.Move(old, Dir); throw; }
        try { DeleteDir(old); } catch (IOException) { } catch (UnauthorizedAccessException) { } // retiré à la prochaine installation

        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic link = shell.CreateShortcut(Shortcut);
        link.TargetPath = Exe;
        link.WorkingDirectory = Dir;
        link.Save();

        using (var key = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            var uninstall = "\"" + Path.Combine(Dir, "Uninstall.exe") + "\"";
            key.SetValue("DisplayName", App);
            key.SetValue("DisplayVersion", Application.ProductVersion);
            key.SetValue("DisplayIcon", Exe);
            key.SetValue("InstallLocation", Dir);
            key.SetValue("UninstallString", uninstall);
            key.SetValue("QuietUninstallString", uninstall + " /S");
            key.SetValue("EstimatedSize", (int)(new DirectoryInfo(Dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) / 1024));
            key.SetValue("NoModify", 1);
            key.SetValue("NoRepair", 1);
        }
        ReplaceFormer();
    }

    // Appelé une fois Gaugee en place : un échec ici ne doit pas faire échouer l'installation.
    static void ReplaceFormer()
    {
        try
        {
            var roaming = Path.GetDirectoryName(SettingsDir);
            var settings = Path.Combine(roaming, Former, "settings.json");
            if (File.Exists(settings) && !File.Exists(Path.Combine(SettingsDir, "settings.json")))
            {
                Directory.CreateDirectory(SettingsDir);
                File.Copy(settings, Path.Combine(SettingsDir, "settings.json"));
            }
            using (var run = Registry.CurrentUser.OpenSubKey(RunKey, true))
                if (run != null && run.GetValue(Former) != null)
                {
                    run.SetValue(App, "\"" + Exe + "\" --tray");
                    run.DeleteValue(Former);
                }
            Retry(() => DeleteDir(FormerDir));
            DeleteDir(Path.Combine(roaming, Former));
            File.Delete(Path.Combine(Path.GetDirectoryName(Shortcut), Former + ".lnk"));
            Registry.CurrentUser.DeleteSubKeyTree(UninstallKey.Substring(0, UninstallKey.Length - App.Length) + Former, false);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static void Uninstall()
    {
        CloseApp(App, Dir);
        Retry(() => DeleteDir(Dir));
        DeleteDir(SettingsDir);
        File.Delete(Shortcut);
        using (var run = Registry.CurrentUser.OpenSubKey(RunKey, true))
            if (run != null && ((run.GetValue(App) as string) ?? "").IndexOf(Dir + "\\", StringComparison.OrdinalIgnoreCase) >= 0) run.DeleteValue(App);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
    }

    static void DeleteDir(string path) { if (Directory.Exists(path)) Directory.Delete(path, true); }

    // Sans dossier : ferme l'app où qu'elle soit.
    static void CloseApp(string app, string dir)
    {
        foreach (var p in Process.GetProcessesByName(app))
            using (p)
                try
                {
                    if (dir != null && !string.Equals(p.MainModule.FileName, Path.Combine(dir, app + ".exe"), StringComparison.OrdinalIgnoreCase)) continue;
                    p.Kill();
                    p.WaitForExit(5000);
                }
                catch (InvalidOperationException) { } // déjà fermé
                catch (System.ComponentModel.Win32Exception) { } // processus d'un autre utilisateur
    }

    // Un antivirus peut retenir un fichier quelques instants.
    static void Retry(Action action)
    {
        for (int i = 0; ; i++)
            try { action(); return; }
            catch (Exception e)
            {
                if (i == 10 || !(e is IOException || e is UnauthorizedAccessException)) throw;
                Thread.Sleep(300);
            }
    }

    class SetupForm : Form
    {
        readonly Label status = new Label { Left = 112, Top = 62, Width = 330, Height = 44, ForeColor = Color.FromArgb(90, 90, 90) };
        readonly ProgressBar progress = new ProgressBar { Left = 28, Top = 116, Width = 414, Height = 6, Style = ProgressBarStyle.Marquee, Visible = false };
        readonly Button action = new Button { Left = 302, Top = 142, Width = 140, Height = 36, Text = "Installer", FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(79, 70, 229), ForeColor = Color.White };
        bool busy, done;

        public SetupForm()
        {
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(470, 200);
            Text = "Installation de Gaugee";
            Font = new Font("Segoe UI", 9.75f);
            BackColor = Color.White;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            using (var big = new Icon(Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"), 256, 256))
                Controls.Add(new PictureBox { Left = 28, Top = 28, Width = 64, Height = 64, SizeMode = PictureBoxSizeMode.Zoom, Image = big.ToBitmap() });
            Controls.Add(new Label { Left = 109, Top = 24, Width = 330, Height = 34, Text = App + " " + Application.ProductVersion, Font = new Font("Segoe UI Semibold", 16) });
            status.Text = "La batterie de vos périphériques, toujours visible.";
            action.FlatAppearance.BorderSize = 0;
            action.Click += OnAction;
            Controls.AddRange(new Control[] { status, progress, action });
            AcceptButton = action;
            FormClosing += (s, e) => e.Cancel = busy;
            ResumeLayout();
        }

        async void OnAction(object sender, EventArgs e)
        {
            if (done) { Process.Start(new ProcessStartInfo(Exe) { UseShellExecute = false, WorkingDirectory = Dir }); Close(); return; }
            busy = true;
            action.Enabled = false;
            progress.Visible = true;
            status.Text = "Installation en cours…";
            try
            {
                // Le raccourci passe par un composant COM qui exige un thread STA.
                var finished = new TaskCompletionSource<bool>();
                var worker = new Thread(() => { try { Install(); finished.SetResult(true); } catch (Exception x) { finished.SetException(x); } });
                worker.SetApartmentState(ApartmentState.STA);
                worker.Start();
                await finished.Task;
                done = true;
                status.Text = "Gaugee est installé. Vous le retrouverez dans le menu Démarrer.";
                action.Text = "Lancer Gaugee";
            }
            catch (Exception x)
            {
                status.Text = "Échec : " + x.Message;
                action.Text = "Réessayer";
            }
            busy = false;
            progress.Visible = false;
            action.Enabled = true;
        }
    }
}
