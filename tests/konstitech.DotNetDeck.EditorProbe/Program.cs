using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace konstitech.DotNetDeck.EditorProbe;

internal static class Program
{
    private const string HoldArgument = "--hold";
    private const string ReleaseSuffix = ".release";
    private const string ReadySuffix = ".ready";
    private const string HolderSuffix = ".holder";
    private const string ZeroMode = "zero";
    private const string NonzeroMode = "nonzero";
    private const string BlockMode = "block";
    private const string HandoffMode = "handoff";
    private const int NonzeroExit = 17;
    private const int OutputBytes = 2 * 1024 * 1024;
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(20);
    private static readonly TimeSpan Failsafe = TimeSpan.FromSeconds(20);

    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 2 && args[0] == HoldArgument) return await Hold(args[1]);
        if (args.Length != 1) return NonzeroExit;
        int separator = args[0].LastIndexOf(':');
        if (separator <= 0 || !int.TryParse(args[0].AsSpan(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int line) || line < 1) return NonzeroExit;
        string path = args[0][..separator];
        string mode = (await File.ReadAllTextAsync(path)).Trim();
        await Console.In.ReadToEndAsync();
        await Task.WhenAll(Fill(Console.OpenStandardOutput(), (byte)'O'), Fill(Console.OpenStandardError(), (byte)'E'));
        await Publish(path + ReadySuffix, $"{Environment.ProcessId}\n{args[0]}");
        if (mode == HandoffMode) return await Handoff(path);
        if (mode == BlockMode) await WaitFor(path + ReleaseSuffix);
        return mode is ZeroMode or BlockMode ? 0 : NonzeroExit;
    }

    private static async Task<int> Hold(string path)
    {
        await Task.WhenAll(Fill(Console.OpenStandardOutput(), (byte)'H'), Fill(Console.OpenStandardError(), (byte)'h'));
        await Publish(path + HolderSuffix, Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        await WaitFor(path + ReleaseSuffix);
        return 0;
    }

    private static async Task<int> Handoff(string path)
    {
        ProcessStartInfo start = new(Environment.ProcessPath!) { UseShellExecute = false };
        start.ArgumentList.Add(HoldArgument);
        start.ArgumentList.Add(path);
        using Process? holder = Process.Start(start);
        if (holder is null) return NonzeroExit;
        await WaitFor(path + HolderSuffix);
        return 0;
    }

    private static async Task Fill(Stream output, byte sentinel)
    {
        byte[] buffer = new byte[OutputBytes];
        Array.Fill(buffer, sentinel);
        await output.WriteAsync(buffer);
        await output.FlushAsync();
    }

    private static async Task Publish(string path, string value)
    {
        string temporary = path + ".tmp";
        await File.WriteAllTextAsync(temporary, value, Encoding.UTF8);
        File.Move(temporary, path);
    }

    private static async Task WaitFor(string marker)
    {
        using CancellationTokenSource deadline = new(Failsafe);
        while (!File.Exists(marker)) await Task.Delay(PollInterval, deadline.Token);
    }
}
