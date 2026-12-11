using System.IO;
using Godot;

namespace ZombieHunterObservatory.Core;

public static class BinaryPathResolver
{
    public readonly record struct LaunchCommand(string FileName, string Arguments, string WorkingDirectory);

    public static string ResolveWorkerDirectory()
    {
        if (OS.HasFeature("editor"))
        {
            return ProjectSettings.GlobalizePath("res://bin/ChildWorker/");
        }

        string exeDir = OS.GetExecutablePath().GetBaseDir();
        return Path.Combine(exeDir, "ChildWorker");
    }

    public static LaunchCommand ResolveLaunchCommand(WorkerMode mode, string? storageDirectory = null, string? workerArgs = null)
    {
        string workerDir = ResolveWorkerDirectory();
        string modeArg = mode.ToCliArg();
        string extraArg = string.IsNullOrWhiteSpace(storageDirectory) ? string.Empty : $" \"{storageDirectory}\"";
        if (!string.IsNullOrWhiteSpace(workerArgs))
        {
            extraArg += $" \"{workerArgs}\"";
        }
        string exePath = Path.Combine(workerDir, "ChildWorker.exe");
        string dllPath = Path.Combine(workerDir, "ChildWorker.dll");

        if (OS.GetName() == "Windows")
        {
            if (File.Exists(exePath))
            {
                return new LaunchCommand(exePath, $"{modeArg}{extraArg}", workerDir);
            }

            if (File.Exists(dllPath))
            {
                return new LaunchCommand("dotnet", $"\"{dllPath}\" {modeArg}{extraArg}", workerDir);
            }

            throw new FileNotFoundException(
                $"ChildWorker binary not found in '{workerDir}'. Expected ChildWorker.exe or ChildWorker.dll.");
        }

        if (File.Exists(dllPath))
        {
            return new LaunchCommand("dotnet", $"\"{dllPath}\" {modeArg}{extraArg}", workerDir);
        }

        string unixExePath = Path.Combine(workerDir, "ChildWorker");
        if (File.Exists(unixExePath))
        {
            return new LaunchCommand(unixExePath, $"{modeArg}{extraArg}", workerDir);
        }

        throw new FileNotFoundException(
            $"ChildWorker.dll not found in '{workerDir}'. Build ChildWorker.csproj first.");
    }
}
