using System.Xml;
using System.Xml.Linq;
using Tdkd.Broker.Platform.MacOS;
using Tdkd.Contracts.Configuration;

namespace Tdkd.Broker.Tests.Platform.MacOS;

public class LaunchdJobTests
{
    private const string Program = "/opt/tdkd/bin/tdkd-broker";
    private const string Data = "/Library/Application Support/tdkd/data";

    [Fact]
    public void The_service_runs_the_installed_program_under_its_own_account()
    {
        var job = Read(hasVault: true);

        Assert.Equal([Program, "service", "run"], job["ProgramArguments"].Elements().Select(argument => argument.Value));
        Assert.Equal(("_tdkd", "_tdkd"), (job["UserName"].Value, job["GroupName"].Value));
        Assert.Equal("tdkd-broker", job["Label"].Value);
        Assert.Equal("/Library/LaunchDaemons/tdkd-broker.plist", LaunchdJob.FilePath);
    }

    [Fact]
    public void What_it_writes_is_for_itself_alone()
    {
        var job = Read(hasVault: true);

        Assert.Equal(Convert.ToInt32("077", 8), (int)job["Umask"]);
        Assert.Equal(($"{Data}/service.log", $"{Data}/service.log"), (job["StandardOutPath"].Value, job["StandardErrorPath"].Value));
        Assert.Equal("Core0", job["HardResourceLimits"].Value.ReplaceLineEndings("").Replace(" ", ""));
    }

    [Fact]
    public void It_starts_with_the_system_and_again_after_a_failure_once_there_is_a_vault()
    {
        var job = Read(hasVault: true);

        Assert.Equal("true", job["RunAtLoad"].Name.LocalName);
        Assert.Equal(["key", "false"], job["KeepAlive"].Elements().Select(element => element.Name.LocalName));
        Assert.Equal("SuccessfulExit", job["KeepAlive"].Elements().First().Value);
    }

    [Fact]
    public void Without_a_vault_launchd_leaves_it_alone() =>
        Assert.Empty(Read(hasVault: false).Keys.Intersect(["RunAtLoad", "KeepAlive"]));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Everybody_can_tell_whether_it_has_a_vault(bool hasVault) =>
        Assert.Equal(hasVault, LaunchdJob.HasVault(Render(hasVault)));

    [Theory]
    [InlineData("\t\t\"tdkd-broker\" => disabled", true)]
    [InlineData("\t\t\"tdkd-broker\" => true", true)]
    [InlineData("\t\t\"tdkd-broker\" => enabled", false)]
    [InlineData("\t\t\"com.sample.tdkd-broker\" => disabled", false)]
    [InlineData("", false)]
    public void A_job_that_was_switched_off_is_found_in_the_list(string line, bool expected) =>
        Assert.Equal(expected, LaunchdJob.IsSwitchedOff($"\n\tdisabled services = {{\n{line}\n\t}}\n"));

    private static string Render(bool hasVault) => LaunchdJob.Render(Program, ServicePaths.For(OsFamily.MacOS), hasVault);

    /// <summary>The values by their keys, the way a property list pairs them.</summary>
    private static Dictionary<string, XElement> Read(bool hasVault)
    {
        // The document names the place of its definition, which nobody has to ask for here.
        using var reader = XmlReader.Create(
            new StringReader(Render(hasVault)), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
        var entries = XDocument.Load(reader).Root!.Element("dict")!.Elements().ToList();
        Assert.All(entries.Where((_, index) => index % 2 == 0), key => Assert.Equal("key", key.Name.LocalName));
        return entries.Chunk(2).ToDictionary(pair => pair[0].Value, pair => pair[1]);
    }
}
