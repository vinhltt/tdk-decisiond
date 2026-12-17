using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace WindowsSpike;

/// <summary>Command line of one experiment: <c>name --option value --flag</c>.</summary>
internal sealed class Arguments(string[] args)
{
    public string Command { get; } = args.Length > 0 ? args[0] : "";

    public string? Get(string name)
    {
        var index = Array.IndexOf(args, "--" + name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    public string Require(string name) => Get(name) ?? throw new ArgumentException($"--{name} is missing");

    public bool Has(string name) => args.Contains("--" + name);

    public int Number(string name, int fallback) =>
        Get(name) is { } text ? int.Parse(text, CultureInfo.InvariantCulture) : fallback;

    /// <summary>Everything after a bare <c>--</c>.</summary>
    public string Rest() => string.Join(' ', args.SkipWhile(argument => argument != "--").Skip(1));
}

/// <summary>Writes results to a file, because the standard output of a program of another user is not always there.</summary>
internal sealed class Report(string? path)
{
    private readonly Lock _gate = new();

    public void Add(string name, object? value)
    {
        var line = $"{name} = {value}";
        lock (_gate)
        {
            Console.WriteLine(line);
            if (path is not null)
            {
                using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                stream.Write(Encoding.UTF8.GetBytes(line + Environment.NewLine));
            }
        }
    }

    public void Try(string name, Func<object?> work)
    {
        try
        {
            Add(name, work());
        }
        catch (Exception exception)
        {
            Add(name, $"{exception.GetType().Name}: {exception.Message} (0x{exception.HResult:X8})");
        }
    }
}

/// <summary>A fake key. It opens nothing.</summary>
internal static class Sentinel
{
    private const string Prefix = "sk-sample-";

    public static byte[] Create()
    {
        var value = GC.AllocateArray<byte>(Prefix.Length + 48, pinned: true);
        Encoding.ASCII.GetBytes(Prefix, value);
        Span<byte> random = stackalloc byte[24];
        RandomNumberGenerator.Fill(random);
        for (var index = 0; index < random.Length; index++)
        {
            value[Prefix.Length + (2 * index)] = (byte)"0123456789abcdef"[random[index] >> 4];
            value[Prefix.Length + (2 * index) + 1] = (byte)"0123456789abcdef"[random[index] & 15];
        }

        return value;
    }

    public static string HashOf(ReadOnlySpan<byte> value) => Convert.ToHexStringLower(SHA256.HashData(value))[..16];

    public static bool IsInFile(string path, byte[] sentinel)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var buffer = new byte[4 * 1024 * 1024];
        var kept = 0;
        int count;
        while ((count = stream.Read(buffer, kept, buffer.Length - kept)) > 0)
        {
            var length = kept + count;
            if (buffer.AsSpan(0, length).IndexOf(sentinel) >= 0)
            {
                return true;
            }

            kept = Math.Min(length, sentinel.Length - 1);
            buffer.AsSpan(length - kept, kept).CopyTo(buffer);
        }

        return false;
    }
}

internal static class Wait
{
    public static bool Until(Func<bool> condition, int milliseconds)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > milliseconds)
            {
                return false;
            }

            Thread.Sleep(20);
        }

        return true;
    }

    /// <summary>Reads a file that another process may still be writing.</summary>
    public static byte[]? ReadFile(string path, int milliseconds)
    {
        byte[]? content = null;
        Until(() =>
        {
            try
            {
                return (content = File.ReadAllBytes(path)).Length > 0;
            }
            catch (IOException)
            {
                return false;
            }
        }, milliseconds);
        return content;
    }
}
