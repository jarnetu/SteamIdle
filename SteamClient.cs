using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace SteamIdle
{
    internal sealed class SteamContext
    {
        private const string RegistryPath = @"Software\Valve\Steam";
        private const string ActiveProcessPath = RegistryPath + @"\ActiveProcess";

        internal readonly uint Account;
        internal readonly int ProcessId;
        internal readonly string Root;

        private SteamContext(uint account, int processId, string root)
        {
            Account = account;
            ProcessId = processId;
            Root = root;
        }

        internal static SteamContext Read()
        {
            string root = ReadRoot();

            using (var key = Registry.CurrentUser.OpenSubKey(ActiveProcessPath))
            {
                int pid = ReadNumber(key, "pid");
                uint account = unchecked((uint)ReadNumber(key, "ActiveUser"));
                if (pid <= 0 || account == 0)
                    throw new InvalidOperationException("Откройте Steam и войдите в свой аккаунт.");

                var context = new SteamContext(account, pid, Path.GetFullPath(root));
                if (!context.IsCurrent())
                    throw new InvalidOperationException("Откройте Steam и войдите в свой аккаунт.");
                return context;
            }
        }

        internal static string ReadRoot()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RegistryPath))
            {
                var root = key == null ? null : key.GetValue("SteamPath") as string;
                if (String.IsNullOrWhiteSpace(root) || !Path.IsPathRooted(root))
                    throw new InvalidOperationException("Установка Steam не найдена.");
                return Path.GetFullPath(root);
            }
        }

        internal static bool IsClientRunning()
        {
            bool running = false;
            using (var current = Process.GetCurrentProcess())
            {
                foreach (var steam in Process.GetProcessesByName("steam"))
                {
                    using (steam)
                    {
                        try { running |= steam.SessionId == current.SessionId && !steam.HasExited; }
                        catch (InvalidOperationException) { }
                    }
                }
            }
            return running;
        }

        internal bool IsCurrent()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(ActiveProcessPath))
            {
                if (ReadNumber(key, "pid") != ProcessId ||
                    unchecked((uint)ReadNumber(key, "ActiveUser")) != Account)
                    return false;
            }

            try
            {
                using (var process = Process.GetProcessById(ProcessId))
                    return !process.HasExited && process.ProcessName.Equals("steam", StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
        }

        private static int ReadNumber(RegistryKey key, string name)
        {
            object value = key == null ? null : key.GetValue(name);
            return value is int ? (int)value : 0;
        }
    }

    internal sealed class SteamGame
    {
        internal readonly uint AppId;
        internal readonly string Name;

        internal SteamGame(uint appId, string name)
        {
            AppId = appId;
            Name = name;
        }
    }

    internal sealed partial class SteamClient : IDisposable
    {
        // Steam client ABI as used by SAM.API. Slots are specific to the named interfaces.
        private const int CreateSteamPipeSlot = 0;
        private const int ReleaseSteamPipeSlot = 1;
        private const int ConnectToGlobalUserSlot = 2;
        private const int ReleaseUserSlot = 4;
        private const int GetSteamUtilsSlot = 9;
        private const int GetSteamAppsSlot = 15;
        private const int GetAppIdSlot = 9;
        private const int IsSubscribedAppSlot = 6;
        private const int GetAppDataSlot = 0;

        private IntPtr _module;
        private IntPtr _client;
        private int _pipe;
        private int _user;

        private IntPtr _apps;
        private IntPtr _appData;
        private IsSubscribedApp _isSubscribed;
        private GetAppData _getAppData;

        internal SteamClient(SteamContext context)
        {
            string dll = Path.Combine(context.Root, "steamclient64.dll");
            const uint loadLibrarySearchDllLoadDir = 0x00000100;
            const uint loadLibrarySearchSystem32 = 0x00000800;
            _module = LoadLibraryEx(dll, IntPtr.Zero, loadLibrarySearchDllLoadDir | loadLibrarySearchSystem32);
            if (_module == IntPtr.Zero)
                throw new Win32Exception("Не удалось загрузить steamclient64.dll (код Windows: " + Marshal.GetLastWin32Error() + ").");

            try
            {
                IntPtr entry = GetProcAddress(_module, "CreateInterface");
                if (entry == IntPtr.Zero)
                    throw new InvalidOperationException("Версия клиента Steam несовместима с программой.");

                var create = (CreateInterface)Marshal.GetDelegateForFunctionPointer(entry, typeof(CreateInterface));
                _client = RequireInterface(create("SteamClient018", IntPtr.Zero));
                _pipe = Method<CreateSteamPipe>(_client, CreateSteamPipeSlot)(_client);
                if (_pipe != 0)
                    _user = Method<ConnectToGlobalUser>(_client, ConnectToGlobalUserSlot)(_client, _pipe);
                if (_user == 0)
                    throw new InvalidOperationException("Не удалось подключиться к клиенту. Проверьте, что Steam открыт и вы вошли в аккаунт.");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal bool HasAccess(uint appId)
        {
            if (_isSubscribed == null)
            {
                _apps = AppsInterface("STEAMAPPS_INTERFACE_VERSION008");
                _isSubscribed = Method<IsSubscribedApp>(_apps, IsSubscribedAppSlot);
            }
            return _isSubscribed(_apps, appId);
        }

        internal uint CurrentAppId()
        {
            var getUtils = Method<GetSteamUtils>(_client, GetSteamUtilsSlot);
            IntPtr utils = RequireInterface(getUtils(_client, _pipe, "SteamUtils005"));
            return Method<GetAppId>(utils, GetAppIdSlot)(utils);
        }

        internal string AppData(uint appId, string key)
        {
            if (_getAppData == null)
            {
                _appData = AppsInterface("STEAMAPPS_INTERFACE_VERSION001");
                _getAppData = Method<GetAppData>(_appData, GetAppDataSlot);
            }

            var bytes = new byte[1024];
            if (_getAppData(_appData, appId, key, bytes, bytes.Length) <= 0)
                return String.Empty;
            int end = Array.IndexOf(bytes, (byte)0);
            return Encoding.UTF8.GetString(bytes, 0, end < 0 ? bytes.Length : end).Trim();
        }

        private IntPtr AppsInterface(string version)
        {
            return RequireInterface(Method<GetSteamApps>(_client, GetSteamAppsSlot)(_client, _user, _pipe, version));
        }

        private static IntPtr RequireInterface(IntPtr pointer)
        {
            if (pointer == IntPtr.Zero)
                throw new InvalidOperationException("Версия клиента Steam несовместима с программой.");
            return pointer;
        }

        private static T Method<T>(IntPtr instance, int slot) where T : class
        {
            IntPtr table = Marshal.ReadIntPtr(instance);
            IntPtr address = Marshal.ReadIntPtr(table, slot * IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(address, typeof(T));
        }

        public void Dispose()
        {
            if (_module == IntPtr.Zero)
                return;

            if (_user != 0)
                Method<ReleaseUser>(_client, ReleaseUserSlot)(_client, _pipe, _user);
            if (_pipe != 0)
                Method<ReleaseSteamPipe>(_client, ReleaseSteamPipeSlot)(_client, _pipe);
            FreeLibrary(_module);
            _module = IntPtr.Zero;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
        private static extern IntPtr GetProcAddress(IntPtr module, string name);

        [DllImport("kernel32.dll")]
        private static extern bool FreeLibrary(IntPtr module);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr CreateInterface([MarshalAs(UnmanagedType.LPStr)] string version, IntPtr returnCode);

        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        private delegate int CreateSteamPipe(IntPtr self);

        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        [return: MarshalAs(UnmanagedType.I1)]
        private delegate bool ReleaseSteamPipe(IntPtr self, int pipe);

        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        private delegate int ConnectToGlobalUser(IntPtr self, int pipe);

        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        private delegate void ReleaseUser(IntPtr self, int pipe, int user);

        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        private delegate IntPtr GetSteamUtils(IntPtr self, int pipe, [MarshalAs(UnmanagedType.LPStr)] string version);

        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        private delegate uint GetAppId(IntPtr self);

        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        private delegate IntPtr GetSteamApps(IntPtr self, int user, int pipe, [MarshalAs(UnmanagedType.LPStr)] string version);

        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        [return: MarshalAs(UnmanagedType.I1)]
        private delegate bool IsSubscribedApp(IntPtr self, uint appId);

        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        private delegate int GetAppData(IntPtr self, uint appId, [MarshalAs(UnmanagedType.LPStr)] string key,
            [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 4)] byte[] value, int capacity);
    }

    internal static class SteamLibrary
    {
        internal static List<SteamGame> Load()
        {
            var context = SteamContext.Read();
            var ids = ReadAppIds(Path.Combine(context.Root, "appcache", "appinfo.vdf"));
            var games = new List<SteamGame>();
            using (var steam = new SteamClient(context))
            {
                foreach (uint id in ids)
                {
                    if (!steam.HasAccess(id))
                        continue;

                    string type = steam.AppData(id, "type");
                    if (!type.Equals("game", StringComparison.OrdinalIgnoreCase) &&
                        !type.Equals("demo", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string name = steam.AppData(id, "name");
                    if (name.Length > 0)
                        games.Add(new SteamGame(id, name));
                }
            }

            if (!context.IsCurrent())
                throw new InvalidOperationException("Аккаунт Steam изменился. Обновите список игр.");

            games.Sort((left, right) => String.Compare(left.Name, right.Name, StringComparison.CurrentCultureIgnoreCase));
            return games;
        }

        internal static SteamGame CheckAccess(SteamContext context, uint appId)
        {
            using (var steam = new SteamClient(context))
            {
                if (!steam.HasAccess(appId))
                    throw new InvalidOperationException("Steam не подтвердил доступ к игре с App ID " +
                        appId.ToString(CultureInfo.InvariantCulture) + ". Проверьте ID и аккаунт.");

                string type = steam.AppData(appId, "type");
                if (type.Length > 0 && !type.Equals("game", StringComparison.OrdinalIgnoreCase) &&
                    !type.Equals("demo", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Этот App ID относится к дополнению или другому типу приложения. Укажите App ID игры.");
                string name = steam.AppData(appId, "name");
                return new SteamGame(appId, name.Length > 0 ? name : "App ID " + appId.ToString(CultureInfo.InvariantCulture));
            }
        }

        // Read only the record IDs and lengths as documented by xPaw/SteamAppInfo.
        private static HashSet<uint> ReadAppIds(string path)
        {
            var ids = new HashSet<uint>();
            using (var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new BinaryReader(stream))
            {
                uint magic = reader.ReadUInt32();
                reader.ReadUInt32(); // Steam universe
                long end = stream.Length;
                switch (magic)
                {
                    case 0x07564427:
                    case 0x07564428:
                        break;
                    case 0x07564429:
                        end = reader.ReadInt64();
                        break;
                    default:
                        throw new InvalidDataException("Формат кэша библиотеки Steam изменился. Введите App ID вручную.");
                }

                if (end > stream.Length)
                    throw new InvalidDataException("Кэш библиотеки Steam обновляется. Попробуйте ещё раз.");

                while (stream.Position + 4 <= end)
                {
                    uint id = reader.ReadUInt32();
                    if (id == 0)
                        return ids;
                    if (stream.Position + 4 > end)
                        break;

                    uint size = reader.ReadUInt32();
                    if (size < 40 || size > end - stream.Position)
                        break;
                    ids.Add(id);
                    stream.Position += size;
                }
            }
            throw new InvalidDataException("Не удалось прочитать кэш библиотеки. Обновите список или введите App ID вручную.");
        }
    }
}
