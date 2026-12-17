using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Tdkd.Vault.Age;

namespace Tdkd.Vault.Tests.Age;

/// <summary>The official test vectors of the age format; see <c>Vectors/README.md</c>.</summary>
public class AgeVectorTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Vectors", "age");

    public static TheoryData<string> Applicable() =>
        new(Directory.GetFiles(Folder).Select(file => Vector.Read(file)).Where(vector => vector.IsApplicable).Select(vector => vector.Name));

    [Theory]
    [MemberData(nameof(Applicable))]
    public void Each_vector_ends_as_published(string name)
    {
        var vector = Vector.Read(Path.Combine(Folder, name));

        Assert.Equal(vector.Expected, Decrypt(vector));
    }

    [Fact]
    public void No_vector_is_left_out_by_accident()
    {
        var vectors = Directory.GetFiles(Folder).Select(Vector.Read).ToList();

        Assert.Equal(147, vectors.Count);
        Assert.Equal(37, vectors.Count(vector => vector.IsArmored));
        Assert.Equal(18, vectors.Count(vector => vector.IsHybrid && !vector.IsArmored));
        Assert.Equal(92, vectors.Count(vector => vector.IsApplicable));
    }

    private static string Decrypt(Vector vector)
    {
        try
        {
            var content = vector.Passphrase is { } passphrase
                ? AgeFile.DecryptWithPassphrase(vector.File, passphrase, maxWorkFactor: 18)
                : AgeFile.Decrypt(vector.File, vector.Identity);
            return $"success {Convert.ToHexStringLower(SHA256.HashData(content))}";
        }
        catch (AgeException exception)
        {
            return exception.Error switch
            {
                AgeError.InvalidHeader => "header failure",
                AgeError.NoMatch => "no match",
                AgeError.HeaderChanged => "HMAC failure",
                AgeError.InvalidPayload => "payload failure",
                _ => exception.Error.ToString(),
            };
        }
    }

    private sealed record Vector(string Name, Dictionary<string, string> Properties, byte[] File)
    {
        public bool IsArmored => Properties.GetValueOrDefault("armored") == "yes";

        public bool IsHybrid =>
            Name.StartsWith("hybrid", StringComparison.Ordinal)
            || Properties.GetValueOrDefault("identity", "").StartsWith("AGE-SECRET-KEY-PQ-", StringComparison.Ordinal);

        public bool IsApplicable => !IsArmored && !IsHybrid;

        /// <summary>The published result; for a success it includes the hash of the content.</summary>
        public string Expected =>
            Properties["expect"] is var result && result == "success" ? $"success {Properties["payload"]}" : result;

        public byte[]? Passphrase =>
            Properties.TryGetValue("passphrase", out var passphrase) ? Encoding.UTF8.GetBytes(passphrase) : null;

        /// <summary>A vector about the header alone names no identity; any will do.</summary>
        public AgeIdentity Identity
        {
            get
            {
                if (!Properties.TryGetValue("identity", out var text))
                {
                    return AgeIdentity.Generate();
                }

                return AgeIdentity.TryParse(Encoding.ASCII.GetBytes(text), out var identity)
                    ? identity
                    : throw new FormatException($"{Name} has an invalid identity");
            }
        }

        public static Vector Read(string path)
        {
            var bytes = System.IO.File.ReadAllBytes(path);
            var end = bytes.AsSpan().IndexOf("\n\n"u8);
            var properties = Encoding.UTF8.GetString(bytes, 0, end)
                .Split('\n')
                .Select(line => line.Split(": ", 2))
                .DistinctBy(pair => pair[0])
                .ToDictionary(pair => pair[0], pair => pair[1]);
            var file = bytes[(end + 2)..];
            return new Vector(
                Path.GetFileName(path),
                properties,
                properties.GetValueOrDefault("compressed") == "zlib" ? Decompress(file) : file);
        }

        private static byte[] Decompress(byte[] file)
        {
            using var content = new MemoryStream();
            using var zlib = new ZLibStream(new MemoryStream(file), CompressionMode.Decompress);
            zlib.CopyTo(content);
            return content.ToArray();
        }
    }
}
