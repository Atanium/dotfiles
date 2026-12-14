// Nuke.exe - permanently deletes the folders listed in targets.txt (next to the exe).
// Build: C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /out:Nuke.exe Nuke.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;

class Nuke
{
    static int Main(string[] args)
    {
        string exeDir = AppDomain.CurrentDomain.BaseDirectory;
        string listFile = Path.Combine(exeDir, "targets.txt");

        if (!File.Exists(listFile))
        {
            Console.WriteLine("No targets.txt found next to Nuke.exe:\n  " + listFile);
            return 1;
        }

        // Keep the exact order of targets.txt. Each entry is processed before the next:
        //   - a folder            -> permanently deleted (guard rails apply)
        //   - a direct .exe file  -> launched (runs elevated, since Nuke.exe is elevated)
        //   - anything else / gone -> skipped
        // An .exe sitting inside a listed folder is not a direct entry: it just goes with the folder.
        // Prefix an .exe line with "wait:" to block until that program exits before the next entry;
        // without it, the program is launched fire-and-forget and the next entry runs immediately.
        int failed = 0;
        foreach (string raw in File.ReadAllLines(listFile))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;

            // reg: a registry key path -> delete the key and everything under it (guard rails apply).
            if (line.StartsWith("reg:", StringComparison.OrdinalIgnoreCase))
            {
                if (DeleteReg(line.Substring(4).Trim().Trim('"'))) failed++;
                continue;
            }

            bool wait = false, waitPath = false;
            if (line.StartsWith("waitpath:", StringComparison.OrdinalIgnoreCase)) { waitPath = true; line = line.Substring(9).Trim(); }
            else if (line.StartsWith("wait:", StringComparison.OrdinalIgnoreCase)) { wait = true; line = line.Substring(5).Trim(); }

            // A quoted path may be followed by a trailing token:
            //   exe       -> arguments:          "C:\...\prog.exe" arg1 arg2
            //   waitpath  -> timeout in seconds:  waitpath: "C:\...\folder" 120
            string rawPath, cmdArgs = "";
            if (line.StartsWith("\""))
            {
                int end = line.IndexOf('"', 1);
                if (end < 0) { Console.WriteLine("SKIPPED  " + line + "  (unclosed quote)"); continue; }
                rawPath = line.Substring(1, end - 1);
                cmdArgs = line.Substring(end + 1).Trim();
            }
            else rawPath = line;

            string path;
            try { path = Path.GetFullPath(Environment.ExpandEnvironmentVariables(rawPath)).TrimEnd('\\'); }
            catch (Exception e) { Console.WriteLine("SKIPPED  " + rawPath + "  (bad path: " + e.Message + ")"); continue; }

            if (waitPath)
            {
                int secs = 300, parsed;                                   // default 5 min
                if (cmdArgs.Length > 0 && int.TryParse(cmdArgs, out parsed) && parsed > 0) secs = parsed;
                Console.WriteLine("WAITPATH " + path + "  (waiting until gone, up to " + secs + "s)");
                var sw = Stopwatch.StartNew();
                while ((Directory.Exists(path) || File.Exists(path)) && sw.Elapsed.TotalSeconds < secs)
                    System.Threading.Thread.Sleep(1000);
                Console.WriteLine((Directory.Exists(path) || File.Exists(path))
                    ? "TIMEOUT  " + path + "  (still there after " + secs + "s; continuing anyway)"
                    : "GONE     " + path);
                continue;
            }

            if (Directory.Exists(path))
            {
                string why = Unsafe(path);
                if (why != null) { Console.WriteLine("REFUSING " + path + "  (" + why + ")"); continue; }
                try
                {
                    ClearReadOnly(new DirectoryInfo(path));
                    Directory.Delete(path, true);
                    Console.WriteLine("DELETED  " + path);
                }
                catch (Exception e) { failed++; Console.WriteLine("FAILED   " + path + "  (" + e.Message + ")"); }
            }
            else if (File.Exists(path) && Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            {
                string shown = path + (cmdArgs.Length > 0 ? " " + cmdArgs : "");
                try
                {
                    var proc = Process.Start(new ProcessStartInfo(path) {
                        Arguments = cmdArgs,
                        UseShellExecute = true,
                        Verb = "runas",                                // run elevated
                        WorkingDirectory = Path.GetDirectoryName(path),
                    });
                    if (wait && proc != null)
                    {
                        Console.WriteLine("RUNNING  " + shown + "  (waiting for it to exit...)");
                        proc.WaitForExit();
                        Console.WriteLine("DONE     " + shown);
                    }
                    else Console.WriteLine("RAN      " + shown);
                }
                catch (Exception e) { failed++; Console.WriteLine("FAILED   " + shown + "  (" + e.Message + ")"); }
            }
            else
            {
                Console.WriteLine("SKIPPED  " + path + "  (not found)");
            }
        }
        Console.WriteLine(failed == 0 ? "\nDone." : "\nDone with " + failed + " failure(s).");
        return failed == 0 ? 0 : 2;
    }

