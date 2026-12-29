using System.Text.Json;
Console.WriteLine("Hello from " + typeof(Console).Assembly.FullName);
Console.WriteLine("args: " + JsonSerializer.Serialize(args));
return 7;
