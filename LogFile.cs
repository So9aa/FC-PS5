using System;
using System.IO;
using System.Text;
using System.Threading;

namespace Arise_RTM
{
    /// <summary>
    /// Appends everything the tool reports to logs.txt next to the executable. The file is written
    /// line by line so that, if the game or the tool dies, the last line still shows what was being
    /// done. It is safe to call from the operations thread.
    /// </summary>
    public static class LogFile
    {
        private static readonly object sync = new object();
        private static string path;
        private static bool disabled;

        public static string Path
        {
            get
            {
                lock (sync)
                    return path ?? System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs.txt");
            }
        }

        /// <summary>Starts a new session block in logs.txt. Called once when the window is created.</summary>
        public static void Start(string directory)
        {
            lock (sync)
            {
                path = System.IO.Path.Combine(directory, "logs.txt");
                disabled = false;

                StringBuilder header = new StringBuilder();
                header.AppendLine();
                header.AppendLine("================================================================");
                header.AppendLine($"Arise - RTM session {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                header.AppendLine("Build: 2026-11-08 saved-garage-15");
                header.AppendLine($"OS: {Environment.OSVersion}  CLR: {Environment.Version}  64-bit: {Environment.Is64BitProcess}");
                header.AppendLine("================================================================");

                try
                {
                    File.AppendAllText(path, header.ToString());
                }
                catch
                {
                    disabled = true;
                }
            }
        }

        public static void Write(string message)
        {
            if (message == null)
                return;

            lock (sync)
            {
                if (disabled)
                    return;

                if (path == null)
                    path = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs.txt");

                try
                {
                    File.AppendAllText(path, $"[{DateTime.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}");
                }
                catch
                {
                    // Never let logging take the tool down; fall back to the in-window log only.
                    disabled = true;
                }
            }
        }
    }
}
