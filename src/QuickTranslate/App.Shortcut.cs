using System;
using System.IO;
using Forms = System.Windows.Forms;

namespace QuickTranslate;

public partial class App
{
    private void CreateDesktopShortcut()
    {
        try
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            bool created = CreateShortcut(desktop, Environment.ProcessPath!);
            tray.ShowBalloonTip(3000, "BIN", created ? "已创建 BIN 桌面快捷方式。" :
                "桌面已有同名快捷方式，已保留原文件。", Forms.ToolTipIcon.Info);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            tray.ShowBalloonTip(5000, "BIN", "创建失败。请右键单击程序文件，选择「发送到」→「桌面快捷方式」。",
                Forms.ToolTipIcon.Warning);
        }
    }

    internal static bool CreateShortcut(string desktop, string executable)
    {
        if (!Directory.Exists(desktop)) throw new DirectoryNotFoundException();
        if (!File.Exists(executable)) throw new FileNotFoundException();
        string destination = Path.Combine(desktop, "BIN.lnk");
        if (Path.Exists(destination)) return false;

        // Save under a fresh name first so a concurrent desktop sync cannot be overwritten.
        string temporary = Path.Combine(desktop, $"BIN-{Guid.NewGuid():N}.lnk");
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
            dynamic link = shell.CreateShortcut(temporary);
            link.TargetPath = executable;
            link.WorkingDirectory = Path.GetDirectoryName(executable)!;
            link.Description = "BIN · 英译中划词工具";
            link.IconLocation = executable + ",0";
            link.Save();
            File.Move(temporary, destination);
            return true;
        }
        finally { File.Delete(temporary); }
    }
}
