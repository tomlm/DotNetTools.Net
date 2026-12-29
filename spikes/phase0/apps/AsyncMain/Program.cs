class Program
{
    static async Task Main(string[] args)
    {
        Console.WriteLine("before");
        await Task.Delay(50); // a real suspension: needs the event loop to come back
        Console.WriteLine("after");
    }
}
