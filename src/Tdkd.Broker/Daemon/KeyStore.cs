using System.Buffers;

namespace Tdkd.Broker.Daemon;

/// <summary>The authentication headers of the unlocked bindings. Nothing reads a key back out of it.</summary>
internal sealed class KeyStore : IDisposable
{
    private readonly Dictionary<BudgetKey, AuthHeaderText> _headers = [];
    private readonly Lock _gate = new();
    private bool _wiped;

    public bool IsWiped
    {
        get
        {
            lock (_gate)
            {
                return _wiped;
            }
        }
    }

    /// <summary>Takes ownership of <paramref name="header"/>.</summary>
    public void Add(BudgetKey binding, AuthHeaderText header)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_wiped, this);
            _headers.Add(binding, header);
        }
    }

    public bool Holds(BudgetKey binding)
    {
        lock (_gate)
        {
            return _headers.ContainsKey(binding);
        }
    }

    /// <summary>Adds the binding's header to a request. Returns false when the keys were wiped or the binding has none.</summary>
    public bool TryAttach(BudgetKey binding, string headerName, HttpRequestMessage request)
    {
        lock (_gate)
        {
            return _headers.TryGetValue(binding, out var header) && header.TryAddTo(request, headerName);
        }
    }

    /// <summary>
    /// True when <paramref name="body"/> contains the binding's key, as it is or written with the escapes of JSON, and also when
    /// nobody can tell, because the key was wiped in the meantime or the escapes have too many levels.
    /// </summary>
    public bool MayBeIn(BudgetKey binding, ReadOnlySpan<byte> body)
    {
        AuthHeaderText? header;
        lock (_gate)
        {
            if (!_headers.TryGetValue(binding, out header))
            {
                return _wiped;
            }
        }

        // Not under the gate, so that searching a large body does not hold up other requests or the lock command.
        return header.MayBeIn(body) || JsonEscapes.AnyReading(body, ArrayPool<byte>.Shared, header.MayBeIn);
    }

    /// <summary>Overwrites every key with zeros. Requests that are sent afterwards carry no key.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var header in _headers.Values)
            {
                header.Dispose();
            }

            _headers.Clear();
            _wiped = true;
        }
    }
}
