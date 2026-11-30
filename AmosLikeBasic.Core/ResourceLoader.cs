    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;

    public static class ResourceLoader
    {
        // The folder of the program that runs (its .amosproj, or the AMOS file it was imported from).
        // A program from elsewhere, such as an AMOS example, finds its own pictures and music there first.
        public static string? ProjectFolder { get; set; }

        public static string GetPath(string relativePath)
        {
            // 0. If the path is already absolute and the file exists, use it directly (fix for SAM PLAY with full paths)
            if (Path.IsPathRooted(relativePath) && File.Exists(relativePath))
            {
                return relativePath;
            }

            // 1. Strip a leading slash so Path.Combine does not think it is an absolute path
            var cleanPath = relativePath.TrimStart('/', '\\');

            // 2. Find out exactly where the executable is (safer than AppContext.BaseDirectory in some bundles)
            string? exePath = Process.GetCurrentProcess().MainModule?.FileName;
            string baseDir = !string.IsNullOrEmpty(exePath) 
                ? Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory 
                : AppContext.BaseDirectory;

            // 3. List of possible places to look. Your own files come first: a Graphics or Sound folder
            //    moved in Project → Folders, then the working folder (Documents/AmosLikeBasic, where the
            //    examples' files are copied so they can be changed), and last the files inside the app.
            var searchPaths = new List<string>();
            if (!string.IsNullOrEmpty(ProjectFolder)) searchPaths.Add(Path.GetFullPath(Path.Combine(ProjectFolder, cleanPath)));
            if (AmosLikeBasic.Workspace.MovedPath(cleanPath) is { } moved) searchPaths.Add(Path.GetFullPath(moved));
            searchPaths.Add(Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, cleanPath)));
            searchPaths.AddRange(new[]
            {
                // Alt A: Standard macOS bundle resources (../Resources)
                Path.GetFullPath(Path.Combine(baseDir, "..", "Resources", cleanPath)),
            
                // Alt B: Directly next to the executable (standard .NET publish behaviour)
                Path.GetFullPath(Path.Combine(baseDir, cleanPath)),
            
                // Alt C: A Resources folder next to the executable (if the structure was copied as is)
                Path.GetFullPath(Path.Combine(baseDir, "Resources", cleanPath)),
            });

            // 4. Loop and see where the file is
            foreach (var path in searchPaths)
            {
                if (File.Exists(path))
                {
                    // Console.WriteLine($"[ResourceLoader] Found: {path}"); // Uncomment for debugging
                    return path;
                }
            }

            // 5. If nothing was found, throw an error that says clearly where we looked
            var checkedPaths = string.Join("\n - ", searchPaths);
            throw new FileNotFoundException($"Resource not found: '{relativePath}'.\nChecked locations:\n - {checkedPaths}");
        }
    }