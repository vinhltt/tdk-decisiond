namespace Tdkd.Vault.Payload;

/// <summary>
/// Names in the JSON text inside <c>vault.age</c>. They are part of the file format: someone who opens a vault with the
/// <c>age</c> program and the recovery key reads them as well.
/// </summary>
internal static class PayloadFields
{
    public const string SchemaVersion = "schema_version";
    public const string Generation = "generation";
    public const string RecoveryRecipient = "recovery_recipient";
    public const string Profiles = "profiles";

    public const string Name = "name";
    public const string DefaultBinding = "default_binding";
    public const string Bindings = "bindings";

    public const string Endpoint = "endpoint";
    public const string Key = "key";
    public const string AccountId = "account_id";
    public const string AllowedModels = "allowed_models";
    public const string Budget = "budget";

    public const string Origin = "origin";
    public const string Format = "format";
    public const string AuthHeader = "auth_header";
    public const string AuthScheme = "auth_scheme";
    public const string CaCertificatePem = "ca_certificate_pem";

    public const string Source = "source";
    public const string StoredSource = "local-vault";
    public const string EnvironmentSource = "env";
    public const string HelperSource = "exec";
    public const string Value = "value";
    public const string Hint = "hint";
    public const string Variable = "variable";
    public const string FileName = "file_name";
    public const string Sha256 = "sha256";
    public const string Arguments = "arguments";
    public const string PassedVariables = "passed_variables";

    public const string RequestsPerDay = "requests_per_day";
    public const string InputTokensPerDay = "input_tokens_per_day";
}
