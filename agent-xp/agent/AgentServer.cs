// Minimal HTTP/1.1 server on a plain socket (TcpListener). Replaces HttpListener, whose Response.Close()
// left a thread blocked after every GET on Windows XP SP2 / .NET 2.0 RTM. One connection = one request
// ("Connection: close"), handled on its own background thread; exceptions never escape the thread.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Pcs7Core;
using Pcs7Core.Com;
using Pcs7Core.Operations;

namespace Pcs7Agent
{
    public sealed class AgentServer : IDisposable
    {
        private const long MaxBodyBytes = 32L * 1024 * 1024;
        private const int MaxHeaderBytes = 32 * 1024;
        private const int SocketTimeoutMs = 60 * 1000;

        private readonly AgentConfig _config;
        private readonly Pcs7Operations _ops;
        private readonly byte[] _token;
        private TcpListener? _listener;
        private volatile bool _running;

        public AgentServer(AgentConfig config)
        {
            _config = config;
            _token = Encoding.UTF8.GetBytes(config.Token);
            _ops = new Pcs7Operations(config.ToCoreOptions());
        }

        public string Prefix { get; private set; } = "";

        public void Start()
        {
            var local = _config.ListenHost is "localhost" or "127.0.0.1" ? IPAddress.Loopback : IPAddress.Any;
            _listener = new TcpListener(local, _config.Port);
            try { _listener.Start(); }
            catch (SocketException ex)
            {
                throw new InvalidOperationException($"Port {_config.Port} cannot be opened ({ex.Message}): is it already in use?", ex);
            }
            Prefix = $"http://{local}:{_config.Port}/";
            _running = true;
            new Thread(AcceptLoop) { IsBackground = true, Name = "http-accept" }.Start();
            AgentLog.Write($"listening on {Prefix} (socket server) - access mode {_config.AccessMode}, work folder {_config.WorkDir}");
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                TcpClient client;
                try { client = _listener!.AcceptTcpClient(); }
                catch (Exception ex)
                {
                    if (!_running) return;
                    AgentLog.Write("accept error: " + ex.Message);
                    Thread.Sleep(200);
                    continue;
                }
                var t = new Thread(() =>
                {
                    try { Serve(client); }
                    catch (Exception ex) { AgentLog.Write("connection handler crashed: " + ex); }
                    finally { try { client.Close(); } catch { } }
                }) { IsBackground = true, Name = "http-conn" };
                t.Start();
            }
        }

        // ------------------------------------------------------------------ request / response

        private sealed class Request
        {
            public string Method = "", Path = "", Query = "";
            public readonly Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public long ContentLength;
            public Stream Body = Stream.Null;
        }

        private void Serve(TcpClient client)
        {
            client.ReceiveTimeout = SocketTimeoutMs;
            client.SendTimeout = SocketTimeoutMs;
            var stream = client.GetStream();
            var sw = Stopwatch.StartNew();
            var remote = ((IPEndPoint)client.Client.RemoteEndPoint).Address;
            var req = ReadRequest(stream);
            if (req == null) return; // connection closed or garbage
            var path = req.Path;
            string outcome = "?";
            try
            {
                if (_config.AllowedClients.Count > 0 && !_config.AllowedClients.Contains(remote.ToString()))
                {
                    outcome = "forbidden";
                    Json(stream, 403, new JObject { ["success"] = false, ["error"] = "Client not allowed" });
                    return;
                }
                if (!Authorized(req))
                {
                    outcome = "unauthorized";
                    Thread.Sleep(500);
                    Json(stream, 401, new JObject { ["success"] = false, ["error"] = "Invalid or missing token" });
                    return;
                }

                if (path.Equals(AgentProtocol.HealthPath, StringComparison.OrdinalIgnoreCase))
                {
                    var info = JObject.FromObject(StationInfo.Collect(_ops.Options, "Pcs7AgentXp"), Pcs7Operations.Serializer);
                    info["protocol"] = AgentProtocol.Version;
                    info["port"] = _config.Port;
                    info["allowedClients"] = new JArray(_config.AllowedClients.ToArray());
                    outcome = "ok";
                    Json(stream, 200, new JObject { ["success"] = true, ["result"] = info });
                }
                else if (path.StartsWith(AgentProtocol.InvokePath, StringComparison.OrdinalIgnoreCase) && req.Method == "POST")
                {
                    var op = Uri.UnescapeDataString(path.Substring(AgentProtocol.InvokePath.Length));
                    path = op;
                    var args = ReadBody(req);
                    try
                    {
                        var result = _ops.Invoke(op, args);
                        var files = new JArray();
                        foreach (var rel in _ops.ProducedFiles(result))
                            files.Add(new JObject { ["relative"] = rel, ["path"] = _ops.ResolveWorkFile(rel) });
                        outcome = "ok";
                        Json(stream, 200, new JObject { ["success"] = true, ["result"] = result, ["files"] = files });
                    }
                    catch (Exception ex)
                    {
                        outcome = "error: " + ComObj.Describe(ex);
                        Json(stream, 200, new JObject { ["success"] = false, ["error"] = ComObj.Describe(ex) });
                    }
                }
                else if (path.Equals(AgentProtocol.FilePath, StringComparison.OrdinalIgnoreCase) && req.Method == "GET")
                {
                    var rel = QueryValue(req.Query, "path") ?? "";
                    path += " " + rel;
                    var file = _ops.ResolveWorkFile(rel);
                    if (!File.Exists(file))
                    {
                        outcome = "not found";
                        Json(stream, 404, new JObject { ["success"] = false, ["error"] = "File not found" });
                        return;
                    }
                    using (var fs = File.OpenRead(file))
                    {
                        WriteHead(stream, 200, "application/octet-stream", fs.Length);
                        var buf = new byte[65536];
                        int n;
                        while ((n = fs.Read(buf, 0, buf.Length)) > 0) stream.Write(buf, 0, n);
                    }
                    stream.Flush();
                    outcome = "ok";
                }
                else
                {
                    outcome = "not found";
                    Json(stream, 404, new JObject { ["success"] = false, ["error"] = "Unknown endpoint" });
                }
            }
            catch (Exception ex)
            {
                outcome = "failed: " + ex.Message;
                try { Json(stream, 400, new JObject { ["success"] = false, ["error"] = ex.Message }); } catch { }
            }
            finally
            {
                AgentLog.Write($"{remote} {req.Method} {path} -> {outcome} ({sw.ElapsedMilliseconds} ms)");
            }
        }

