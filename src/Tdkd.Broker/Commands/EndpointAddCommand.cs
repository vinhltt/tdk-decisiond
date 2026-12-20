using System.CommandLine;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Tdkd.Broker.Daemon;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Upstream;
using Tdkd.Vault;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Commands;

internal static class EndpointAddCommand
{
    /// <summary>Far above any bundle of authorities a gateway needs.</summary>
    private const int MaxCertificateBytes = 1024 * 1024;

    public static Command Create(Func<CommandEnvironment> environment)
    {
        var name = new Argument<string>("name")
        {
            Description = "Name agents use for the endpoint; may not equal a built-in provider",
        };
        var profile = new Option<string>("--profile")
        {
            Description = "Profile that gets the endpoint",
            HelpName = "name",
            Required = true,
        };
        var origin = new Option<string>("--origin")
        {
            Description = "Scheme, host and port, for example https://gateway.sample.example",
            HelpName = "url",
            Required = true,
        };
        var format = new Option<string>("--format")
        {
            Description = "Wire format the endpoint speaks",
            Required = true,
        };
        format.AcceptOnlyFromAmong([.. Enum.GetValues<WireFormat>().Select(WireFormats.NameOf)]);
        var authHeader = new Option<string>("--auth-header")
        {
            Description = "Header that carries the key, for example x-api-key",
            HelpName = "header",
            Required = true,
        };
        var caFile = new Option<string>("--ca-file")
        {
            Description = "PEM file with a private CA certificate; its content is copied into the vault",
            HelpName = "pem",
        };

        var command = new DocumentedCommand(
            "add",
            "Declare an endpoint and bind a key to it; the key is typed at a prompt",
            $"""
            Use this for a gateway or a server of your own. The vault ties the key to the origin, so requests with this
            key can go nowhere else. Plain http is accepted only for this machine: with a key for 127.0.0.1 and [::1],
            without one also for localhost. Whatever program answers there gets the key, so you are asked first.

            A name has {EntryName.Rule}.

            Formats and the paths they open:
            {DescribeFormats()}

            With '--auth-header Authorization' the key is sent as 'Bearer <key>'. Any other header carries the key alone.
            With --ca-file the endpoint is trusted only through the certificates in that file.

              tdkd-broker endpoint add sample-gw --profile sample-dev \
                --origin https://gateway.sample.example \
                --format systemone --auth-header x-api-key
            """)
        {
            name,
            profile,
            origin,
            format,
            authHeader,
            caFile,
            new ServiceOption(),
        };
        command.SetAction((parsed, _) =>
        {
            var newName = parsed.GetRequiredValue(name);
            var endpoint = CreateEndpoint(
                newName,
                parsed.GetRequiredValue(origin),
                parsed.GetRequiredValue(format),
                parsed.GetRequiredValue(authHeader),
                parsed.GetValue(caFile));
            return OpenVault.RunAsync(
                parsed, environment(), vault => Add(vault, parsed.GetRequiredValue(profile), newName, endpoint));
        });
        return command;
    }

    private static string DescribeFormats()
    {
        var formats = Enum.GetValues<WireFormat>();
        var width = formats.Max(format => WireFormats.NameOf(format).Length);
        return string.Join('\n', formats.Select(format =>
            $"  {WireFormats.NameOf(format).PadRight(width)}  "
            + string.Join(", ", WireFormats.EndpointRoutes(format).Select(route => $"{route.Method} {route.Path}"))));
    }

