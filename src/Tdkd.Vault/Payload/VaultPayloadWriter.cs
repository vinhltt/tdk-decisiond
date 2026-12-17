using System.Text.Json;
using Tdkd.Contracts.Upstream;
using Tdkd.Vault.Age;

namespace Tdkd.Vault.Payload;

/// <summary>Turns a payload into the JSON text that <c>vault.age</c> encrypts.</summary>
internal static class VaultPayloadWriter
{
    /// <summary>Writes the payload with the given generation into <paramref name="output"/>, which the caller disposes.</summary>
    /// <exception cref="ArgumentException">A key or the recovery recipient could not be read back.</exception>
    public static void Write(VaultPayload payload, long generation, SecretBufferWriter output)
    {
        using var json = new Utf8JsonWriter(output, new JsonWriterOptions { Indented = true });
        json.WriteStartObject();
        json.WriteNumber(PayloadFields.SchemaVersion, VaultPayload.CurrentSchemaVersion);
        json.WriteNumber(PayloadFields.Generation, generation);
        if (payload.RecoveryRecipient is { } recipient)
        {
            if (recipient.Length != AgeIdentity.KeyLength)
            {
                throw new ArgumentException("The recovery recipient has a wrong length", nameof(payload));
            }

            json.WriteBase64String(PayloadFields.RecoveryRecipient, recipient);
        }

        json.WriteStartArray(PayloadFields.Profiles);
        foreach (var profile in payload.Profiles)
        {
            WriteProfile(json, profile);
        }

        json.WriteEndArray();
        json.WriteEndObject();
    }

    private static void WriteProfile(Utf8JsonWriter json, VaultProfile profile)
    {
        json.WriteStartObject();
        json.WriteString(PayloadFields.Name, profile.Name);
        WriteOptional(json, PayloadFields.DefaultBinding, profile.DefaultBinding);
        json.WriteStartArray(PayloadFields.Bindings);
        foreach (var binding in profile.Bindings)
        {
            WriteBinding(json, binding);
        }

        json.WriteEndArray();
        json.WriteEndObject();
    }

    private static void WriteBinding(Utf8JsonWriter json, VaultBinding binding)
    {
        json.WriteStartObject();
        json.WriteString(PayloadFields.Name, binding.Name);
        if (binding.Endpoint is { } endpoint)
        {
            WriteEndpoint(json, endpoint);
        }

        if (binding.Key is { } key)
        {
            WriteKey(json, key);
        }

        WriteOptional(json, PayloadFields.AccountId, binding.AccountId);
        if (binding.AllowedModels is { } models)
        {
            WriteList(json, PayloadFields.AllowedModels, models);
        }

        if (binding.Budget != BudgetLimit.None)
        {
            json.WriteStartObject(PayloadFields.Budget);
            WriteOptional(json, PayloadFields.RequestsPerDay, binding.Budget.RequestsPerDay);
            WriteOptional(json, PayloadFields.InputTokensPerDay, binding.Budget.InputTokensPerDay);
            json.WriteEndObject();
        }

        json.WriteEndObject();
    }

    private static void WriteEndpoint(Utf8JsonWriter json, VaultEndpoint endpoint)
    {
        json.WriteStartObject(PayloadFields.Endpoint);
        json.WriteString(PayloadFields.Origin, endpoint.Origin.ToString());
        json.WriteString(PayloadFields.Format, WireFormats.NameOf(endpoint.Format));
        json.WriteString(PayloadFields.AuthHeader, endpoint.Auth.Name);
        WriteOptional(json, PayloadFields.AuthScheme, endpoint.Auth.Scheme);
        WriteOptional(json, PayloadFields.CaCertificatePem, endpoint.CaCertificatePem);
        json.WriteEndObject();
    }

    private static void WriteKey(Utf8JsonWriter json, VaultKey key)
    {
        json.WriteStartObject(PayloadFields.Key);
        switch (key)
        {
            case StoredKey stored:
                json.WriteString(PayloadFields.Source, PayloadFields.StoredSource);
                json.WritePropertyName(PayloadFields.Value);
                WriteSecret(json, stored.Value.Span);
                json.WriteString(PayloadFields.Hint, stored.Hint);
                break;
            case EnvironmentKey environment:
                json.WriteString(PayloadFields.Source, PayloadFields.EnvironmentSource);
                json.WriteString(PayloadFields.Variable, environment.Variable);
                break;
            case HelperKey helper:
                json.WriteString(PayloadFields.Source, PayloadFields.HelperSource);
                json.WriteString(PayloadFields.FileName, helper.FileName);
                json.WriteString(PayloadFields.Sha256, helper.Sha256);
                WriteList(json, PayloadFields.Arguments, helper.Arguments);
                WriteList(json, PayloadFields.PassedVariables, helper.PassedVariables);
                break;
            default:
                throw new ArgumentException($"Unknown kind of key: {key.GetType().Name}", nameof(key));
        }

        json.WriteEndObject();
    }

    /// <summary>
    /// Quotes a key by hand, because the JSON library escapes text in a shared buffer that it does not wipe.
    /// </summary>
    private static void WriteSecret(Utf8JsonWriter json, ReadOnlySpan<byte> secret)
    {
        StoredKeys.RequirePrintable(secret);
        var quoted = SecretBytes.Allocate(2 * secret.Length + 2);
        try
        {
            var length = 0;
            quoted[length++] = (byte)'"';
            foreach (var character in secret)
            {
                if (character is (byte)'"' or (byte)'\\')
                {
                    quoted[length++] = (byte)'\\';
                }

                quoted[length++] = character;
            }

            quoted[length++] = (byte)'"';
            json.WriteRawValue(quoted.AsSpan(0, length), skipInputValidation: true);
        }
        finally
        {
            SecretBytes.Zero(quoted);
        }
    }

    private static void WriteOptional(Utf8JsonWriter json, string name, string? value)
    {
        if (value is not null)
        {
            json.WriteString(name, value);
        }
    }

    private static void WriteOptional(Utf8JsonWriter json, string name, long? value)
    {
        if (value is { } number)
        {
            json.WriteNumber(name, number);
        }
    }

    private static void WriteList(Utf8JsonWriter json, string name, IEnumerable<string> items)
    {
        json.WriteStartArray(name);
        foreach (var item in items)
        {
            json.WriteStringValue(item);
        }

        json.WriteEndArray();
    }
}
