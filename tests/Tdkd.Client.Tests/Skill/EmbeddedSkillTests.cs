using Tdkd.Client.Skill;
using Tdkd.TestSupport;

namespace Tdkd.Client.Tests.Skill;

public class EmbeddedSkillTests
{
    private static readonly string Source = RepositoryRoot.PathOf("skills", "tdkd");

    [Fact]
    public void The_binary_holds_every_skill_file_byte_for_byte()
    {
        var sourceFiles = Directory.EnumerateFiles(Source, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(Source, file).Replace('\\', '/'))
            .Order(StringComparer.Ordinal);

        Assert.Equal(sourceFiles, EmbeddedSkill.Files);
        Assert.All(EmbeddedSkill.Files, file => Assert.Equal(File.ReadAllBytes(Path.Combine(Source, file)), Read(file)));
    }

    [Fact]
    public void An_unknown_file_is_refused()
    {
        Assert.Throws<ArgumentException>(() => EmbeddedSkill.Open("sample.md"));
    }

    private static byte[] Read(string file)
    {
        using var stream = EmbeddedSkill.Open(file);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}
