using System;
using System.IO;

namespace DroneCam.Core
{
    public static class DroneCamLog
    {
        private static readonly object gate = new object();
        public static string FilePath { get; } = Path.Combine(AppContext.BaseDirectory, "logs", "dronecam.log");
        public static void Info(string message) { Write("INFO", message); }
        public static void Error(string message) { Write("ERROR", message); }
        public static void Error(string message, Exception exception) { Write("ERROR", message + Environment.NewLine + exception); }
        private static void Write(string level, string message)
        {
            lock (gate)
            {
                try
                {
                    var directory = Path.GetDirectoryName(FilePath);
                    if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                    File.AppendAllText(FilePath, string.Format("{0:O} [{1}] {2}{3}", DateTimeOffset.Now, level, message, Environment.NewLine));
                }
                catch { /* A log failure must never affect camera safety. */ }
            }
        }
    }
}
