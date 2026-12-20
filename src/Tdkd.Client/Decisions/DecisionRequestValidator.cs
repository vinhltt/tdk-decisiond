using System.Text.Json;
using Tdkd.Contracts;

namespace Tdkd.Client.Decisions;

/// <summary>
/// Refuses a request that a provider would reject or misread, before it costs a call. The limits are the ones that every
/// provider accepts.
/// </summary>
internal static class DecisionRequestValidator
{
    private const int MinOptions = 2;
    private const int MaxChoices = 255;
    private const int MaxLevels = 10;

    /// <exception cref="ClientException">The request is invalid; the message names the first problem.</exception>
    public static void Validate(DecisionRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Question))
        {
            throw Invalid("the question is empty");
        }

        if (request.Model is { } model && (string.IsNullOrWhiteSpace(model) || model.Any(char.IsControl)))
        {
            throw Invalid("the model must be a model id, or be left out to use the default");
        }

        ValidateState(request.State);
        ValidateOptions(request);
    }

    private static void ValidateState(JsonElement state)
    {
        if (state.ValueKind is not (JsonValueKind.String or JsonValueKind.Object or JsonValueKind.Array))
        {
            throw Invalid("the state must be a JSON string, object or array");
        }

        if (IsEmpty(state))
        {
            throw Invalid("the state is empty, so there is nothing to judge");
        }
    }

    private static bool IsEmpty(JsonElement state)
    {
        try
        {
            ReadAllText(state);
        }
        catch (InvalidOperationException)
        {
            throw Invalid("the state is not valid Unicode text");
        }

        return state.ValueKind switch
        {
            JsonValueKind.String => string.IsNullOrWhiteSpace(state.GetString()),
            JsonValueKind.Object => state.GetPropertyCount() == 0,
            _ => state.GetArrayLength() == 0,
        };
    }

    /// <summary>The parser accepts an escape such as <c>\ud800</c> without its other half; only reading the text finds it.</summary>
    /// <exception cref="InvalidOperationException">A name or a text in the value is not valid Unicode.</exception>
    private static void ReadAllText(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                value.GetString();
                break;

            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray())
                {
                    ReadAllText(item);
                }

                break;

            case JsonValueKind.Object:
                foreach (var property in value.EnumerateObject())
                {
                    _ = property.Name;
                    ReadAllText(property.Value);
                }

                break;
        }
    }

    private static void ValidateOptions(DecisionRequest request)
    {
        var options = request.Options ?? [];
        if (request.Kind == DecisionKind.Noul)
        {
            if (options.Count > 0)
            {
                throw Invalid("a noul takes no options; use a choice to pick one of several");
            }

            return;
        }

        var (what, maximum) = request.Kind == DecisionKind.Choice ? ("a choice", MaxChoices) : ("a score", MaxLevels);
        if (options.Count < MinOptions || options.Count > maximum)
        {
            throw Invalid($"{what} needs {MinOptions} to {maximum} options, but the request has {options.Count}");
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var option in options)
        {
            // The serializer does not reject null items of a list.
            if (option is null || !IsValidName(option.Name))
            {
                throw Invalid("every option needs a name without control characters or surrounding spaces");
            }

            if (!names.Add(option.Name))
            {
                throw Invalid($"the option \"{SafeText.OneLine(option.Name)}\" appears twice");
            }
        }
    }

    private static bool IsValidName(string name) =>
        name.Length > 0 && name.Trim().Length == name.Length && !name.Any(char.IsControl);

    private static ClientException Invalid(string problem) =>
        new(ExitCodes.InvalidUsage, $"the request is invalid: {problem}");
}
