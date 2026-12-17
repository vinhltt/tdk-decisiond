namespace Tdkd.TestSupport;

/// <summary>
/// A signed checksum file shared by the C#, shell and PowerShell verifiers. The keys were generated for this fixture and
/// thrown away, so nothing else can be signed with them. See the README next to the files.
/// </summary>
public static class SignatureFixture
{
    public static string Directory { get; } = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Signature");

    public static string ChecksumsFile { get; } = Path.Combine(Directory, "SHA256SUMS");

    /// <summary>Both DER integers carry a leading zero byte.</summary>
    public static string SignatureFile { get; } = Path.Combine(Directory, "SHA256SUMS.sig");

    /// <summary>Valid, but one DER integer is shorter than 32 bytes. Catches a DER to P1363 conversion that forgets to pad.</summary>
    public static string ShortIntegerSignatureFile { get; } = Path.Combine(Directory, "SHA256SUMS.short-integer.sig");

    /// <summary>Well formed, but made with a key other than <see cref="PublicKeyFile"/>.</summary>
    public static string OtherKeySignatureFile { get; } = Path.Combine(Directory, "SHA256SUMS.other-key.sig");

    public static string PublicKeyFile { get; } = Path.Combine(Directory, "public-key.pem");
}
