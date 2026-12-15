using System.Collections;
using System.Collections.Generic;

namespace Pcs7PhTool
{
    /// <summary>Minimal HashSet for .NET 2.0 (System.Core is not available).</summary>
    internal sealed class HashSet<T> : IEnumerable<T>
    {
        private readonly Dictionary<T, bool> _d;
        public HashSet() { _d = new Dictionary<T, bool>(); }
        public HashSet(IEqualityComparer<T> c) { _d = new Dictionary<T, bool>(c); }
        public bool Add(T item) { if (_d.ContainsKey(item)) return false; _d[item] = true; return true; }
        public bool Remove(T item) => _d.Remove(item);
        public bool Contains(T item) => _d.ContainsKey(item);
        public void Clear() => _d.Clear();
        public int Count => _d.Count;
        public IEnumerator<T> GetEnumerator() => _d.Keys.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
