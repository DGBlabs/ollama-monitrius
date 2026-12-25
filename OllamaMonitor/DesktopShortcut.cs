using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;

namespace OllamaMonitor;

internal static class DesktopShortcut
{
    private static string PreferencePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OllamaMonitor", "desktop-shortcut-choice.txt");

    internal static void OfferOnce(Window owner)
    {
        try
        {
            if (File.Exists(PreferencePath)) return;
            var choice = MessageBox.Show(owner,
                "Would you like to create a desktop shortcut for quick access to Ollama Monitrius?",
                "Welcome to Ollama Monitrius", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (choice == MessageBoxResult.Yes && !CreateWithFeedback(owner)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(PreferencePath)!);
            File.WriteAllText(PreferencePath, choice == MessageBoxResult.Yes ? "created" : "skipped");
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    internal static bool CreateWithFeedback(Window owner)
    {
        try
        {
            Create();
            MessageBox.Show("Desktop shortcut created or updated.", "Ollama Monitrius", MessageBoxButton.OK, MessageBoxImage.Information);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show("Unable to create desktop shortcut.\n\n" + ex.Message,
                "Ollama Monitrius", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    private static void Create()
    {
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("Executable path is unavailable.");
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrWhiteSpace(desktop) || !Directory.Exists(desktop))
            throw new DirectoryNotFoundException("Desktop folder is unavailable.");
        var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Windows shortcut service is unavailable.");
        object shell = Activator.CreateInstance(shellType)!;
        object? shortcut = null;
        try
        {
            shortcut = ((dynamic)shell).CreateShortcut(Path.Combine(desktop, "Ollama Monitrius.lnk"));
            dynamic link = shortcut;
            link.TargetPath = exe;
            link.WorkingDirectory = Path.GetDirectoryName(exe)!;
            link.IconLocation = exe + ",0";
            link.Description = "Ollama Monitrius";
            link.Save();
        }
        finally
        {
            if (shortcut != null && Marshal.IsComObject(shortcut)) Marshal.FinalReleaseComObject(shortcut);
            if (Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
        }
    }
}

