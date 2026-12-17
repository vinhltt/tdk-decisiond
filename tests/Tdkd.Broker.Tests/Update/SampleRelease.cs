using System.Security.Cryptography;
using System.Text;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Update;
using Tdkd.Contracts;
using Tdkd.Contracts.Release;

namespace Tdkd.Broker.Tests.Update;

/// <summary>Starts real processes from files it just wrote, so it must not run while other tests start processes.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ReplacesPrograms
{
    public const string Name = "Replaces programs";
}

/// <summary>A release key pair that exists only in one test.</summary>
internal sealed class SampleKey : IDisposable
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public string PublicPem => _key.ExportSubjectPublicKeyInfoPem();

    public byte[] Sign(byte[] content) =>
        _key.SignData(content, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

    public void Dispose() => _key.Dispose();
}

/// <summary>The files of one release whose programs are shell scripts that print a version.</summary>
internal sealed class SampleRelease
{
    public static readonly string Platform = ProgramFiles.CurrentPlatform()!;

    public static readonly string ClientAsset = ReleaseAssets.ClientBinary(Platform);
    public static readonly string BrokerAsset = ReleaseAssets.BrokerBinary(Platform);

    private SampleRelease(Dictionary<string, byte[]> files) => Files = files;

    public Dictionary<string, byte[]> Files { get; }

    /// <param name="programVersion">What the programs print.</param>
    public static SampleRelease Create(SampleKey key, string programVersion)
    {
        var release = new SampleRelease(new Dictionary<string, byte[]>
        {
            [ClientAsset] = Program("tdkd", programVersion),
            [BrokerAsset] = Program("tdkd-broker", programVersion),
        });
        release.Sign(key);
        return release;
    }

    public static byte[] Program(string name, string version) => Encoding.ASCII.GetBytes($"#!/bin/sh\n# {name}\necho {version}\n");

    /// <summary>Writes the checksums of the current files and signs them.</summary>
    public void Sign(SampleKey key)
    {
        var lines = Files.Where(file => file.Key.StartsWith("tdkd", StringComparison.Ordinal))
            .Select(file => $"{Convert.ToHexStringLower(SHA256.HashData(file.Value))}  {file.Key}\n");
        Files[ReleaseAssets.Checksums] = Encoding.ASCII.GetBytes(string.Concat(lines));
        Files[ReleaseAssets.Signature] = key.Sign(Files[ReleaseAssets.Checksums]);
    }
}

/// <summary>Releases in memory instead of on GitHub.</summary>
internal sealed class MemorySource : IReleaseSource
{
    public string? Latest { get; set; }

    public Dictionary<string, SampleRelease> Releases { get; } = [];

    public List<string> Asked { get; } = [];

    /// <summary>Called before each file is returned.</summary>
    public Action<string> OnDownload { get; set; } = _ => { };

    public Task<Version> FindLatestAsync(CancellationToken cancellationToken)
    {
        Asked.Add("latest");
        return Task.FromResult(Version.Parse(Latest ?? throw new CommandException("No release", ExitCodes.InternalError)));
    }

    public Task<byte[]> DownloadAsync(Version version, string asset, int maxBytes, CancellationToken cancellationToken)
    {
        Asked.Add($"{version}/{asset}");
        OnDownload(asset);
        cancellationToken.ThrowIfCancellationRequested();
        var content = Releases.GetValueOrDefault(version.ToString())?.Files.GetValueOrDefault(asset)
            ?? throw new CommandException($"There is no release {version}");
        Assert.True(content.Length <= maxBytes, $"{asset} is longer than the limit");
        return Task.FromResult(content);
    }

    public void Dispose()
    {
    }
}
