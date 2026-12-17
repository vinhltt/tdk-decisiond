namespace Tdkd.Broker.Update;

/// <summary>The release public key compiled into this binary. No option or variable can replace it at run time.</summary>
internal static class ReleasePublicKey
{
    private const string ResourceName = "release-signing-key.pub.pem";

    public static string ReadPem()
    {
        using var stream = typeof(ReleasePublicKey).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("The release public key is missing from this build");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
