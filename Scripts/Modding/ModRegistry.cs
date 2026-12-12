using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace InModifiedYear.Modding;

public sealed class ModRegistry<T> where T : IdentifiableResource
{
    private readonly Dictionary<string, T> _items = new(StringComparer.Ordinal);

    public IReadOnlyCollection<T> All => _items.Values;
    public int Count => _items.Count;

    public bool Register(T item, out string error)
    {
        if (!item.Validate(out error))
            return false;

        _items[item.Id] = item;
        return true;
    }

    public bool TryGet(string id, [NotNullWhen(true)] out T? item) => _items.TryGetValue(id, out item);
    public T? GetOrDefault(string id) => _items.GetValueOrDefault(id);
    public void Clear() => _items.Clear();
}
