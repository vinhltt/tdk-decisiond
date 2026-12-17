using System.CommandLine;

namespace Tdkd.Client.Commands;

/// <summary>Options that several commands share, so that they read the same everywhere.</summary>
internal static class ClientOptions
{
    public static Option<string> Profile() => new("--profile")
    {
        Description = "Profile to use instead of the one selected for this directory",
        HelpName = "name",
    };

    public static Option<string> Provider() => new("--provider")
    {
        Description = "Provider or declared endpoint to use instead of the profile's default",
        HelpName = "name",
    };

    public static Option<string> Model() => new("--model")
    {
        Description = "Model id to use instead of the provider's default",
        HelpName = "id",
    };

    public static Option<string> Question() => new("--question")
    {
        Description = "What to judge, as one question or statement",
        HelpName = "text",
        Required = true,
    };

    public static Option<string> StateFile() => new("--state-file")
    {
        Description = "File with the content the question is about",
        HelpName = "path",
    };

    public static Option<string[]> Choices(string description) => new("--option")
    {
        Description = description,
        HelpName = "text",
        Required = true,
    };
}
