using System;
using System.IO;
using System.Threading;
using UnityEngine;

namespace FusionMP.TestMode
{
    public static class Screenshot
    {
        /// <summary>Main thread: starts the capture. Unity writes the file at the end of the frame.</summary>
        public static void Begin(string path)
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            if (File.Exists(path)) File.Delete(path);
            ScreenCapture.CaptureScreenshot(path);
        }

        /// <summary>Any thread: true once the file exists and is non-empty (within timeoutMs).</summary>
        public static bool WaitForFile(string path, int timeoutMs)
        {
            var end = Environment.TickCount64 + timeoutMs;
            long lastLen = -1;
            while (Environment.TickCount64 < end)
            {
                try
                {
                    var fi = new FileInfo(path);
                    if (fi.Exists && fi.Length > 0)
                    {
                        if (fi.Length == lastLen) return true; // size stable across one poll: write finished
                        lastLen = fi.Length;
                    }
                }
                catch { }
                Thread.Sleep(50);
            }
            return false;
        }
    }
}
