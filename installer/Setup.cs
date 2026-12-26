// Установщик и удаление Kapla.
// Собирается компилятором .NET Framework, который есть в каждой Windows 11 (синтаксис C# 5).
// С вложенным архивом программа устанавливает, без него (Uninstall.exe) удаляет.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Kapla: установка")]
[assembly: AssemblyProduct("Kapla")]
[assembly: AssemblyVersion("15.0.0.0")]

namespace GlassIsland.Installer
{
    internal static class Program
    {
        public const string Title = "Kapla";

        // Без окон: Kapla-Setup.exe /S [/DIR путь] [/PORTABLE] [/AUTOSTART]
        //           Uninstall.exe /S [/PURGE]
        [STAThread]
        private static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool silent = Has(args, "/S");
            try
            {
                if (!Payload.Exists) return Uninstall(args, silent);

                string problem = Setup.CheckSystem();
                if (problem != null) throw new InvalidOperationException(problem);
                if (!silent)
                {
                    new SetupWindow().ShowDialog();
                    return 0;
                }
                var options = new Options
                {
                    Folder = Value(args, "/DIR") ?? Setup.DefaultFolder,
                    Portable = Has(args, "/PORTABLE"),
                    Autostart = Has(args, "/AUTOSTART"),
                };
                Setup.Install(options, delegate { });
                return 0;
            }
            catch (Exception e)
            {
                if (silent) Console.Error.WriteLine(e);
                else MessageWindow.Show(e.Message);
                return 1;
            }
        }

