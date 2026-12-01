using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SteamIdle
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--session")
                return RunSession(args);

            bool startup = args.Length == 1 && args[0] == "--startup";
            Environment.SetEnvironmentVariable("SteamAppId", null);
            Environment.SetEnvironmentVariable("SteamGameId", null);
            string instanceName;
            using (var identity = WindowsIdentity.GetCurrent())
                instanceName = @"Local\SteamIdle.App." + identity.User.Value;

            bool newShowRequest;
            using (var showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, instanceName + ".Show", out newShowRequest))
            using (var mutex = new Mutex(false, instanceName))
            {
                if (!Acquire(mutex))
                {
                    if (!startup)
                    {
                        showRequest.Set();
                        if (newShowRequest)
                            RestoreWindow();
                    }
                    return 0;
                }

                try
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    using (var window = new MainWindow(startup, showRequest))
                        Application.Run(window);
                }
                finally { mutex.ReleaseMutex(); }
            }
            return 0;
        }

        private static bool Acquire(Mutex mutex)
        {
            try { return mutex.WaitOne(0); }
            catch (AbandonedMutexException) { return true; }
        }

        private static void RestoreWindow()
        {
            using (var current = Process.GetCurrentProcess())
            {
                foreach (var peer in Process.GetProcessesByName(current.ProcessName))
                {
                    using (peer)
                    {
                        if (peer.Id == current.Id || peer.SessionId != current.SessionId)
                            continue;
                        IntPtr window = peer.MainWindowHandle;
                        if (window != IntPtr.Zero && String.Equals(peer.MainWindowTitle, MainWindow.WindowTitle, StringComparison.Ordinal))
                        {
                            ShowWindow(window, 9);
                            SetForegroundWindow(window);
                        }
                    }
                }
            }
        }

        private static int RunSession(string[] args)
        {
            uint appId, account;
            if (!Console.IsInputRedirected || !Console.IsOutputRedirected || args.Length != 3 ||
                !AppId.TryRead(args[1], out appId) || !UInt32.TryParse(args[2], out account) || account == 0)
                return 2;

            var utf8 = new UTF8Encoding(false);
            using (var input = new StreamReader(Console.OpenStandardInput(), utf8))
            using (var output = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true })
            {
                try
                {
                    var context = SteamContext.Read();
                    if (context.Account != account)
                        throw new InvalidOperationException("Аккаунт Steam изменился. Откройте новую сессию.");

                    Environment.SetEnvironmentVariable("SteamAppId", appId.ToString(CultureInfo.InvariantCulture));
                    using (var steam = new SteamClient(context))
                    {
                        if (steam.CurrentAppId() != appId || !context.IsCurrent() || !steam.HasAccess(appId))
                            throw new InvalidOperationException("Steam не подтвердил запуск сессии. Проверьте доступ к игре.");

                        output.WriteLine("OK");
                        while (context.IsCurrent())
                        {
                            var command = input.ReadLineAsync();
                            while (!command.Wait(550))
                            {
                                if (!context.IsCurrent())
                                    return 0;
                                steam.DrainCallbacks();
                            }

                            string value = command.GetAwaiter().GetResult();
                            if (value == null || value == "STOP")
                                return 0;
                            if (value != "UNLOCK" && value != "CLEAR")
                            {
                                output.WriteLine("ERR Неизвестная команда.");
                                continue;
                            }

                            try { output.WriteLine("OK " + steam.UpdateAchievements(context, appId, value == "UNLOCK")); }
                            catch (Exception error) { WriteError(output, error); }
                        }
                    }
                    return 0;
                }
                catch (Exception error)
                {
                    WriteError(output, error);
                    return 1;
                }
            }
        }

        private static void WriteError(StreamWriter output, Exception error)
        {
            try { output.WriteLine("ERR " + error.GetBaseException().Message.Replace('\r', ' ').Replace('\n', ' ')); }
            catch (IOException) { }
        }

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int command);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);
    }

    internal static class AppId
    {
        internal static bool TryRead(string value, out uint appId)
        {
            value = value.Trim();
            Uri uri;
            if (Uri.TryCreate(value, UriKind.Absolute, out uri) && uri.Host.Length > 0)
            {
                string[] parts = uri.AbsolutePath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                bool web = uri.Scheme == "https" || uri.Scheme == "http";
                if (web && (uri.Host == "store.steampowered.com" || uri.Host == "steamcommunity.com") &&
                    parts.Length >= 2 && parts[0] == "app")
                    value = parts[1];
                else if (uri.Scheme == "steam" && (uri.Host == "rungameid" || uri.Host == "run") && parts.Length >= 1)
                    value = parts[0];
            }
            return UInt32.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out appId) && appId > 0 && appId < 0xFFFFFF;
        }
    }

    internal sealed class SavedSession
    {
        internal readonly uint Account;
        internal readonly List<SteamGame> Games;

        internal SavedSession(uint account, IEnumerable<SteamGame> games)
        {
            Account = account;
            Games = games.ToList();
        }
    }

    internal static class Settings
    {
        private const string AppKey = @"Software\SteamIdle";
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunEntry = "SteamIdle";

        internal static bool StartsWithWindows()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                return key != null && !String.IsNullOrWhiteSpace(key.GetValue(RunEntry) as string);
        }

        internal static void SetStartup(bool enabled)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (!enabled)
                {
                    key.DeleteValue(RunEntry, false);
                    return;
                }
                string installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SteamIdle", "SteamIdle.exe");
                string executable = File.Exists(installed) ? installed : Application.ExecutablePath;
                string command = "\"" + executable + "\" --startup";
                if (command.Length > 260)
                    throw new InvalidOperationException("Путь к программе слишком длинный для автозапуска Windows.");
                key.SetValue(RunEntry, command, RegistryValueKind.String);
            }
        }

        internal static SavedSession LoadSession()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(AppKey))
            {
                var values = key == null ? null : key.GetValue("Session") as string[];
                uint account;
                if (values == null || values.Length < 3 || (values.Length & 1) == 0 ||
                    !UInt32.TryParse(values[0], out account) || account == 0)
                    return null;
                var games = new List<SteamGame>();
                var ids = new HashSet<uint>();
                for (int i = 1; i < values.Length; i += 2)
                {
                    uint appId;
                    if (AppId.TryRead(values[i], out appId) && ids.Add(appId))
                        games.Add(new SteamGame(appId, values[i + 1]));
                }
                return games.Count == 0 ? null : new SavedSession(account, games);
            }
        }

        internal static void SaveSession(SavedSession session)
        {
            var values = new List<string> { session.Account.ToString(CultureInfo.InvariantCulture) };
            foreach (var game in session.Games)
            {
                values.Add(game.AppId.ToString(CultureInfo.InvariantCulture));
                values.Add(game.Name);
            }
            using (var key = Registry.CurrentUser.CreateSubKey(AppKey))
                key.SetValue("Session", values.ToArray(), RegistryValueKind.MultiString);
        }

        internal static void ForgetSession()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(AppKey, true))
                if (key != null)
                    key.DeleteValue("Session", false);
        }
    }
}
