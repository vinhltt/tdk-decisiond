using System.CommandLine;
using Tdkd.Client.Decisions;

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

    public static Option<bool> NoFallback() => new("--no-fallback")
    {
        Description = "Ask only the first model in the list of the profile, and no other one when it gives no answer",
    };

    public static Option<string> RequestFile(string content) => new("--request-file")
    {
        Description = $"File with {content}; standard input is read when this is omitted",
        HelpName = "path",
    };

    public static Option<string> Question() => new("--question")
    {
        Description = "What to judge, as one question or statement",
        HelpName = "text",
        Required = true,
    };

    public static Option<string> StateFile() => new("--state-file")
    {
        Description = "File with the content the question is about; without it the question is judged on its own",
        HelpName = "path",
    };

    public static Option<string[]> Choices(string description) => new("--option")
    {
        Description = description,
        HelpName = "text",
        Required = true,
    };

    /// <summary>Builds the request of a command that takes its question from options.</summary>
    /// <param name="stateFile">
    /// Null when the question already holds everything to judge. Providers refuse a request without content, so the question is
    /// then sent as the content too.
    /// </param>
    public static DecisionRequest RequestFrom(
        DecisionKind kind, string question, string[]? options, string? stateFile, string? model) => new()
        {
            Kind = kind,
            Question = question,
            State = RequestInput.TextState(stateFile is null ? question : RequestInput.ReadFile(stateFile)),
            Options = options?.Select(name => new DecisionOption(name)).ToList(),
            Model = model,
        };
}