        private static int Uninstall(string[] args, bool silent)
        {
            string folder = Value(args, "/REMOVE");
            if (folder != null)
            {
                Setup.Remove(folder, Has(args, "/PURGE"));
                if (!silent) MessageWindow.Show("Виджет удалён.");
                return 0;
            }

            folder = Path.GetDirectoryName(Application.ExecutablePath);
            if (!Setup.IsOurs(folder)) throw new InvalidOperationException("Рядом нет установленного виджета.");
            bool purge = Has(args, "/PURGE");
            if (!silent)
            {
                var window = new UninstallWindow(folder);
                window.ShowDialog();
                if (!window.Confirmed) return 0;
                purge = window.Purge;
            }

            // Запущенный файл не может удалить сам себя, поэтому работу заканчивает его копия.
            string copy = Path.Combine(Path.GetTempPath(), "Kapla-Uninstall-" + Guid.NewGuid().ToString("N") + ".exe");
            File.Copy(Application.ExecutablePath, copy);
            string line = "/REMOVE \"" + folder + "\"" + (silent ? " /S" : "") + (purge ? " /PURGE" : "");
            Process.Start(new ProcessStartInfo(copy, line) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() }).Dispose();
            return 0;
        }

        private static bool Has(string[] args, string name)
        {
            return Array.Exists(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
        }

        private static string Value(string[] args, string name)
        {
            int i = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
    }

    internal sealed class Options
    {
        public string Folder;
        public bool Portable, Autostart;
    }

    /// <summary>Архив и распаковщик 7-Zip, вложенные в установщик.</summary>
    internal static class Payload
    {
        private static readonly Assembly Self = Assembly.GetExecutingAssembly();

        public static bool Exists
        {
            get { return Array.IndexOf(Self.GetManifestResourceNames(), "payload.7z") >= 0; }
        }

        public static void Unpack(string target, Action<int> progress)
        {
            string temp = Path.Combine(Path.GetTempPath(), "Kapla-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                foreach (string name in new[] { "7z.exe", "7z.dll", "payload.7z" })
                    using (Stream from = Self.GetManifestResourceStream(name))
                    using (Stream to = File.Create(Path.Combine(temp, name)))
                        from.CopyTo(to, 1 << 20);

                var start = new ProcessStartInfo(Path.Combine(temp, "7z.exe"),
                    "x \"" + Path.Combine(temp, "payload.7z") + "\" -o\"" + target + "\" -y -bso0 -bse2 -bsp1")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                var errors = new StringBuilder();
                using (Process unpacker = Process.Start(start))
                {
                    unpacker.ErrorDataReceived += (s, e) => { if (e.Data != null) errors.AppendLine(e.Data); };
                    unpacker.BeginErrorReadLine();
                    // 7-Zip печатает «42%» и затирает его возвратом каретки.
                    int number = 0, symbol;
                    while ((symbol = unpacker.StandardOutput.Read()) >= 0)
                    {
                        if (symbol >= '0' && symbol <= '9') number = Math.Min(number * 10 + symbol - '0', 1000);
                        else
                        {
                            if (symbol == '%' && number <= 100) progress(number);
                            number = 0;
                        }
                    }
                    unpacker.WaitForExit();
                    if (unpacker.ExitCode != 0)
                        throw new IOException("Не удалось распаковать файлы (код " + unpacker.ExitCode + ").\n" + errors);
                }
            }
            finally
            {
                try { Directory.Delete(temp, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    internal static class Setup
    {
        // До версии 20 виджет назывался «Стеклянный остров». Имена в реестре и папка данных прежние, чтобы установка поверх стала обновлением.
        private const string OldExe = "GlassIsland.exe", OldTitle = "Стеклянный остров";
        private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\GlassIsland";
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValue = "GlassIsland"; // то же имя, что в Settings.cs
        private const string HostName = "com.glassisland.host"; // то же имя, что в Browser.cs
        private const long NeededBytes = 700L << 20;

        private static readonly string LocalData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        private static readonly string DataFolder = Path.Combine(LocalData, "GlassIsland");

        public static string DefaultFolder
        {
            get
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(UninstallKey))
                {
                    string old = key == null ? null : key.GetValue("InstallLocation") as string;
                    return !string.IsNullOrEmpty(old) ? old : Path.Combine(LocalData, "Programs", "Kapla");
                }
            }
        }

        public static string CheckSystem()
        {
            object build = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuildNumber", "0");
            int number;
            if (!int.TryParse(build as string, out number) || number < 22000) return "Виджету нужна Windows 11.";
            return null;
        }

        public static bool IsOurs(string folder)
        {
            return File.Exists(Path.Combine(folder, "Kapla.exe")) || File.Exists(Path.Combine(folder, OldExe));
        }

        /// <summary>Виджет всегда получает отдельную папку: при удалении она стирается, чужих файлов в ней быть не должно.</summary>
        public static string ResolveFolder(string chosen)
        {
            if (string.IsNullOrWhiteSpace(chosen) || !Path.IsPathRooted(chosen.Trim())) throw new IOException("Укажите полный путь к папке.");
            string folder = Path.GetFullPath(chosen.Trim());
            if (Path.GetPathRoot(folder) != folder) folder = folder.TrimEnd('\\');
            if (IsFree(folder)) return folder;
            folder = Path.Combine(folder, "Kapla");
            if (IsFree(folder)) return folder;
            throw new IOException("В этой папке уже есть другие файлы. Выберите другую:\n" + folder);
        }

        private static bool IsFree(string folder)
        {
            if (Path.GetPathRoot(folder) == folder) return false;
            return !Directory.Exists(folder) || IsOurs(folder) || Directory.GetFileSystemEntries(folder).Length == 0;
        }

        /// <summary>Возвращает путь к установленной программе.</summary>
        public static string Install(Options options, Action<int> progress)
        {
            string folder = ResolveFolder(options.Folder);
            string root = Path.GetPathRoot(folder);
            if (!root.StartsWith(@"\\") && new DriveInfo(root).AvailableFreeSpace < NeededBytes)
                throw new IOException("На диске " + root + " нужно хотя бы 700 МБ свободного места.");

            Directory.CreateDirectory(folder);
            StopRunning(folder);
            Payload.Unpack(folder, progress);

            string exe = Path.Combine(folder, "Kapla.exe");
            foreach (string old in new[] { OldExe, "island.ico" }) Retry(() => File.Delete(Path.Combine(folder, old)));
            if (options.Portable) return exe;

            string icon = Path.Combine(folder, "Kapla.ico");
            DeleteOldLinks();
            Shortcut.Create(StartMenuLink, exe, icon);
            Shortcut.Create(DesktopLink, exe, icon);

            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (options.Autostart) key.SetValue(RunValue, "\"" + exe + "\" --startup"); // то же слово, что в Settings.cs
                else if (IsInside(key.GetValue(RunValue) as string, folder)) key.DeleteValue(RunValue, false);
            }
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                string uninstall = "\"" + Path.Combine(folder, "Uninstall.exe") + "\"";
                key.SetValue("DisplayName", Program.Title);
                key.SetValue("DisplayVersion", Assembly.GetExecutingAssembly().GetName().Version.ToString(2));
                key.SetValue("DisplayIcon", icon);
                key.SetValue("InstallLocation", folder);
                key.SetValue("UninstallString", uninstall);
                key.SetValue("QuietUninstallString", uninstall + " /S");
                key.SetValue("EstimatedSize", (int)(SizeOf(folder) >> 10), RegistryValueKind.DWord);
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
            return exe;
        }

        public static void Remove(string folder, bool purge)
        {
            folder = Path.GetFullPath(folder).TrimEnd('\\');
            if (!IsOurs(folder)) throw new InvalidOperationException("Виджет в этой папке не найден:\n" + folder);
            StopRunning(folder);

            // Записи другой копии виджета не трогаем.
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey, true))
                if (key != null && IsInside(key.GetValue(RunValue) as string, folder)) key.DeleteValue(RunValue, false);
            bool registered;
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(UninstallKey))
                registered = key != null && string.Equals(key.GetValue("InstallLocation") as string, folder, StringComparison.OrdinalIgnoreCase);
            if (registered)
            {
                Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
                File.Delete(StartMenuLink);
                File.Delete(DesktopLink);
                DeleteOldLinks();
            }
            RemoveBrowserBridge(folder);

            foreach (string name in new[] { "dragshift", "converter", "extension" })
            {
                string path = Path.Combine(folder, name);
                Retry(() => { if (Directory.Exists(path)) Directory.Delete(path, true); });
            }
            // Программа последней: пока он на месте, прерванное удаление можно повторить.
            foreach (string name in new[] { "island.ico", "Kapla.ico", "Uninstall.exe", OldExe, "Kapla.exe" })
                Retry(() => File.Delete(Path.Combine(folder, name)));
            if (Directory.GetFileSystemEntries(folder).Length == 0) Retry(() => Directory.Delete(folder));
            if (purge && Directory.Exists(DataFolder)) Retry(() => Directory.Delete(DataFolder, true));
        }

        private static void RemoveBrowserBridge(string folder)
        {
            string manifest = Path.Combine(DataFolder, HostName + ".json");
            if (!File.Exists(manifest)) return;
            var json = new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(File.ReadAllText(manifest)) as Dictionary<string, object>;
            object path;
            if (json == null || !json.TryGetValue("path", out path) || !IsInside(path as string, folder)) return;
            foreach (string browser in new[] { @"Google\Chrome", @"Microsoft\Edge", @"BraveSoftware\Brave-Browser", "Chromium" })
                Registry.CurrentUser.DeleteSubKey(@"Software\" + browser + @"\NativeMessagingHosts\" + HostName, false);
            File.Delete(manifest);
        }

        /// <summary>Закрывает только виджет из этой папки; конвертер Windows закрывает вместе с ним.</summary>
        private static void StopRunning(string folder)
        {
            foreach (string name in new[] { "Kapla", "GlassIsland", "DragShift", "Filee" })
                foreach (Process process in Process.GetProcessesByName(name))
                    using (process)
                    {
                        try
                        {
                            if (!IsInside(process.MainModule.FileName, folder)) continue;
                            process.Kill();
                            process.WaitForExit(5000);
                        }
                        catch (InvalidOperationException) { } // уже закрылся
                        catch (System.ComponentModel.Win32Exception) { } // чужой процесс или уже закрывается
                    }
        }

        private static bool IsInside(string path, string folder)
        {
            return path != null && path.TrimStart('"').StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase);
        }

        private static void Retry(Action action)
        {
            for (int attempt = 0; ; attempt++)
            {
                try { action(); return; }
                catch (IOException) { if (attempt == 20) throw; }
                catch (UnauthorizedAccessException) { if (attempt == 20) throw; }
                Thread.Sleep(250);
            }
        }

        private static long SizeOf(string folder)
        {
            long size = 0;
            foreach (string file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories)) size += new FileInfo(file).Length;
            return size;
        }

        private static void DeleteOldLinks()
        {
            foreach (Environment.SpecialFolder place in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.DesktopDirectory })
                File.Delete(Path.Combine(Environment.GetFolderPath(place), OldTitle + ".lnk"));
        }

        private static string StartMenuLink
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Program.Title + ".lnk"); }
        }

        private static string DesktopLink
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Program.Title + ".lnk"); }
        }
    }

    /// <summary>Ярлык через IShellLinkW: WScript.Shell портит русские имена на нерусской Windows.</summary>
    internal static class Shortcut
    {
        public static void Create(string link, string exe, string icon)
        {
            var shell = (IShellLinkW)new ShellLink();
            shell.SetPath(exe);
            shell.SetWorkingDirectory(Path.GetDirectoryName(exe));
            shell.SetIconLocation(icon, 0);
            ((IPersistFile)shell).Save(link, true);
            Marshal.FinalReleaseComObject(shell);
        }

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLink { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkW
        {
            void GetPath(IntPtr file, int size, IntPtr data, uint flags);
            void GetIDList(out IntPtr list);
            void SetIDList(IntPtr list);
            void GetDescription(IntPtr name, int size);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetWorkingDirectory(IntPtr folder, int size);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string folder);
            void GetArguments(IntPtr args, int size);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(out short key);
            void SetHotkey(short key);
            void GetShowCmd(out int command);
            void SetShowCmd(int command);
            void GetIconLocation(IntPtr path, int size, out int index);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
            void Resolve(IntPtr window, uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
        }
    }
}
