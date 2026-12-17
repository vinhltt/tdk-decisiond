using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Generators;
using Tdkd.Vault.Age;

namespace Tdkd.Vault.Tests.Age;

public class ScryptTests
{
    /// <summary>All test vectors of RFC 7914, section 12. The last one needs 1 GiB of memory.</summary>
    [Theory]
    [InlineData("", "", 4, 1, 1,
        "77d6576238657b203b19ca42c18a0497f16b4844e3074ae8dfdffa3fede21442"
        + "fcd0069ded0948f8326a753a0fc81f17e8d3e0fb2e0d3628cf35e20c38d18906")]
    [InlineData("password", "NaCl", 10, 8, 16,
        "fdbabe1c9d3472007856e7190d01e9fe7c6ad7cbc8237830e77376634b373162"
        + "2eaf30d92e22a3886ff109279d9830dac727afb94a83ee6d8360cbdfa2cc0640")]
    [InlineData("pleaseletmein", "SodiumChloride", 14, 8, 1,
        "7023bdcb3afd7348461c06cd81fd38ebfda8fbba904f8e3ea9b543f6545da1f2"
        + "d5432955613f0fcf62d49705242a9af9e61e85dc0d651e40dfcf017b45575887")]
    [InlineData("pleaseletmein", "SodiumChloride", 20, 8, 1,
        "2101cb9b6a511aaeaddbbe09cf70f881ec568d574a2ffd4dabe5ee9820adaa47"
        + "8e56fd8f4ba5d09ffa1c6d927c40f4c337304049e8a952fbcbf45c6fa77a41a4")]
    public void Matches_the_published_test_vectors(
        string passphrase, string salt, int costExponent, int blockSize, int parallelism, string expected)
    {
        var key = new byte[64];

        Scrypt.DeriveKey(
            Encoding.ASCII.GetBytes(passphrase), Encoding.ASCII.GetBytes(salt), costExponent, blockSize, parallelism, key);

        Assert.Equal(expected, Convert.ToHexStringLower(key));
    }

    [Theory]
    [InlineData(1, 1, 1, 16)]
    [InlineData(3, 2, 3, 32)]
    [InlineData(6, 8, 1, 32)]
    [InlineData(9, 8, 1, 100)]
    [InlineData(5, 13, 2, 33)]
    public void Agrees_with_an_independent_implementation(int costExponent, int blockSize, int parallelism, int keyLength)
    {
        for (var length = 0; length < 200; length += 13)
        {
            var passphrase = RandomNumberGenerator.GetBytes(length);
            var salt = RandomNumberGenerator.GetBytes(length / 2);
            var key = new byte[keyLength];

            Scrypt.DeriveKey(passphrase, salt, costExponent, blockSize, parallelism, key);

            Assert.Equal(SCrypt.Generate(passphrase, salt, 1 << costExponent, blockSize, parallelism, keyLength), key);
        }
    }
}
