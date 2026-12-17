using System.Security.Cryptography;
using Tdkd.Broker.KeySources;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Daemon;

/// <summary>Turns the keys of an open vault into the headers a daemon sends.</summary>
internal static class ProfileKeys
{
    /// <summary>
    /// Loads the key of every binding in the table. Either all of them load or none: leaving a profile out would lock it
    /// without a decision of the user.
    /// </summary>
    /// <param name="payload">The vault that <paramref name="routes"/> were frozen from.</param>
    /// <exception cref="KeySourceException">A key cannot be loaded or sent.</exception>
    public static KeyStore Load(VaultPayload payload, RouteTable routes, KeySourceOptions sources)
    {
        var keys = new KeyStore();
        try
        {
            foreach (var profile in routes.Profiles)
            {
                LoadProfile(payload.FindProfile(profile.Name)!, profile, sources, keys);
            }

            return keys;
        }
        catch
        {
            keys.Dispose();
            throw;
        }
    }

    private static void LoadProfile(VaultProfile stored, UnlockedRoutes profile, KeySourceOptions sources, KeyStore keys)
    {
        foreach (var binding in profile.Bindings.Where(binding => binding.KeySource is not null))
        {
            var key = KeySourceFactory.Create(binding.KeySource!.Value, sources).Resolve(stored.FindBinding(binding.Name)!);
            try
            {
                keys.Add(binding.Id, AuthHeaderText.Create(binding.Auth, key));
            }
            catch (FormatException exception)
            {
                throw new KeySourceException(
                    $"The key of {binding.Name} in profile {profile.Name} cannot be sent: {exception.Message}");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }
    }
}