        /// <summary>Reads request line and headers byte by byte (no read-ahead), then exposes the body as a limited stream.</summary>
        private static Request? ReadRequest(NetworkStream stream)
        {
            var head = new MemoryStream();
            uint last4 = 0; // last four bytes read; 0x0D0A0D0A = "\r\n\r\n"
            while (last4 != 0x0D0A0D0A)
            {
                int b;
                try { b = stream.ReadByte(); } catch (IOException) { return null; }
                if (b < 0) return null;
                head.WriteByte((byte)b);
                if (head.Length > MaxHeaderBytes) throw new InvalidOperationException("Request headers too large");
                last4 = (last4 << 8) | (uint)b;
            }
            var lines = Encoding.ASCII.GetString(head.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None);
            var first = lines[0].Split(' ');
            if (first.Length < 2) return null;
            var req = new Request { Method = first[0].ToUpperInvariant() };
            var target = first[1];
            var q = target.IndexOf('?');
            req.Path = q >= 0 ? target.Substring(0, q) : target;
            req.Query = q >= 0 ? target.Substring(q + 1) : "";
            for (int i = 1; i < lines.Length; i++)
            {
                var c = lines[i].IndexOf(':');
                if (c > 0) req.Headers[lines[i].Substring(0, c).Trim()] = lines[i].Substring(c + 1).Trim();
            }
            if (req.Headers.TryGetValue("Transfer-Encoding", out var te) && te.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0)
                throw new InvalidOperationException("Chunked request bodies are not supported");
            if (req.Headers.TryGetValue("Content-Length", out var cl) && long.TryParse(cl, out var len) && len > 0)
            {
                if (len > MaxBodyBytes) throw new InvalidOperationException("Request too large");
                req.ContentLength = len;
                req.Body = new BoundedStream(stream, len);
            }
            if (req.Headers.TryGetValue("Expect", out var ex) && ex.Equals("100-continue", StringComparison.OrdinalIgnoreCase))
            {
                var cont = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                stream.Write(cont, 0, cont.Length);
            }
            return req;
        }

        private static string? QueryValue(string query, string name)
        {
            foreach (var part in query.Split('&'))
            {
                var eq = part.IndexOf('=');
                var key = Uri.UnescapeDataString((eq >= 0 ? part.Substring(0, eq) : part).Replace('+', ' '));
                if (key.Equals(name, StringComparison.OrdinalIgnoreCase))
                    return eq >= 0 ? Uri.UnescapeDataString(part.Substring(eq + 1).Replace('+', ' ')) : "";
            }
            return null;
        }

        private bool Authorized(Request req)
        {
            req.Headers.TryGetValue("Authorization", out var header);
            header ??= "";
            if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return false;
            var given = Encoding.UTF8.GetBytes(header.Substring(7).Trim());
            var diff = given.Length ^ _token.Length;
            for (int i = 0; i < Math.Min(given.Length, _token.Length); i++) diff |= given[i] ^ _token[i];
            return diff == 0;
        }

        private static JObject ReadBody(Request req)
        {
            if (req.ContentLength == 0) return new JObject();
            using (var reader = new StreamReader(req.Body, Encoding.UTF8))
                return JsonUtil.Read(reader) as JObject ?? throw new InvalidOperationException("JSON object expected");
        }

        private static void WriteHead(Stream s, int status, string contentType, long length)
        {
            var reason = status switch { 200 => "OK", 400 => "Bad Request", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found", _ => "Error" };
            var head = $"HTTP/1.1 {status} {reason}\r\nContent-Type: {contentType}\r\nContent-Length: {length}\r\nConnection: close\r\nServer: Pcs7AgentXp\r\n\r\n";
            var bytes = Encoding.ASCII.GetBytes(head);
            s.Write(bytes, 0, bytes.Length);
        }

        private static void Json(Stream s, int status, JObject body)
        {
            var bytes = Encoding.UTF8.GetBytes(body.ToString(Formatting.None));
            WriteHead(s, status, "application/json; charset=utf-8", bytes.Length);
            s.Write(bytes, 0, bytes.Length);
            s.Flush();
        }

        /// <summary>Read-only view of exactly <c>length</c> bytes of the connection.</summary>
        private sealed class BoundedStream : Stream
        {
            private readonly Stream _inner; private long _left;
            public BoundedStream(Stream inner, long length) { _inner = inner; _left = length; }
            public override int Read(byte[] buffer, int offset, int count)
            {
                if (_left <= 0) return 0;
                var n = _inner.Read(buffer, offset, (int)Math.Min(count, _left));
                if (n <= 0) throw new IOException("Connection closed before the end of the request body");
                _left -= n;
                return n;
            }
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        public void Dispose()
        {
            _running = false;
            try { _listener?.Stop(); } catch { }
            _ops.Dispose();
        }
    }
}
