using Microsoft.Data.Sqlite;

namespace Koan.Benchmarks.Harness;

/// <summary>Removes a scenario's temporary workspace (SQLite files, launched apps' data) once it is done.</summary>
internal static class Workspace
{
    private const int Attempts = 5;

    public static void Delete(string directory)
    {
        // Pooled SQLite connections keep their files open; release them before deleting the files.
        SqliteConnection.ClearAllPools();
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            try
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                if (attempt == Attempts)
                {
                    Console.Error.WriteLine($"   could not remove workspace {directory}: {exception.Message}");
                    return;
                }

                // A process killed a moment ago can still hold a handle; give the OS a beat to release it.
                Thread.Sleep(TimeSpan.FromMilliseconds(100 * attempt));
            }
        }
    }
}
