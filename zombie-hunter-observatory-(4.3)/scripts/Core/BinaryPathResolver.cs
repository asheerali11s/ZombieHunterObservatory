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

    public static LaunchCommand ResolveLaunchCommand(WorkerMode mode)
    {
        string workerDir = ResolveWorkerDirectory();
        string modeArg = mode.ToCliArg();
        string exePath = Path.Combine(workerDir, "ChildWorker.exe");
        string dllPath = Path.Combine(workerDir, "ChildWorker.dll");

        if (OS.GetName() == "Windows")
        {
            if (File.Exists(exePath))
            {
                return new LaunchCommand(exePath, modeArg, workerDir);
            }

            if (File.Exists(dllPath))
            {
                return new LaunchCommand("dotnet", $"\"{dllPath}\" {modeArg}", workerDir);
            }

            throw new FileNotFoundException(
                $"ChildWorker binary not found in '{workerDir}'. Expected ChildWorker.exe or ChildWorker.dll.");
        }

        // Linux / macOS: execute via dotnet host with ChildWorker.dll
        if (File.Exists(dllPath))
        {
            return new LaunchCommand("dotnet", $"\"{dllPath}\" {modeArg}", workerDir);
        }

        string unixExePath = Path.Combine(workerDir, "ChildWorker");
        if (File.Exists(unixExePath))
        {
            return new LaunchCommand(unixExePath, modeArg, workerDir);
        }

        throw new FileNotFoundException(
            $"ChildWorker.dll not found in '{workerDir}'. Build ChildWorker.csproj first.");
    }
}
