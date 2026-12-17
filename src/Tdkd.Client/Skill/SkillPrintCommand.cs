using System.CommandLine;
using System.Text;
using Tdkd.Contracts;

namespace Tdkd.Client.Skill;

internal static class SkillPrintCommand
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static Command Create()
    {
        var command = new Command("print", "Print the skill to standard output");
        command.SetAction(parsed => Run(parsed.InvocationConfiguration.Output));
        return command;
    }

    /// <summary>
    /// The main file comes first and without a heading, so that its front matter opens the output. Every other file follows
    /// under a line that names its path.
    /// </summary>
    private static int Run(TextWriter output)
    {
        var files = EmbeddedSkill.Files.OrderBy(file => file != EmbeddedSkill.MainFile).ThenBy(file => file, StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (file != EmbeddedSkill.MainFile)
            {
                output.WriteLine($"===== {file} =====");
            }

            var text = StrictUtf8.GetString(EmbeddedSkill.ReadAll(file));
            output.Write(text);
            if (!text.EndsWith('\n'))
            {
                output.WriteLine();
            }

            output.WriteLine();
        }

        return ExitCodes.Success;
    }
}
