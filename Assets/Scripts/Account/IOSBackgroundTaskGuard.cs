using System;
#if UNITY_IOS && !UNITY_EDITOR
using System.Runtime.InteropServices;
#endif

namespace LightSouls.Account
{
    /// <summary>
    /// Giữ tác vụ nền ngắn trên iOS (beginBackgroundTask) để request PUT /me/save
    /// kịp hoàn tất khi người chơi vuốt ra màn hình chính hoặc khóa máy.
    /// </summary>
    public sealed class IOSBackgroundTaskGuard : IDisposable
    {
#if UNITY_IOS && !UNITY_EDITOR
        [DllImport("__Internal")]
        private static extern ulong _LSBeginBackgroundSaveTask(string taskName);

        [DllImport("__Internal")]
        private static extern void _LSEndBackgroundSaveTask(ulong taskId);

        private ulong taskId;
        private bool disposed;

        private IOSBackgroundTaskGuard(string taskName)
        {
            taskId = _LSBeginBackgroundSaveTask(taskName);
        }

        public static IOSBackgroundTaskGuard Begin(string taskName) => new IOSBackgroundTaskGuard(taskName);

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            _LSEndBackgroundSaveTask(taskId);
            taskId = 0;
        }
#else
        private IOSBackgroundTaskGuard() { }

        public static IOSBackgroundTaskGuard Begin(string taskName) => new IOSBackgroundTaskGuard();

        public void Dispose() { }
#endif
    }
}
