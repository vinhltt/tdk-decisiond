using System.Buffers;
using System.Buffers.Text;
using System.Text.Json;
using Tdkd.Contracts.Upstream;
using Tdkd.Vault.Age;

namespace Tdkd.Vault.Payload;

/// <summary>
/// Reads the JSON text inside <c>vault.age</c>. Keys go straight from the decrypted buffer into buffers of their own and
/// never become text objects.
/// </summary>
/// <remarks>
/// An unknown field is an error: the next save would drop it without a word. A change of the format therefore needs a new
/// <see cref="VaultPayload.CurrentSchemaVersion"/>.
/// </remarks>
internal ref struct VaultPayloadReader
{
    private readonly List<byte[]> _secrets = [];
    private Utf8JsonReader _json;

    private VaultPayloadReader(ReadOnlySpan<byte> text) => _json = new Utf8JsonReader(text);

    /// <exception cref="VaultException"><see cref="VaultError.Corrupted"/>.</exception>
    public static VaultPayload Read(ReadOnlySpan<byte> text)
    {
        var reader = new VaultPayloadReader(text);
        try
        {
            return reader.ReadPayload();
        }
        catch (Exception exception) when (
            exception is JsonException or InvalidOperationException or FormatException or VaultException)
        {
            foreach (var secret in reader._secrets)
            {
                SecretBytes.Zero(secret);
            }

            // The message of a JSON error can quote the text around it, so it is not passed on.
            throw exception as VaultException
                ?? new VaultException(VaultError.Corrupted, "The content of the vault is not readable");
        }
    }

    private VaultPayload ReadPayload()
    {
        // The version comes first, so that a vault of a newer program is named as such and not as damaged.
        Expect(JsonTokenType.StartObject);
        if (!NextField(out var first) || first != PayloadFields.SchemaVersion)
        {
            throw Invalid("no schema version");
        }

        if (ReadNumber() != VaultPayload.CurrentSchemaVersion)
        {
            throw new VaultException(
                VaultError.Corrupted, "The vault was written by a newer version of tdkd-broker; update this one to open it");
        }

        var payload = new VaultPayload();
        while (NextField(out var field))
        {
            switch (field)
            {
                case PayloadFields.Generation:
                    payload.Generation = ReadNumber();
                    break;
                case PayloadFields.RecoveryRecipient:
                    payload.RecoveryRecipient = ReadRecipient();
                    break;
                case PayloadFields.Profiles:
                    Expect(JsonTokenType.StartArray);
                    while (NextItem(JsonTokenType.StartObject))
                    {
                        payload.Profiles.Add(ReadProfile());
                    }

                    break;
                default:
                    throw Unknown(field);
            }
        }

        return !_json.Read() && payload.Generation > 0 ? payload : throw Invalid("no valid generation");
    }

    private VaultProfile ReadProfile()
    {
        string? name = null, defaultBinding = null;
        var bindings = new List<VaultBinding>();
        while (NextField(out var field))
        {
            switch (field)
            {
                case PayloadFields.Name:
                    name = ReadText();
                    break;
                case PayloadFields.DefaultBinding:
                    defaultBinding = ReadText();
                    break;
                case PayloadFields.Bindings:
                    Expect(JsonTokenType.StartArray);
                    while (NextItem(JsonTokenType.StartObject))
                    {
                        bindings.Add(ReadBinding());
                    }

                    break;
                default:
                    throw Unknown(field);
            }
        }

        var profile = new VaultProfile { Name = Required(name, PayloadFields.Name), DefaultBinding = defaultBinding };
        profile.Bindings.AddRange(bindings);
        return profile;
    }

    private VaultBinding ReadBinding()
    {
        string? name = null, accountId = null;
        VaultEndpoint? endpoint = null;
        VaultKey? key = null;
        List<string>? models = null;
        var budget = BudgetLimit.None;
        while (NextField(out var field))
        {
            switch (field)
            {
                case PayloadFields.Name:
                    name = ReadText();
                    break;
                case PayloadFields.Endpoint:
                    Expect(JsonTokenType.StartObject);
                    endpoint = ReadEndpoint();
                    break;
                case PayloadFields.Key:
                    Expect(JsonTokenType.StartObject);
                    key = ReadKey();
                    break;
                case PayloadFields.AccountId:
                    accountId = ReadText();
                    break;
                case PayloadFields.AllowedModels:
                    models = ReadList();
                    break;
                case PayloadFields.Budget:
                    Expect(JsonTokenType.StartObject);
                    budget = ReadBudget();
                    break;
                default:
                    throw Unknown(field);
            }
        }

        return new VaultBinding
        {
            Name = Required(name, PayloadFields.Name),
            Endpoint = endpoint,
            Key = key,
            AccountId = accountId,
            AllowedModels = models,
            Budget = budget,
        };
    }

    private VaultEndpoint ReadEndpoint()
    {
        string? origin = null, format = null, header = null, scheme = null, certificate = null;
        while (NextField(out var field))
        {
            switch (field)
            {
                case PayloadFields.Origin:
                    origin = ReadText();
                    break;
                case PayloadFields.Format:
                    format = ReadText();
                    break;
                case PayloadFields.AuthHeader:
                    header = ReadText();
                    break;
                case PayloadFields.AuthScheme:
                    scheme = ReadText();
                    break;
                case PayloadFields.CaCertificatePem:
                    certificate = ReadText();
                    break;
                default:
                    throw Unknown(field);
            }
        }

        return new VaultEndpoint
        {
            Origin = UpstreamOrigin.Parse(Required(origin, PayloadFields.Origin)),
            Format = WireFormats.TryParse(Required(format, PayloadFields.Format), out var wireFormat)
                ? wireFormat
                : throw Invalid("an unknown wire format"),
            Auth = new AuthHeader(Required(header, PayloadFields.AuthHeader), scheme),
            CaCertificatePem = certificate,
        };
    }

    private VaultKey ReadKey()
    {
        string? source = null, hint = null, variable = null, fileName = null, sha256 = null;
        byte[]? value = null;
        List<string>? arguments = null, passedVariables = null;
        while (NextField(out var field))
        {
            switch (field)
            {
                case PayloadFields.Source:
                    source = ReadText();
                    break;
                case PayloadFields.Value:
                    value = ReadSecret();
                    break;
                case PayloadFields.Hint:
                    hint = ReadText();
                    break;
                case PayloadFields.Variable:
                    variable = ReadText();
                    break;
                case PayloadFields.FileName:
                    fileName = ReadText();
                    break;
                case PayloadFields.Sha256:
                    sha256 = ReadText();
                    break;
                case PayloadFields.Arguments:
                    arguments = ReadList();
                    break;
                case PayloadFields.PassedVariables:
                    passedVariables = ReadList();
                    break;
                default:
                    throw Unknown(field);
            }
        }

        return source switch
        {
            PayloadFields.StoredSource =>
                new StoredKey(Required(value, PayloadFields.Value), Required(hint, PayloadFields.Hint)),
            PayloadFields.EnvironmentSource => new EnvironmentKey(Required(variable, PayloadFields.Variable)),
            PayloadFields.HelperSource => new HelperKey
            {
                FileName = Required(fileName, PayloadFields.FileName),
                Sha256 = Required(sha256, PayloadFields.Sha256),
                Arguments = Required(arguments, PayloadFields.Arguments),
                PassedVariables = Required(passedVariables, PayloadFields.PassedVariables),
            },
            _ => throw Invalid("an unknown key source"),
        };
    }

    private BudgetLimit ReadBudget()
    {
        long? requests = null, inputTokens = null;
        while (NextField(out var field))
        {
            switch (field)
            {
                case PayloadFields.RequestsPerDay:
                    requests = ReadNumber();
                    break;
                case PayloadFields.InputTokensPerDay:
                    inputTokens = ReadNumber();
                    break;
                default:
                    throw Unknown(field);
            }
        }

        return new BudgetLimit(requests, inputTokens);
    }

    private byte[] ReadSecret()
    {
        Expect(JsonTokenType.String);
        var buffer = SecretBytes.Allocate(_json.ValueSpan.Length);
        _secrets.Add(buffer);
        var length = _json.CopyString(buffer);
        if (length == buffer.Length)
        {
            return buffer;
        }

        var secret = SecretBytes.Copy(buffer.AsSpan(0, length));
        _secrets.Add(secret);
        SecretBytes.Zero(buffer);
        return secret;
    }

    private byte[] ReadRecipient()
    {
        Expect(JsonTokenType.String);
        var recipient = SecretBytes.Allocate(AgeIdentity.KeyLength);
        _secrets.Add(recipient);
        Span<byte> decoded = stackalloc byte[Base64.GetMaxDecodedFromUtf8Length(Base64.GetMaxEncodedToUtf8Length(recipient.Length))];
        if (Base64.DecodeFromUtf8(Unescaped(), decoded, out _, out var length) != OperationStatus.Done
            || length != recipient.Length)
        {
            throw Invalid("an invalid recovery recipient");
        }

        decoded[..length].CopyTo(recipient);
        decoded.Clear();
        return recipient;
    }

    /// <summary>Base64 contains nothing that the writer escapes.</summary>
    private readonly ReadOnlySpan<byte> Unescaped() =>
        _json.ValueIsEscaped ? throw Invalid("an escaped recovery recipient") : _json.ValueSpan;

    private string ReadText()
    {
        Expect(JsonTokenType.String);
        return _json.GetString()!;
    }

    private long ReadNumber()
    {
        Expect(JsonTokenType.Number);
        return _json.GetInt64();
    }

    private List<string> ReadList()
    {
        var items = new List<string>();
        Expect(JsonTokenType.StartArray);
        while (NextItem(JsonTokenType.String))
        {
            items.Add(_json.GetString()!);
        }

        return items;
    }

    /// <summary>Moves to the next field of the current object. Returns false at the end of the object.</summary>
    private bool NextField(out string name)
    {
        _json.Read();
        name = _json.TokenType == JsonTokenType.PropertyName ? _json.GetString()! : "";
        return IsItem(JsonTokenType.PropertyName, JsonTokenType.EndObject);
    }

    /// <summary>Moves to the next item of the current array. Returns false at the end of the array.</summary>
    private bool NextItem(JsonTokenType type)
    {
        _json.Read();
        return IsItem(type, JsonTokenType.EndArray);
    }

    private readonly bool IsItem(JsonTokenType item, JsonTokenType end) =>
        _json.TokenType == item || (_json.TokenType == end ? false : throw Invalid("an unexpected value"));

    private void Expect(JsonTokenType type)
    {
        _json.Read();
        if (_json.TokenType != type)
        {
            throw Invalid("an unexpected value");
        }
    }

    private static T Required<T>(T? value, string field)
        where T : class => value ?? throw Invalid($"no field '{field}'");

    private static VaultException Unknown(string field) => Invalid($"an unknown field '{field}'");

    private static VaultException Invalid(string problem) =>
        new(VaultError.Corrupted, $"The content of the vault is not readable: it has {problem}");
}
