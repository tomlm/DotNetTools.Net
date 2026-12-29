string folder = Directory.CreateTempSubdirectory().FullName;
File.WriteAllText(Path.Combine(folder, "old.txt"), "1");
Directory.CreateDirectory(Path.Combine(folder, "sub"));

using var watcher = new FileSystemWatcher(folder, "*.txt") { IncludeSubdirectories = true };
watcher.Changed += (_, e) => Console.WriteLine($"{e.ChangeType} {e.Name}");
watcher.Created += (_, e) => Console.WriteLine($"{e.ChangeType} {e.Name}");
watcher.Deleted += (_, e) => Console.WriteLine($"{e.ChangeType} {e.Name}");
watcher.Renamed += (_, e) => Console.WriteLine($"{e.ChangeType} {e.OldName} to {e.Name}");
watcher.EnableRaisingEvents = true;

void Step(Action change) { change(); Thread.Sleep(1200); }
Step(() => File.WriteAllText(Path.Combine(folder, "sub", "new.txt"), "hello"));
Step(() => File.WriteAllText(Path.Combine(folder, "ignored.log"), "hello"));
Step(() => File.AppendAllText(Path.Combine(folder, "old.txt"), "2"));
Step(() => File.Move(Path.Combine(folder, "old.txt"), Path.Combine(folder, "moved.txt")));
Step(() => File.Delete(Path.Combine(folder, "moved.txt")));
watcher.EnableRaisingEvents = false;
Step(() => File.WriteAllText(Path.Combine(folder, "unseen.txt"), "hello"));
Console.WriteLine("done");
