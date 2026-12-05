using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;

namespace konstitech.DotNetDeck.StyleCop.StageHost;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length < 2)
        {
            return 2;
        }

        using var control = new NamedPipeClientStream(".", args[0], PipeDirection.InOut);
        control.Connect(10000);
        PosixProcessGroup.CreateSession();
        control.WriteByte((byte)'G');
        control.Flush();
        if (control.ReadByte() != 'S')
        {
            return 3;
        }

        try
        {
            using var child = new Process();
            child.StartInfo.FileName = args[1];
            child.StartInfo.UseShellExecute = false;
            for (var index = 2; index < args.Length; index++)
            {
                child.StartInfo.ArgumentList.Add(args[index]);
            }

            child.Start();
            PosixProcessGroup.CloseOutputDescriptors();
            child.WaitForExit();
            control.WriteByte((byte)'E');
            control.Write(BitConverter.GetBytes(child.ExitCode));
            control.Flush();
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            Console.Error.WriteLine($"{exception.GetType().Name}: {exception.Message}");
            PosixProcessGroup.CloseOutputDescriptors();
            control.WriteByte((byte)'F');
            control.Flush();
        }

        while (control.ReadByte() >= 0)
        {
        }

        return 0;
    }
}

