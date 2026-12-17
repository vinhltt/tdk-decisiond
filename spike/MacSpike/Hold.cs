namespace MacSpike;

/// <summary>Keeps a secret in memory until it is killed, as the target of the probes.</summary>
internal static class Hold
{
    public static int Run(IReadOnlyDictionary<string, string> options)
    {
        var secrets = new List<byte[]>();
        if (options.TryGetValue("--secret-file", out var file))
        {
            secrets.Add(Early.Pin(File.ReadAllBytes(file)));
        }

        if (Early.Key() is { } key)
        {
            secrets.Add(key);
        }

        secrets.ForEach(Early.KeepHeapCopy);
        Console.WriteLine($"holding {secrets.Count} secret(s), {Early.Describe()}");
        if (options.TryGetValue("--ready-file", out var ready))
        {
            File.WriteAllText(ready + ".tmp", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            File.Move(ready + ".tmp", ready, overwrite: true);
        }

        Early.Ready();
        Thread.Sleep(TimeSpan.FromMinutes(5));
        secrets.ForEach(secret => Array.Clear(secret));
        return 0;
    }
}
