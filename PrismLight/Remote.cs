using System.IO.Pipes;

namespace PrismLight;

/// <summary>Tiny local named-pipe channel so `PrismLight.exe --effect Aurora` controls the running instance
/// (useful for hotkeys, Stream Deck buttons and scripts). Only processes of the same user can connect.</summary>
static class Remote
{
    static string PipeName => "PrismLight." + Environment.UserName;

    public static void Send(string[] args)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            pipe.Connect(2000);
            using var w = new StreamWriter(pipe);
            w.Write(string.Join("\n", args));
        }
        catch { /* running instance not listening */ }
    }

    public static void Listen(Action<string[]> onCommand)
    {
        var t = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);
                    pipe.WaitForConnection();
                    using var r = new StreamReader(pipe);
                    var text = r.ReadToEnd();
                    if (text.Length > 0 && text.Length < 4096) onCommand(text.Split('\n'));
                }
                catch { Thread.Sleep(500); }
            }
        }) { IsBackground = true, Name = "PrismLight remote" };
        t.Start();
    }
}
