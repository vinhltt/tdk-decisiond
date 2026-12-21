using System.CommandLine;
using System.Globalization;
using Tdkd.Client.Profiles;
using Tdkd.Client.Protection;
using Tdkd.Client.Transport;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Client.Commands;

internal static class StatusCommand
{
    public static Command Create(ClientContext context)
    {
        var profile = ClientOptions.Profile();

        var command = new Command("status", "Show the broker state, the protection level, the selected profile and the providers")
        {
            profile,
        };
        command.SetAction((parsed, cancellationToken) => RunAsync(
            context, parsed.InvocationConfiguration.Output, parsed.GetValue(profile), cancellationToken));
        return command;
    }

    /// <summary>
    /// A locked broker and a profile that is not unlocked are normal states to report, so they succeed. Broken settings and a
    /// broker that cannot be used fail after everything else was printed.
    /// </summary>
    private static async Task<int> RunAsync(
        ClientContext context, TextWriter output, string? profileOption, CancellationToken cancellationToken)
    {
        output.WriteLine($"tdkd {ClientVersion.Current}");
        var newer = await context.Updates.FindNewerVersionAsync(ClientVersion.Current, cancellationToken);
        var (broker, brokerFailure) = await FindBrokerAsync(context, cancellationToken);
        if (newer is not null)
        {
            var guidance = new BrokerGuidance(broker?.Address.Level ?? ProtectionLevel.L1, context.User.Os);
            output.WriteLine($"update: version {SafeText.OneLine(newer)} is available; {guidance.Update()}");
        }

        WriteBroker(output, broker, brokerFailure);
        WriteProtection(output, context, broker?.Address.Level);

        ClientSession? session = null;
        ClientException? settingsFailure = null;
        try
        {
            session = new ClientSession(context, profileOption);
            WriteProfiles(output, context.User.Os, session.Selected, broker);
        }
        catch (ClientException exception)
        {
            settingsFailure = exception;
            output.WriteLine("selected profile: unknown, because the settings are invalid");
        }

        using (session)
        {
            output.WriteLine($"built-in providers: {string.Join(", ", ProviderNames.All)}");
            foreach (var endpoint in session?.LocalEndpoints ?? [])
            {
                WriteLocalEndpoint(output, endpoint);
            }
        }

        return (settingsFailure ?? (brokerFailure is BrokerNotRunningException ? null : brokerFailure)) is { } failure
            ? throw failure
            : ExitCodes.Success;
    }

    private static async Task<(ConnectedBroker? Broker, ClientException? Failure)> FindBrokerAsync(
        ClientContext context, CancellationToken cancellationToken)
    {
        using var client = new BrokerClient(context);
        try
        {
            return (await client.GetStatusAsync(cancellationToken), null);
        }
        catch (ClientException exception)
        {
            return (null, exception);
        }
    }

    private static void WriteBroker(TextWriter output, ConnectedBroker? broker, ClientException? failure)
    {
        if (broker is null)
        {
            output.WriteLine($"broker: {(failure as BrokerNotRunningException)?.State ?? "not usable, see the error"}");
            return;
        }

        var expiry = broker.Status.ExpiresAt is { } end
            ? $", locks itself at {end.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC"
            : "";
        output.WriteLine($"broker: unlocked, version {SafeText.OneLine(broker.Status.Version)}{expiry}");
    }

    private static void WriteProtection(TextWriter output, ClientContext context, ProtectionLevel? level)
    {
        var facts = context.Host.Inspect();
        output.WriteLine($"protection: {ProtectionReport.Describe(level)}");
        if (facts.IsWindowsAdministrator is { } isAdministrator)
        {
            output.WriteLine($"  account: {(isAdministrator ? "administrator" : "standard")}");
        }

        foreach (var warning in ProtectionReport.Warnings(level, context.User.Os, facts))
        {
            output.WriteLine($"  warning: {warning}");
        }
    }

    private static void WriteProfiles(TextWriter output, OsFamily os, SelectedProfile? selected, ConnectedBroker? broker)
    {
        if (selected is null)
        {
            output.WriteLine(
                "selected profile: none; pass --profile, or ask the user to run 'tdkd-broker profile bind' for this directory");
        }
        else
        {
            var missing = broker is not null && broker.Status.Profiles.All(profile => profile.Name != selected.Name)
                ? $"; {new BrokerGuidance(broker.Address.Level, os).MissingProfile(selected.Name)}"
                : "";
            output.WriteLine($"selected profile: {selected.Name}, from {selected.Source}{missing}");
        }

        if (broker is null)
        {
            return;
        }

        output.WriteLine(broker.Status.Profiles.Count == 0 ? "unlocked profiles: none" : "unlocked profiles:");
        foreach (var profile in broker.Status.Profiles)
        {
            output.WriteLine($"  {SafeText.OneLine(profile.Name)}");
            foreach (var binding in profile.Bindings)
            {
                output.WriteLine($"    {Describe(binding, isDefault: binding.Name == profile.DefaultBinding)}");
            }
        }
    }

    private static string Describe(BindingStatus binding, bool isDefault)
    {
        var kind = binding.Kind == BindingKind.Endpoint ? $"endpoint, {WireFormats.NameOf(binding.Format)}" : "provider";
        var key = binding.KeySource switch
        {
            KeySourceKind.LocalVault => "local-vault",
            KeySourceKind.Env => "env",
            KeySourceKind.Exec => "exec",
            _ => "none",
        };
        var budget = binding.Budget;
        return $"{SafeText.OneLine(binding.Name)}{(isDefault ? " (default)" : "")}: {kind}, {SafeText.OneLine(binding.Origin)}, "
            + $"key source {key}, used today: {Usage(budget.RequestsUsed, budget.RequestsLimit, "requests")}, "
            + Usage(budget.InputTokensUsed, budget.InputTokensLimit, "input tokens");
    }

    private static string Usage(long used, long? limit, string unit) => string.Create(
        CultureInfo.InvariantCulture, $"{used}{(limit is null ? "" : $" of {limit}")} {unit}");

    private static void WriteLocalEndpoint(TextWriter output, LocalEndpoint endpoint)
    {
        var note = ProviderNames.IsBuiltIn(endpoint.Name) ? "; ignored, because the name belongs to a provider" : "";
        output.WriteLine($"local endpoint: {SafeText.OneLine(endpoint.Name)}, {WireFormats.NameOf(endpoint.Format)}, "
            + $"{SafeText.OneLine(endpoint.Origin)}, no key{note}");
    }
}
