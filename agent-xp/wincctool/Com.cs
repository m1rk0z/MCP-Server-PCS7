using System;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Pcs7WinccTool
{
    /// <summary>Late-bound COM helpers (IDispatch through reflection; .NET 2.0 has no 'dynamic').</summary>
    internal static class Com
    {
        public static object Create(string progId)
        {
            var t = Type.GetTypeFromProgID(progId, true);
            return Activator.CreateInstance(t);
        }

        public static object Get(object o, string name, params object[] args)
        {
            try { return o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, args); }
            catch (TargetInvocationException ex) { throw Unwrap(ex, "get " + name); }
        }

        public static void Set(object o, string name, object value)
        {
            try { o.GetType().InvokeMember(name, BindingFlags.SetProperty, null, o, new[] { value }); }
            catch (TargetInvocationException ex) { throw Unwrap(ex, "set " + name); }
        }

        public static object Call(object o, string name, params object[] args)
        {
            try { return o.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, o, args); }
            catch (TargetInvocationException ex) { throw Unwrap(ex, name + "()"); }
        }

        public static string Str(object o, string name)
        {
            try
            {
                var v = Get(o, name);
                // Graphics Designer returns IHMIProperty objects for ObjectName, Left, Width...: read their 'value'
                if (v != null && Marshal.IsComObject(v)) { try { v = Get(v, "value"); } catch { } }
                return v == null || Marshal.IsComObject(v) ? null : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture);
            }
            catch { return null; }
        }

        public static void Release(object o)
        {
            if (o != null && Marshal.IsComObject(o)) try { Marshal.ReleaseComObject(o); } catch { }
        }

        private static Exception Unwrap(TargetInvocationException ex, string what)
        {
            var inner = ex.InnerException ?? ex;
            var code = inner is COMException ce ? " (0x" + ce.ErrorCode.ToString("X8") + ")" : "";
            return new InvalidOperationException(what + ": " + inner.Message + code, inner);
        }
    }
}
