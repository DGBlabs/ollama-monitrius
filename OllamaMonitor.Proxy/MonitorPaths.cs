
using System;
using System.IO;

public static class MonitorPaths
{
    public static string DataDirectory { get; } =
        Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            "OllamaMonitor",
            "Data");

    public static string DatabasePath { get; } =
        Path.Combine(DataDirectory, "monitor.db");

    public static void EnsureDirectories()
    {
        Directory.CreateDirectory(DataDirectory);
    }
}
