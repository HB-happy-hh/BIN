using QuickTranslate;
using System;
using System.IO;

internal static partial class Program
{
    static void CheckDesktopShortcut()
    {
        var directory = Directory.CreateTempSubdirectory("BIN-shortcut-");
        string path = Path.Combine(directory.FullName, "BIN.lnk");
        try
        {
            string executable = Environment.ProcessPath!;
            Check(App.CreateShortcut(directory.FullName, executable), "shortcut was not created");
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
            dynamic link = shell.CreateShortcut(path);
            Check(string.Equals((string)link.TargetPath, executable, StringComparison.OrdinalIgnoreCase),
                "shortcut must point to the current executable");
            Check(string.Equals((string)link.WorkingDirectory, Path.GetDirectoryName(executable),
                StringComparison.OrdinalIgnoreCase), "shortcut working directory");
            File.WriteAllText(path, "existing");
            Check(!App.CreateShortcut(directory.FullName, executable) && File.ReadAllText(path) == "existing",
                "an existing shortcut must not be replaced");
        }
        finally
        {
            File.Delete(path);
            directory.Delete();
        }
    }
}