    /// <summary>Checks everything that can be checked before the user types a passphrase.</summary>
    private static VaultEndpoint CreateEndpoint(string name, string originText, string formatName, string header, string? caFile)
    {
        if (!EntryName.IsValid(name))
        {
            throw new CommandException($"That is not a valid endpoint name. A name has {EntryName.Rule}.");
        }

        if (ProviderNames.IsBuiltIn(name))
        {
            throw new CommandException(
                $"{BindingNames.Canonical(name)} is a built-in provider, so an endpoint cannot have that name. Choose another "
                + "one, or use 'tdkd-broker key add' for the provider itself.");
        }

        if (!UpstreamOrigin.TryParse(originText, out var origin, out var problem))
        {
            throw new CommandException($"{problem}.");
        }

        if (caFile is not null && origin.Uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new CommandException("--ca-file is only for an https origin.");
        }

        if (!WireFormats.TryParse(formatName, out var format))
        {
            throw new InvalidOperationException("The command line parser accepted an unknown format");
        }

        var endpoint = new VaultEndpoint
        {
            Origin = origin,
            Format = format,
            Auth = AuthHeader.FromName(header),
            CaCertificatePem = caFile is null ? null : ReadCertificates(caFile),
        };
        RefuseWhatUnlockWouldRefuse(name, endpoint);
        return endpoint;
    }

    /// <summary>
    /// Runs the check that unlock makes. Name, origin and format are known to be good at this point, so what is left is
    /// the header.
    /// </summary>
    private static void RefuseWhatUnlockWouldRefuse(string name, VaultEndpoint endpoint)
    {
        using var payload = new VaultPayload();
        var profile = new VaultProfile { Name = name };
        profile.Bindings.Add(new VaultBinding { Name = name, Endpoint = endpoint });
        payload.Profiles.Add(profile);
        try
        {
            RouteTable.Freeze(payload, [profile.Name]);
        }
        catch (VaultException)
        {
            throw new CommandException(
                "--auth-header must be a plain header name, such as Authorization or x-api-key. Headers that control the "
                + "request itself, such as Host, are refused.");
        }
    }

    /// <summary>Returns only the certificates of the file. A private key or a comment in it never reaches the vault.</summary>
    private static string ReadCertificates(string path)
    {
        // An empty path would otherwise be an error of the runtime and not of the user.
        if (!File.Exists(path))
        {
            throw new CommandException("There is no file at the path given with --ca-file.");
        }

        if (new FileInfo(path).Length > MaxCertificateBytes)
        {
            throw new CommandException("The file given with --ca-file is too large to be a certificate.");
        }

        var certificates = new X509Certificate2Collection();
        try
        {
            certificates.ImportFromPem(File.ReadAllText(path));
            if (certificates.Count > 0)
            {
                return certificates.ExportCertificatePems();
            }
        }
        catch (CryptographicException)
        {
            // Reported below, like a file without any certificate.
        }
        finally
        {
            foreach (var certificate in certificates)
            {
                certificate.Dispose();
            }
        }

        throw new CommandException("The file given with --ca-file holds no valid certificate in PEM form.");
    }

    private static void Add(OpenVault vault, string profileName, string name, VaultEndpoint endpoint)
    {
        var profile = vault.RequireProfile(profileName);
        if (profile.FindBinding(name) is not null)
        {
            throw new CommandException(
                $"Profile {profile.Name} already has an endpoint {name}. To change its key, use '{vault.Command("key add")}'. To "
                + $"change its address, remove it first with '{vault.Command("endpoint rm")}'.");
        }

        var binding = new VaultBinding { Name = name, Endpoint = endpoint };
        var typed = vault.Terminal.ReadKey(
            $"Key for {name}, sent only to {endpoint.Origin} (not shown while you type; Enter for none): ", optional: true);
        try
        {
            if (typed is not null)
            {
                vault.Terminal.RequireConsentToSendKey(endpoint.Origin);
                binding.Key = StoredKeys.Create(typed);
            }
        }
        finally
        {
            SecretBytes.Zero(typed);
        }

        var aboutDefault = vault.AddBinding(profile, binding);
        vault.Save();
        vault.Output.WriteLine(binding.Key is { } key
            ? $"Added endpoint {name} to profile {profile.Name} with the key {KeyText.Describe(key)}"
            : $"Added endpoint {name} to profile {profile.Name} without a key.");
        if (aboutDefault is not null)
        {
            vault.Output.WriteLine(aboutDefault);
        }

        vault.NextStep = vault.IsOfService ? null : OpenVault.UnlockNext;
    }
}
