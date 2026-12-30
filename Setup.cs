using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("F5 Voice Typing Setup")]
[assembly: AssemblyVersion("1.0.0.0")]

internal static class Setup
{
    const string Name = "F5VoiceTyping";
    const string Title = "F5 Voice Typing";
    const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string On = "Включить диктовку F5.lnk";
    const string Off = "Отключить диктовку F5.lnk";
    static readonly string Folder = Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "Programs", Name);
    static readonly string Menu = Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.Programs), Name);
    static readonly string App = Path.Combine(Folder, Name + ".exe");
    static readonly string Command = "\"" + App + "\"";

    static bool Stop()
    {
        EventWaitHandle stop;
        if (!EventWaitHandle.TryOpenExisting(@"Local\F5VoiceTyping.Stop", out stop)) return false;
        using (stop)
        {
            foreach (var p in Process.GetProcessesByName(Name))
            using (p)
            {
                if (p.SessionId != Process.GetCurrentProcess().SessionId || p.HasExited) continue;
                if (!String.Equals(p.MainModule.FileName, App, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Закройте копию F5VoiceTyping из другой папки.");
                stop.Set();
                if (!p.WaitForExit(5000)) throw new IOException("Не удалось остановить F5VoiceTyping.");
                return true;
            }
        }
        return false;
    }

    static void Shortcut(string file, string args)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
        dynamic link = shell.CreateShortcut(Path.Combine(Menu, file));
        link.TargetPath = App;
        link.Arguments = args;
        link.WorkingDirectory = Folder;
        link.Save();
    }

    static void DeleteIfEmpty(string dir)
    {
        if (Directory.Exists(dir) && Directory.GetFileSystemEntries(dir).Length == 0)
            Directory.Delete(dir);
    }

    static void RemoveShortcuts()
    {
        if (!Directory.Exists(Menu)) return;
        File.Delete(Path.Combine(Menu, On));
        File.Delete(Path.Combine(Menu, Off));
        DeleteIfEmpty(Menu);
    }

    static void Install(RegistryKey key)
    {
        var startup = key.GetValue(Name);
        if (startup != null && !Command.Equals(startup))
            throw new IOException("В автозагрузке уже есть F5VoiceTyping из другой папки.");
        Directory.CreateDirectory(Folder);
        string temp = Path.Combine(Folder, Path.GetRandomFileName());
        string backup = temp + ".old";
        bool existing = File.Exists(App), running = false, replaced = false;
        try
        {
            using (var input = Assembly.GetExecutingAssembly().GetManifestResourceStream(Name + ".exe"))
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                input.CopyTo(output);
            running = Stop();
            if (existing) File.Replace(temp, App, backup);
            else File.Move(temp, App);
            replaced = true;
            using (var p = Process.Start(App, "--enable"))
            {
                if (p.WaitForExit(1500))
                    throw new IOException(p.ExitCode == 1409 ? "Клавиша F5 занята другой программой."
                        : "Не удалось запустить F5VoiceTyping. Код " + p.ExitCode);
                if (!Command.Equals(key.GetValue(Name)))
                    throw new IOException("Не удалось настроить автозапуск.");
            }
            Directory.CreateDirectory(Menu);
            Shortcut(On, "--enable");
            Shortcut(Off, "--disable");
            File.Delete(backup);
        }
        catch
        {
            if (replaced)
            {
                Stop();
                if (startup != null) key.SetValue(Name, startup);
                else if (Command.Equals(key.GetValue(Name))) key.DeleteValue(Name, false);
                if (existing) File.Replace(backup, App, null);
                else { File.Delete(App); RemoveShortcuts(); }
            }
            if (running) Process.Start(App);
            throw;
        }
        finally
        {
            File.Delete(temp);
            if (!existing) DeleteIfEmpty(Folder);
        }
    }

    static void Remove(RegistryKey key)
    {
        Stop();
        if (Command.Equals(key.GetValue(Name))) key.DeleteValue(Name, false);
        if (File.Exists(App)) File.Delete(App);
        RemoveShortcuts();
        DeleteIfEmpty(Folder);
    }

    static bool ChooseRemove()
    {
        using (var form = new Form {
            Text = Title, ClientSize = new Size(454, 204), MinimizeBox = false,
            MaximizeBox = false, FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen, AutoScaleMode = AutoScaleMode.Dpi,
            Font = new Font("Segoe UI", 10)
        })
        {
            bool exists = File.Exists(App);
            var install = new Button { Text = exists ? "Переустановить" : "Установить",
                Bounds = new Rectangle(18, 148, 152, 36), DialogResult = DialogResult.OK };
            var remove = new Button { Text = "Удалить", Bounds = new Rectangle(182, 148, 118, 36),
                DialogResult = DialogResult.Yes, Visible = exists };
            var cancel = new Button { Text = "Отмена", Bounds = new Rectangle(314, 148, 120, 36),
                DialogResult = DialogResult.Cancel };
            form.Controls.AddRange(new Control[] {
                new Label { Text = "Голосовой ввод по F5", Font = new Font("Segoe UI", 15, FontStyle.Bold),
                    Bounds = new Rectangle(14, 14, 425, 36) },
                new Label { Text = "F5 запускает диктовку Windows и закрывает панель при повторном нажатии. Утилита будет запускаться при входе в Windows. В браузере для обновления страницы используйте Ctrl+R.",
                    Bounds = new Rectangle(16, 55, 424, 90) }, install, remove, cancel
            });
            form.CancelButton = cancel;
            form.AcceptButton = install;
            var answer = form.ShowDialog();
            if (answer == DialogResult.Yes)
            {
                if (MessageBox.Show("Удалить утилиту, её ярлыки и автозапуск?", Title,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) return true;
            }
            if (answer != DialogResult.OK) throw new OperationCanceledException();
            return false;
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        bool interactive = args.Length == 0;
        if (!interactive && (args.Length != 1 || (args[0] != "--install" && args[0] != "--uninstall"))) return 2;
        Application.EnableVisualStyles();
        bool created;
        using (var mutex = new Mutex(true, @"Local\F5VoiceTyping.Setup", out created))
        try
        {
            if (!created) throw new IOException("Установщик уже запущен.");
            bool remove = interactive ? ChooseRemove() : args[0] == "--uninstall";
            using (var key = Registry.CurrentUser.CreateSubKey(Run))
            {
                if (remove) Remove(key);
                else Install(key);
            }
            if (interactive) MessageBox.Show(remove ? "Утилита удалена." :
                "Готово. Выберите поле ввода и нажмите F5. Ярлыки управления находятся в меню «Пуск».",
                Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
        catch (OperationCanceledException) { return 0; }
        catch (Exception e)
        {
            if (interactive) MessageBox.Show(e.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
