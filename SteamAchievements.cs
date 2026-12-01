using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace SteamIdle
{
    internal sealed partial class SteamClient
    {
        private const int GetSteamUserSlot = 5;
        private const int GetSteamUserStatsSlot = 13;
        private const int GetSteamIdSlot = 2;
        private const int SetAchievementSlot = 6;
        private const int ClearAchievementSlot = 7;
        private const int GetAchievementAndUnlockTimeSlot = 8;
        private const int StoreStatsSlot = 9;
        private const int GetNumAchievementsSlot = 13;
        private const int GetAchievementNameSlot = 14;
        private const int RequestUserStatsSlot = 15;
        private const int UserStatsReceived = 1101;
        private const int UserStatsStored = 1102;
        private const int ResultOk = 1;

        private GetCallback _getCallback;
        private FreeCallback _freeCallback;

        internal void DrainCallbacks()
        {
            ReadCallbacks(0, 0);
        }

        internal string UpdateAchievements(SteamContext context, uint appId, bool unlock)
        {
            EnsureSameAccount(context);
            if (CurrentAppId() != appId)
                throw new InvalidOperationException("Steam больше не подтверждает выбранную игру. Перезапустите сессию.");

            var getInterface = Method<GetSteamApps>(_client, GetSteamUserStatsSlot);
            IntPtr stats = RequireInterface(getInterface(_client, _user, _pipe, "STEAMUSERSTATS_INTERFACE_VERSION013"));
            var requestStats = Method<RequestUserStats>(stats, RequestUserStatsSlot);
            var getCount = Method<GetNumAchievements>(stats, GetNumAchievementsSlot);
            var getName = Method<GetAchievementName>(stats, GetAchievementNameSlot);
            var read = Method<GetAchievementAndUnlockTime>(stats, GetAchievementAndUnlockTimeSlot);
            var write = Method<WriteAchievement>(stats, unlock ? SetAchievementSlot : ClearAchievementSlot);
            var store = Method<StoreStats>(stats, StoreStatsSlot);

            IntPtr user = RequireInterface(Method<GetSteamApps>(_client, GetSteamUserSlot)(_client, _user, _pipe, "SteamUser012"));
            ulong steamId;
            Method<GetSteamId>(user, GetSteamIdSlot)(user, out steamId);
            if ((uint)steamId != context.Account)
                throw new InvalidOperationException("Аккаунт Steam изменился. Откройте новую сессию.");

            DrainCallbacks();
            if (requestStats(stats, steamId) == 0)
                throw new InvalidOperationException("Steam не смог запросить достижения этой игры.");
            int received = WaitForCallback(context, appId, UserStatsReceived, 8);
            if (received == 0)
                throw new InvalidOperationException("Steam не ответил на запрос достижений. Проверьте, что клиент в сети.");

            var names = SteamSchema.AchievementNames(context.Root, appId);
            uint count = getCount(stats);
            if (count > 100000)
                throw new InvalidOperationException("Steam вернул некорректное число достижений.");
            for (uint index = 0; index < count; ++index)
            {
                string name = ReadNativeName(getName(stats, index));
                if (name.Length > 0 && !names.ContainsKey(name))
                    names.Add(name, false);
            }
            if (names.Count == 0)
                return received == ResultOk ? "В Steam не найдено достижений для этой игры." :
                    "Steam не предоставил достижения (код " + received + ").";

            EnsureSameAccount(context);
            var staged = new List<string>();
            int confirmed = 0, already = 0, unavailable = 0;
            foreach (var entry in names)
            {
                WithNativeName(entry.Key, name =>
                {
                    bool current;
                    uint unlockTime;
                    if (!read(stats, name, out current, out unlockTime))
                        ++unavailable;
                    else if (current == unlock)
                        ++already;
                    else if (!entry.Value && write(stats, name))
                        staged.Add(entry.Key);
                    else
                        ++unavailable;
                });
            }

            if (staged.Count > 0)
            {
                EnsureSameAccount(context);
                if (!store(stats))
                    throw new InvalidOperationException("Steam отклонил сохранение. Проверьте достижения в клиенте.");
                int stored = WaitForCallback(context, appId, UserStatsStored, 12);
                if (stored == 0)
                    throw new InvalidOperationException("Steam ещё не подтвердил сохранение. Проверьте достижения в клиенте перед повтором.");
                if (stored != ResultOk)
                    throw new InvalidOperationException("Steam вернул ошибку сохранения (код " + stored + "). Проверьте достижения в клиенте.");

                DrainCallbacks();
                if (requestStats(stats, steamId) == 0 || WaitForCallback(context, appId, UserStatsReceived, 8) != ResultOk)
                    throw new InvalidOperationException("Steam принял запись, но повторное чтение не подтвердилось. Проверьте достижения в клиенте.");

                foreach (string id in staged)
                    WithNativeName(id, name =>
                    {
                        bool current;
                        uint unlockTime;
                        if (read(stats, name, out current, out unlockTime) && current == unlock)
                            ++confirmed;
                        else
                            ++unavailable;
                    });
            }

            return String.Format("{0}  ·  Уже в нужном состоянии {1}  ·  Недоступно {2}",
                (unlock ? "Открыто " : "Сброшено ") + confirmed, already, unavailable);
        }

        private static string ReadNativeName(IntPtr pointer)
        {
            if (pointer == IntPtr.Zero)
                return String.Empty;
            var bytes = new List<byte>();
            for (int index = 0; index < 1024; ++index)
            {
                byte value = Marshal.ReadByte(pointer, index);
                if (value == 0)
                    return Encoding.UTF8.GetString(bytes.ToArray());
                bytes.Add(value);
            }
            return String.Empty;
        }

        private static void WithNativeName(string name, Action<IntPtr> action)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(name + '\0');
            IntPtr pointer = Marshal.AllocHGlobal(bytes.Length);
            try
            {
                Marshal.Copy(bytes, 0, pointer, bytes.Length);
                action(pointer);
            }
            finally { Marshal.FreeHGlobal(pointer); }
        }

        private int WaitForCallback(SteamContext context, uint appId, int id, int seconds)
        {
            var elapsed = Stopwatch.StartNew();
            while (elapsed.Elapsed < TimeSpan.FromSeconds(seconds))
            {
                EnsureSameAccount(context);
                int result = ReadCallbacks(id, appId);
                if (result != 0)
                    return result;
                Thread.Sleep(60);
            }
            return 0;
        }

        private int ReadCallbacks(int requestedId, uint appId)
        {
            if (_getCallback == null)
            {
                IntPtr get = GetProcAddress(_module, "Steam_BGetCallback");
                IntPtr free = GetProcAddress(_module, "Steam_FreeLastCallback");
                if (get == IntPtr.Zero || free == IntPtr.Zero)
                    throw new InvalidOperationException("Клиент Steam не поддерживает получение результатов для этой версии утилиты.");
                _getCallback = (GetCallback)Marshal.GetDelegateForFunctionPointer(get, typeof(GetCallback));
                _freeCallback = (FreeCallback)Marshal.GetDelegateForFunctionPointer(free, typeof(FreeCallback));
            }

            CallbackMessage message;
            long call;
            int result = 0;
            for (int i = 0; i < 256 && _getCallback(_pipe, out message, out call); ++i)
            {
                try
                {
                    if (message.Id == requestedId && message.Data != IntPtr.Zero && message.Size >= 12 &&
                        (Marshal.ReadInt64(message.Data) & 0xFFFFFF) == appId)
                        result = Marshal.ReadInt32(message.Data, 8);
                }
                finally { _freeCallback(_pipe); }
            }
            return result;
        }

        private static void EnsureSameAccount(SteamContext context)
        {
            if (!context.IsCurrent())
                throw new InvalidOperationException("Steam закрылся или сменился аккаунт.");
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CallbackMessage
        {
            internal int User;
            internal int Id;
            internal IntPtr Data;
            internal int Size;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        private delegate bool GetCallback(int pipe, out CallbackMessage message, out long call);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void FreeCallback(int pipe);

        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        private delegate void GetSteamId(IntPtr self, out ulong steamId);

        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        private delegate ulong RequestUserStats(IntPtr self, ulong steamId);

        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        private delegate uint GetNumAchievements(IntPtr self);

        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        private delegate IntPtr GetAchievementName(IntPtr self, uint index);

        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        [return: MarshalAs(UnmanagedType.I1)]
        private delegate bool GetAchievementAndUnlockTime(IntPtr self, IntPtr name, [MarshalAs(UnmanagedType.I1)] out bool state,
            out uint unlockTime);

        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        [return: MarshalAs(UnmanagedType.I1)]
        private delegate bool WriteAchievement(IntPtr self, IntPtr name);

        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        [return: MarshalAs(UnmanagedType.I1)]
        private delegate bool StoreStats(IntPtr self);
    }
}
