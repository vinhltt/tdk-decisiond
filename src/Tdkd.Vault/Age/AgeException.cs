namespace Tdkd.Vault.Age;

internal enum AgeError
{
    /// <summary>The header is malformed, or it uses something the format or this implementation forbids.</summary>
    InvalidHeader,

    /// <summary>No entry of the header opens with the given secret.</summary>
    NoMatch,

    /// <summary>An entry opened, but the header was changed after it was written.</summary>
    HeaderChanged,

    /// <summary>The content is damaged, cut off or extended.</summary>
    InvalidPayload,
}

/// <summary>An age file cannot be read. Every message is a fixed text, so none quotes the file or a secret.</summary>
internal sealed class AgeException(AgeError error, string message) : Exception(message)
{
    public AgeError Error { get; } = error;
}
