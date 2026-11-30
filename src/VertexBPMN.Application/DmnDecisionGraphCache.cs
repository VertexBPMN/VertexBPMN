namespace VertexBPMN.Application;

/// <summary>Shares read-only parsed DMN graphs. Each evaluation builds its own input and result state.</summary>
public sealed class DmnDecisionGraphCache
{
    private readonly Lock _gate = new();
    private readonly Dictionary<(string? Tenant, string Key), LinkedListNode<Entry>> _entries = [];
    private readonly LinkedList<Entry> _recent = [];
    private readonly int _maxEntries;
    private readonly int _maxCharacters;
    private long _characters;

    public DmnDecisionGraphCache() : this(32, 512 * 1024) { }

    internal DmnDecisionGraphCache(int maxEntries, int maxCharacters)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEntries);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCharacters);
        _maxEntries = maxEntries;
        _maxCharacters = maxCharacters;
    }

    public DmnDecisionGraph GetOrParse(string? tenant, string key, string xml)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(xml);
        var characters = (long)xml.Length + key.Length + (tenant?.Length ?? 0);
        if (characters > _maxCharacters)
        {
            return DmnDecisionGraph.Parse(xml, key);
        }
        var node = FindOrAdd(tenant, key, xml, characters);
        try
        {
            // Concurrent callers for this entry share parsing; unrelated keys parse outside the lock.
            return node.Value.Graph.Value;
        }
        catch
        {
            lock (_gate)
            {
                if (node.List is not null)
                {
                    Remove(node);
                }
            }
            throw;
        }
    }

    private LinkedListNode<Entry> FindOrAdd(string? tenant, string key, string xml, long characters)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue((tenant, key), out var previous))
            {
                if (string.Equals(previous.Value.Xml, xml, StringComparison.Ordinal))
                {
                    _recent.Remove(previous);
                    _recent.AddFirst(previous);
                    return previous;
                }
                Remove(previous);
            }
            while (_entries.Count >= _maxEntries || _characters + characters > _maxCharacters)
            {
                Remove(_recent.Last!);
            }
            var entry = new Entry(tenant, key, xml, characters, new Lazy<DmnDecisionGraph>(() => DmnDecisionGraph.Parse(xml, key)));
            var node = _recent.AddFirst(entry);
            _entries.Add((tenant, key), node);
            _characters += characters;
            return node;
        }
    }

    private void Remove(LinkedListNode<Entry> node)
    {
        _recent.Remove(node);
        _entries.Remove((node.Value.Tenant, node.Value.Key));
        _characters -= node.Value.Characters;
    }

    internal (int Count, long Characters) Size
    {
        get
        {
            lock (_gate)
            {
                return (_entries.Count, _characters);
            }
        }
    }

    private sealed record Entry(string? Tenant, string Key, string Xml, long Characters, Lazy<DmnDecisionGraph> Graph);
}
