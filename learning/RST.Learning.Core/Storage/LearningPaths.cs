using System;
using System.IO;

namespace RSTGameTranslation.Learning.Core.Storage;

/// <summary>
/// Resolves local storage paths under %AppData%\RSTGameTranslation\learning\
/// so learning data, secrets, offline dictionaries, media crops, and operational
/// logs stay strictly local to the current Windows user profile.
/// </summary>
public sealed class LearningPaths
{
    public string RootDirectory { get; }
    public string DatabasePath { get; }
    public string SecretsPath { get; }
    public string DictionariesDirectory { get; }
    public string MediaDirectory { get; }
    public string LogsDirectory { get; }
    public string OperationalLogPath { get; }

    public LearningPaths(string? customRootDirectory = null)
    {
        RootDirectory = string.IsNullOrWhiteSpace(customRootDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "RSTGameTranslation",
                "learning")
            : customRootDirectory;

        DatabasePath = Path.Combine(RootDirectory, "learning.db");
        SecretsPath = Path.Combine(RootDirectory, "secrets.dat");
        DictionariesDirectory = Path.Combine(RootDirectory, "dicts");
        MediaDirectory = Path.Combine(RootDirectory, "media");
        LogsDirectory = Path.Combine(RootDirectory, "logs");
        OperationalLogPath = Path.Combine(LogsDirectory, "ops.log");
    }

    public void EnsureDirectoriesExist()
    {
        Directory.CreateDirectory(RootDirectory);
        Directory.CreateDirectory(DictionariesDirectory);
        Directory.CreateDirectory(MediaDirectory);
        Directory.CreateDirectory(LogsDirectory);
    }
}
