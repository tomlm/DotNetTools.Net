Console.WriteLine("before");
await Task.Delay(50);
Console.WriteLine("press a key");
Console.WriteLine("got " + Console.ReadKey(true).KeyChar);
await Task.Yield();
return 3;
