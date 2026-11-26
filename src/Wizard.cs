// SpellForce Weather Fix – Installationsassistent (2 Schritte, englische Oberfläche)
// Schritt 1: SpellForce.exe wählen (Liste gefundener Installationen + „Browse…“), „Next“ grau ohne gültige exe, „Cancel“
// rechts daneben. Schritt 2: Ergebnis (installiert / schon installiert / nicht kompatibel / Fehler) mit „Finish“.
// Fehlen Schreibrechte (Program Files), startet sich das Programm mit Administratorrechten neu (--apply "<Pfad>")
// und zeigt dort gleich Schritt 2.
// WICHTIG beim Bauen mit mcs: gegen die .NET-4.8-Referenzassemblys (/usr/lib/mono/4.8-api, -nostdlib) übersetzen, sonst
// bindet mcs Mono-eigene Überladungen (z. B. string.Split(char, StringSplitOptions)), die es in .NET Framework nicht gibt –
// das Programm stürzte dadurch unter Windows beim Start lautlos ab (26.11.). Befehl in build.sh.
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Windows.Forms;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        // Fehler nie still schlucken: jede unerwartete Ausnahme als Meldung zeigen
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (s, e) => Fatal(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (s, e) => Fatal(e.ExceptionObject as Exception);
        try
        {
            string apply = null;
            for (int i = 0; i + 1 < args.Length; i++) if (args[i] == "--apply") apply = args[i + 1];
            Application.Run(new WizardForm(apply));
        }
        catch (Exception ex) { Fatal(ex); }
    }

    static void Fatal(Exception ex)
    {
        MessageBox.Show("An unexpected error occurred:\n\n" + ex, "SpellForce Weather Fix",
            MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}

sealed class WizardForm : Form
{
    const string Title = "SpellForce Weather Fix";
    const string AppVersion = "1.0";

    readonly Label headTitle = new Label(), headSub = new Label();
    readonly Panel page1 = new Panel(), page2 = new Panel();
    readonly ComboBox pathBox = new ComboBox();
    readonly Button browse = new Button(), next = new Button(), cancel = new Button(), finish = new Button();
    readonly PictureBox resultIcon = new PictureBox();
    readonly Label resultText = new Label();

    public WizardForm(string applyPath)
    {
        Text = Title + " Setup";
        Font = new Font("Segoe UI", 9f);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        ClientSize = new Size(540, 380);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = true;
        StartPosition = FormStartPosition.CenterScreen;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        // Kopfbereich
        var head = new Panel { BackColor = Color.White, Location = new Point(0, 0), Size = new Size(540, 64) };
        headTitle.Font = new Font(Font, FontStyle.Bold);
        headTitle.Location = new Point(20, 12); headTitle.AutoSize = true;
        headSub.Location = new Point(32, 34); headSub.AutoSize = true;
        head.Controls.Add(headTitle); head.Controls.Add(headSub);
        Controls.Add(head);
        Controls.Add(new Label { BorderStyle = BorderStyle.Fixed3D, Location = new Point(0, 64), Size = new Size(540, 2) });

        // Seite 1
        page1.Location = new Point(0, 66); page1.Size = new Size(540, 256);
        var intro = new Label
        {
            Location = new Point(32, 16), Size = new Size(476, 86),
            Text = "This patch makes every map show its own weather right after loading. Without it, the game " +
                   "always starts with a clear sky and switches to the map's weather only after about 90 seconds.\n\n" +
                   "Supported versions: Steam 1.61, GOG 1.54 and CD (JoWooD) 1.52.",
        };
        var lbl = new Label { Text = "Select SpellForce.exe:", Location = new Point(32, 112), AutoSize = true };
        pathBox.Location = new Point(32, 134); pathBox.Size = new Size(380, 24);
        pathBox.DropDownStyle = ComboBoxStyle.DropDown;
        foreach (var p in WeatherPatcher.FindInstalls()) pathBox.Items.Add(p);
        pathBox.TextChanged += (s, e) => UpdateNext();
        pathBox.SelectedIndexChanged += (s, e) => UpdateNext();
        browse.Text = "Browse..."; browse.Location = new Point(420, 133); browse.Size = new Size(88, 26);
        browse.Click += OnBrowse;
        var hint = new Label
        {
            Location = new Point(32, 172), Size = new Size(476, 40), ForeColor = SystemColors.GrayText,
            Text = "Please close the game before continuing. A backup of the original file is saved next to it as " +
                   "SpellForce.exe" + WeatherPatcher.BackupSuffix + ".",
        };
        page1.Controls.AddRange(new Control[] { intro, lbl, pathBox, browse, hint });
        Controls.Add(page1);

        // Seite 2
        page2.Location = page1.Location; page2.Size = page1.Size; page2.Visible = false;
        resultIcon.Location = new Point(32, 20); resultIcon.Size = new Size(32, 32);
        resultText.Location = new Point(80, 20); resultText.Size = new Size(428, 220);
        page2.Controls.Add(resultIcon); page2.Controls.Add(resultText);
        Controls.Add(page2);

        // Fußbereich: Weiter, rechts daneben Abbrechen; auf Seite 2 nur Beenden
        Controls.Add(new Label { BorderStyle = BorderStyle.Fixed3D, Location = new Point(0, 322), Size = new Size(540, 2) });
        next.Text = "Next >"; next.Location = new Point(334, 338); next.Size = new Size(88, 28);
        cancel.Text = "Cancel"; cancel.Location = new Point(432, 338); cancel.Size = new Size(88, 28);
        finish.Text = "Finish"; finish.Location = new Point(432, 338); finish.Size = new Size(88, 28); finish.Visible = false;
        next.Click += OnNext;
        cancel.Click += (s, e) => Close();
        finish.Click += (s, e) => Close();
        Controls.AddRange(new Control[] { next, cancel, finish });
        AcceptButton = next; CancelButton = cancel;

        headTitle.Text = Title + " " + AppVersion;
        headSub.Text = "Select your SpellForce installation.";
        if (pathBox.Items.Count > 0) pathBox.SelectedIndex = 0;
        UpdateNext();

        if (applyPath != null)
        {
            pathBox.Text = applyPath;
            Shown += (s, e) => Run(applyPath, false);
        }
    }

    string SelectedPath => (pathBox.Text ?? "").Trim().Trim('"');

    void UpdateNext()
    {
        var p = SelectedPath;
        bool ok = false;
        try { ok = p.Length > 0 && p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(p); } catch { }
        next.Enabled = ok;
    }

    void OnBrowse(object sender, EventArgs e)
    {
        using (var dlg = new OpenFileDialog())
        {
            dlg.Title = "Select SpellForce.exe";
            dlg.Filter = "SpellForce (SpellForce*.exe)|SpellForce*.exe|Programs (*.exe)|*.exe";
            dlg.CheckFileExists = true;
            try
            {
                var p = SelectedPath;
                if (File.Exists(p)) dlg.InitialDirectory = Path.GetDirectoryName(p);
            }
            catch { }
            if (dlg.ShowDialog(this) == DialogResult.OK) pathBox.Text = dlg.FileName;
        }
    }

    void OnNext(object sender, EventArgs e)
    {
        var path = Path.GetFullPath(SelectedPath);
        var name = Path.GetFileNameWithoutExtension(path);
        if (Process.GetProcessesByName(name).Length > 0)
        {
            MessageBox.Show(this, "SpellForce is still running. Please close the game and click Next again.", Title,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        Run(path, true);
    }

    void Run(string path, bool mayElevate)
    {
        Cursor = Cursors.WaitCursor;
        try
        {
            var info = WeatherPatcher.Apply(path);
            string extra = "";
            if (info.State == PatchState.Original || info.State == PatchState.PatchedOld) extra = PatchSibling(path);
            ShowResult(path, info, extra);
        }
        catch (UnauthorizedAccessException) when (mayElevate && !IsAdmin())
        {
            if (Elevate(path)) { Close(); return; }
            ShowError(path, "Administrator rights are required to change files in this folder.");
        }
        catch (InvalidDataException ex)
        {
            ShowResult(path, new PatchInfo { State = PatchState.Unknown, Reason = ex.Message }, "");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException)
        {
            ShowError(path, ex.Message);
        }
        finally { Cursor = Cursors.Default; }
    }

    // Steam-Ordner: SpellForce_mod.exe hat dieselbe Wetter-Routine – mitpatchen, falls vorhanden und unverändert
    static string PatchSibling(string path)
    {
        if (!string.Equals(Path.GetFileName(path), "SpellForce.exe", StringComparison.OrdinalIgnoreCase)) return "";
        var mod = Path.Combine(Path.GetDirectoryName(path), "SpellForce_mod.exe");
        try
        {
            if (!File.Exists(mod)) return "";
            var st = WeatherPatcher.Inspect(mod).State;
            if ((st == PatchState.Original || st == PatchState.PatchedOld) && WeatherPatcher.Apply(mod).State == st)
                return "\n\nSpellForce_mod.exe in the same folder was patched as well.";
        }
        catch { }
        return "";
    }

    void ShowResult(string path, PatchInfo info, string extra)
    {
        switch (info.State)
        {
            case PatchState.Original:
                ShowPage2("Installation complete", "The Weather Fix was installed successfully.", SystemIcons.Information,
                    "The Weather Fix has been installed successfully.\n\n" +
                    "Game version:  " + info.Version + "\n" +
                    "File:  " + path + "\n" +
                    "Backup:  " + Path.GetFileName(path) + WeatherPatcher.BackupSuffix + extra + "\n\n" +
                    "Every map now shows its own weather right after loading. To undo the patch, delete the patched " +
                    "file and rename the backup back to " + Path.GetFileName(path) + ".");
                break;
            case PatchState.PatchedOld:
                ShowPage2("Update complete", "The Weather Fix was updated successfully.", SystemIcons.Information,
                    "An older version of the Weather Fix was found and has been updated.\n\n" +
                    "Game version:  " + info.Version + "\n" +
                    "File:  " + path + extra + "\n\n" +
                    "The new version also fixes a clear sky that could still appear on the first map after starting the game.");
                break;
            case PatchState.Patched:
                ShowPage2("Already installed", "No changes were made.", SystemIcons.Information,
                    "The Weather Fix is already installed in this file.\n\n" +
                    "Game version:  " + info.Version + "\n" +
                    "File:  " + path);
                break;
            default:
                ShowPage2("Not compatible", "The patch could not be installed.", SystemIcons.Warning,
                    "This file is not compatible with the Weather Fix. No changes were made.\n\n" +
                    "File:  " + path + "\n" +
                    "Reason:  " + info.Reason + "\n\n" +
                    "Supported versions: SpellForce Platinum Edition – Steam 1.61, GOG 1.54 and CD (JoWooD) 1.52.");
                break;
        }
    }

    void ShowError(string path, string why) =>
        ShowPage2("Installation failed", "The patch could not be installed.", SystemIcons.Error,
            "The patch could not be written. The game file was not changed.\n\n" +
            "File:  " + path + "\n" +
            "Reason:  " + why);

    void ShowPage2(string title, string sub, Icon icon, string text)
    {
        headTitle.Text = title; headSub.Text = sub;
        resultIcon.Image = icon.ToBitmap();
        resultText.Text = text;
        page1.Visible = false; page2.Visible = true;
        next.Visible = false; cancel.Visible = false; finish.Visible = true;
        AcceptButton = finish; CancelButton = finish;
        finish.Focus();
    }

    static bool IsAdmin()
    {
        try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
        catch { return false; }
    }

    static bool Elevate(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--apply \"" + path + "\"")
            { Verb = "runas", UseShellExecute = true });
            return true;
        }
        catch (Win32Exception) { return false; }   // Benutzer hat die Rückfrage abgelehnt
    }
}
