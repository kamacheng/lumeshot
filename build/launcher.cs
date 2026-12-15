using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

[assembly: AssemblyTitle("LumeShot")]
[assembly: AssemblyDescription("LumeShot Launcher")]
[assembly: AssemblyProduct("LumeShot")]
[assembly: AssemblyCompany("LumeShot")]

internal static class Launcher
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetCommandLineW();

    [STAThread]
    private static int Main(string[] args)
    {
        if (ApplyUpdate.IsWorker()) return ApplyUpdate.Run(args);
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        string targetExe = Path.Combine(baseDir, "app", "LumeShot.exe");
        if (!File.Exists(targetExe)) return 1;

        string rawArgs = ApplyUpdate.Finish(baseDir, args) ? string.Empty :
            ExtractRawArgs(Marshal.PtrToStringUni(GetCommandLineW()) ?? string.Empty);
        var psi = new ProcessStartInfo
        {
            FileName = targetExe,
            Arguments = rawArgs,
            WorkingDirectory = Environment.CurrentDirectory,
            UseShellExecute = false
        };

        try
        {
            using (var proc = Process.Start(psi))
            {
                if (proc == null) return 1;

                // Wait synchronously for short-lived CLI/IPC commands so scripts get accurate exit codes & completion timing
                if (ShouldWaitForExit(rawArgs))
                {
                    proc.WaitForExit(10000);
                    return proc.HasExited ? proc.ExitCode : 0;
                }
                return 0;
            }
        }
        catch
        {
            return 1;
        }
    }

    private static bool ShouldWaitForExit(string rawArgs)
    {
        if (string.IsNullOrWhiteSpace(rawArgs)) return false;
        string lower = rawArgs.ToLowerInvariant();
        return lower.Contains("--exit")
            || lower.Contains("--reload")
            || lower.Contains("--help")
            || lower.Contains("-h")
            || lower.Contains("--version");
    }

    private static string ExtractRawArgs(string cmdLine)
    {
        int i = 0;
        int n = cmdLine.Length;
        while (i < n && char.IsWhiteSpace(cmdLine[i])) i++;
        if (i >= n) return string.Empty;

        if (cmdLine[i] == '"')
        {
            i++;
            while (i < n && cmdLine[i] != '"') i++;
            if (i < n) i++;
        }
        else
        {
            while (i < n && !char.IsWhiteSpace(cmdLine[i])) i++;
        }

        while (i < n && char.IsWhiteSpace(cmdLine[i])) i++;
        return i < n ? cmdLine.Substring(i) : string.Empty;
    }
}
