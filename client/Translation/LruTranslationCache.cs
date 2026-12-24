using System.Diagnostics.CodeAnalysis;

namespace DeadlyTrickTranslator.Translation;

internal sealed class LruTranslationCache
{
    private const int Capacity = 2_000;
    private readonly Lock _gate = new();
    private readonly LinkedList<(TranslationKey Key, string Text)> _recency = new();
    private readonly Dictionary<TranslationKey, LinkedListNode<(TranslationKey Key, string Text)>> _entries = new(Capacity);

    public bool TryGet(TranslationKey key, [NotNullWhen(true)] out string? text)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var entry))
            {
                text = null;
                return false;
            }

            _recency.Remove(entry);
            _recency.AddFirst(entry);
            text = entry.Value.Text;
            return true;
        }
    }

    public void Put(TranslationKey key, string text)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var entry))
            {
                entry.Value = (key, text);
                _recency.Remove(entry);
                _recency.AddFirst(entry);
                return;
            }

            if (_entries.Count == Capacity)
            {
                _entries.Remove(_recency.Last!.Value.Key);
                _recency.RemoveLast();
            }
            _entries.Add(key, _recency.AddFirst((key, text)));
        }
    }

    public bool PutIfAbsent(TranslationKey key, string text)
    {
        lock (_gate)
        {
            if (_entries.ContainsKey(key))
                return false;

            if (_entries.Count == Capacity)
            {
                _entries.Remove(_recency.Last!.Value.Key);
                _recency.RemoveLast();
            }
            _entries.Add(key, _recency.AddFirst((key, text)));
            return true;
        }
    }
}