    // Guard rails so a typo can't wipe the whole machine.
    static string Unsafe(string p)
    {
        if (Path.GetPathRoot(p).TrimEnd('\\').Equals(p, StringComparison.OrdinalIgnoreCase)) return "drive root";
        string[] blocked = {
        };
        foreach (string b in blocked)
        {
            if (string.IsNullOrEmpty(b)) continue;
            string bb = b.TrimEnd('\\');
            if (p.Equals(bb, StringComparison.OrdinalIgnoreCase)) return "protected system/profile folder";
        }
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";
        string me = AppDomain.CurrentDomain.BaseDirectory;
        if (me.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase)) return "contains Nuke.exe itself";
        return null;
    }

    static void ClearReadOnly(DirectoryInfo d)
    {
        foreach (var f in d.GetFiles("*", SearchOption.AllDirectories)) f.Attributes = FileAttributes.Normal;
        foreach (var s in d.GetDirectories("*", SearchOption.AllDirectories)) s.Attributes = FileAttributes.Normal;
    }

    // Deletes a registry key and everything under it. Returns true only if it counts as a failure.
    static bool DeleteReg(string regPath)
    {
        regPath = regPath.Replace('/', '\\').Trim().Trim('\\');
        int slash = regPath.IndexOf('\\');
        string hiveName = (slash < 0 ? regPath : regPath.Substring(0, slash)).TrimEnd(':');
        string sub = slash < 0 ? "" : regPath.Substring(slash + 1).Trim('\\');

        RegistryKey hive;
        string canon;
        switch (hiveName.ToUpperInvariant())
        {
            case "HKLM": case "HKEY_LOCAL_MACHINE": hive = Registry.LocalMachine; canon = "HKEY_LOCAL_MACHINE"; break;
            case "HKCU": case "HKEY_CURRENT_USER": hive = Registry.CurrentUser; canon = "HKEY_CURRENT_USER"; break;
            case "HKCR": case "HKEY_CLASSES_ROOT": hive = Registry.ClassesRoot; canon = "HKEY_CLASSES_ROOT"; break;
            case "HKU": case "HKEY_USERS": hive = Registry.Users; canon = "HKEY_USERS"; break;
            case "HKCC": case "HKEY_CURRENT_CONFIG": hive = Registry.CurrentConfig; canon = "HKEY_CURRENT_CONFIG"; break;
            default: Console.WriteLine("REFUSING reg " + regPath + "  (unknown hive)"); return false;
        }

        string full = canon + (sub.Length > 0 ? "\\" + sub : "");
        string why = UnsafeReg(full, sub);
        if (why != null) { Console.WriteLine("REFUSING reg " + full + "  (" + why + ")"); return false; }

        try
        {
            using (var k = hive.OpenSubKey(sub)) { if (k == null) { Console.WriteLine("SKIPPED  reg " + full + "  (not found)"); return false; } }
            hive.DeleteSubKeyTree(sub);
            Console.WriteLine("DELETED  reg " + full);
            return false;
        }
        catch (Exception e) { Console.WriteLine("FAILED   reg " + full + "  (" + e.Message + ")"); return true; }
    }

    // Keep a bad entry from wiping a system-critical part of the registry.
    static string UnsafeReg(string full, string sub)
    {
        string up = full.ToUpperInvariant();
        // Whole trees that nothing here should ever touch:
        string[] trees = {
            @"HKEY_LOCAL_MACHINE\SYSTEM", @"HKEY_LOCAL_MACHINE\SAM", @"HKEY_LOCAL_MACHINE\SECURITY",
            @"HKEY_LOCAL_MACHINE\HARDWARE", @"HKEY_LOCAL_MACHINE\BCD00000000",
        };
        foreach (string t in trees) if (up == t || up.StartsWith(t + "\\")) return "protected system hive";

        // Container keys whose children may be deleted, but never the container itself:
        string[] containers = {
            @"HKEY_LOCAL_MACHINE\SOFTWARE", @"HKEY_LOCAL_MACHINE\SOFTWARE\MICROSOFT",
            @"HKEY_LOCAL_MACHINE\SOFTWARE\MICROSOFT\WINDOWS", @"HKEY_LOCAL_MACHINE\SOFTWARE\MICROSOFT\WINDOWS NT",
            @"HKEY_LOCAL_MACHINE\SOFTWARE\MICROSOFT\WINDOWS\CURRENTVERSION",
            @"HKEY_LOCAL_MACHINE\SOFTWARE\MICROSOFT\WINDOWS\CURRENTVERSION\UNINSTALL",
            @"HKEY_LOCAL_MACHINE\SOFTWARE\CLASSES",
            @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432NODE", @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432NODE\MICROSOFT",
            @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432NODE\MICROSOFT\WINDOWS\CURRENTVERSION\UNINSTALL",
            @"HKEY_CURRENT_USER\SOFTWARE", @"HKEY_CURRENT_USER\SOFTWARE\MICROSOFT",
            @"HKEY_CURRENT_USER\SOFTWARE\MICROSOFT\WINDOWS", @"HKEY_CURRENT_USER\SOFTWARE\MICROSOFT\WINDOWS\CURRENTVERSION",
            @"HKEY_CURRENT_USER\SOFTWARE\MICROSOFT\WINDOWS\CURRENTVERSION\UNINSTALL",
            @"HKEY_CURRENT_USER\SOFTWARE\CLASSES",
        };
        foreach (string c in containers) if (up == c) return "protected container key";

        int depth = sub.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries).Length;
        if (depth == 0) return "whole hive root";
        if (depth < 2) return "too close to hive root";
        return null;
    }
}
