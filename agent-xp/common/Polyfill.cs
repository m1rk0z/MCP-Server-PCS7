// Polyfills so modern C# compiles against .NET Framework 2.0 RTM (Windows XP SP2 with no service pack for .NET).
// Only what the XP agent, CFC reader and setup use. No API introduced by .NET 2.0 SP1/SP2 may be called.
using System.Collections;
using System.Collections.Generic;

// NET20: the full set; the CFC reader is also built for net48 (PCS 7 V9/V10 agent), where only Fx, Set and
// IsExternalInit are needed.
namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit { }
#if NET20
    [AttributeUsage(AttributeTargets.Assembly | AttributeTargets.Class | AttributeTargets.Method)]
    internal sealed class ExtensionAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.All)]
    public sealed class TupleElementNamesAttribute : Attribute
    {
        public TupleElementNamesAttribute(string[] transformNames) { TransformNames = transformNames; }
        public System.Collections.Generic.IList<string> TransformNames { get; }
    }
#endif
}

namespace System
{
#if NET20
    public delegate void Action();
    public delegate void Action<T1, T2>(T1 a, T2 b);
    public delegate TResult Func<TResult>();
    public delegate TResult Func<T, TResult>(T a);
    public delegate TResult Func<T1, T2, TResult>(T1 a, T2 b);

    public struct ValueTuple<T1, T2>
    {
        public T1 Item1; public T2 Item2;
        public ValueTuple(T1 item1, T2 item2) { Item1 = item1; Item2 = item2; }
    }

    public struct ValueTuple<T1, T2, T3>
    {
        public T1 Item1; public T2 Item2; public T3 Item3;
        public ValueTuple(T1 item1, T2 item2, T3 item3) { Item1 = item1; Item2 = item2; Item3 = item3; }
    }

    public struct ValueTuple<T1, T2, T3, T4>
    {
        public T1 Item1; public T2 Item2; public T3 Item3; public T4 Item4;
        public ValueTuple(T1 item1, T2 item2, T3 item3, T4 item4) { Item1 = item1; Item2 = item2; Item3 = item3; Item4 = item4; }
    }
#endif

    internal static class Fx
    {
        public static bool Blank(string? s)
        {
            if (s == null) return true;
            for (int i = 0; i < s.Length; i++) if (!char.IsWhiteSpace(s[i])) return false;
            return true;
        }

        public static string Join<T>(string sep, IEnumerable<T> items)
        {
            var sb = new System.Text.StringBuilder();
            bool first = true;
            foreach (var i in items) { if (!first) sb.Append(sep); first = false; sb.Append(i == null ? "" : i.ToString()); }
            return sb.ToString();
        }

        public static string Path(params string[] parts)
        {
            var p = parts[0];
            for (int i = 1; i < parts.Length; i++) p = System.IO.Path.Combine(p, parts[i]);
            return p;
        }
    }
}

#if NET20
namespace System.Linq
{
    internal static class Enumerable
    {
        public static IEnumerable<T> Where<T>(this IEnumerable<T> s, Func<T, bool> f) { foreach (var x in s) if (f(x)) yield return x; }
        public static IEnumerable<R> Select<T, R>(this IEnumerable<T> s, Func<T, R> f) { foreach (var x in s) yield return f(x); }
        public static IEnumerable<R> SelectMany<T, R>(this IEnumerable<T> s, Func<T, IEnumerable<R>> f) { foreach (var x in s) foreach (var y in f(x)) yield return y; }
        public static IEnumerable<R> OfType<R>(this IEnumerable s) { foreach (var x in s) if (x is R r) yield return r; }
        public static List<T> ToList<T>(this IEnumerable<T> s) => new List<T>(s);
        public static T[] ToArray<T>(this IEnumerable<T> s) => new List<T>(s).ToArray();
        public static bool Any<T>(this IEnumerable<T> s) { foreach (var _ in s) return true; return false; }
        public static bool Any<T>(this IEnumerable<T> s, Func<T, bool> f) { foreach (var x in s) if (f(x)) return true; return false; }
        public static T First<T>(this IEnumerable<T> s) { foreach (var x in s) return x; throw new InvalidOperationException("Sequence contains no elements"); }
        public static T? FirstOrDefault<T>(this IEnumerable<T> s) { foreach (var x in s) return x; return default; }
        public static T? FirstOrDefault<T>(this IEnumerable<T> s, Func<T, bool> f) { foreach (var x in s) if (f(x)) return x; return default; }
        public static T Last<T>(this IEnumerable<T> s) { var l = new List<T>(s); if (l.Count == 0) throw new InvalidOperationException("Sequence contains no elements"); return l[l.Count - 1]; }
        public static IEnumerable<T> Skip<T>(this IEnumerable<T> s, int n) { int i = 0; foreach (var x in s) if (i++ >= n) yield return x; }
        public static IEnumerable<T> Take<T>(this IEnumerable<T> s, int n) { if (n <= 0) yield break; int i = 0; foreach (var x in s) { yield return x; if (++i >= n) yield break; } }
        public static bool Contains<T>(this IEnumerable<T> s, T v) => Contains(s, v, null);
        public static bool Contains<T>(this IEnumerable<T> s, T v, IEqualityComparer<T>? c)
        {
            c ??= EqualityComparer<T>.Default;
            foreach (var x in s) if (c.Equals(x, v)) return true;
            return false;
        }
        public static IEnumerable<T> Distinct<T>(this IEnumerable<T> s)
        {
            var seen = new Dictionary<T, bool>();
            foreach (var x in s) { if (x == null || seen.ContainsKey(x)) continue; seen[x] = true; yield return x; }
        }
        public static IEnumerable<T> DistinctBy<T, K>(this IEnumerable<T> s, Func<T, K> key)
        {
            var seen = new Dictionary<K, bool>();
            foreach (var x in s) { var k = key(x); if (k == null || seen.ContainsKey(k)) continue; seen[k] = true; yield return x; }
        }
        public static List<T> OrderBy<T, K>(this IEnumerable<T> s, Func<T, K> key)
        {
            var l = new List<T>(s);
            var cmp = Comparer<K>.Default;
            // stable insertion sort: lists here are short
            for (int i = 1; i < l.Count; i++)
            {
                var item = l[i]; int j = i - 1;
                while (j >= 0 && cmp.Compare(key(l[j]), key(item)) > 0) { l[j + 1] = l[j]; j--; }
                l[j + 1] = item;
            }
            return l;
        }
        public static int Count<T>(this IEnumerable<T> s) { int n = 0; foreach (var _ in s) n++; return n; }
    }
}
#endif

namespace Pcs7Xp
{
    /// <summary>Minimal HashSet for .NET 2.0.</summary>
    internal sealed class Set<T> : IEnumerable<T>
    {
        private readonly Dictionary<T, bool> _d;
        public Set(IEqualityComparer<T> c) { _d = new Dictionary<T, bool>(c); }
        public Set(IEnumerable<T> items, IEqualityComparer<T> c) : this(c) { foreach (var i in items) _d[i] = true; }
        public void Add(T item) => _d[item] = true;
        public bool Contains(T item) => _d.ContainsKey(item);
        public int Count => _d.Count;
        public IEnumerator<T> GetEnumerator() => _d.Keys.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
