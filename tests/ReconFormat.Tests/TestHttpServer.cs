// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ReconFormat.Tests;

/// <summary>
/// A minimal HTTP/1.1 server on the loopback interface, for testing the HTTP
/// source without the internet: it serves one file, honouring or ignoring
/// Range as told, one request per connection.
/// </summary>
internal sealed class TestHttpServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;

    public TestHttpServer(byte[] data)
    {
        Data = data;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Uri = new Uri("http://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port + "/file.mld");
        _loop = Task.Run(AcceptLoop);
    }

    public Uri Uri { get; }

    public byte[] Data { get; set; }

    /// <summary>Whether to answer Range requests with 206 (else 200 and the whole file).</summary>
    public bool HonourRange { get; set; } = true;

    /// <summary>If set, every GET and HEAD gets this status and no body.</summary>
    public int? Status { get; set; }

    public string? ETag { get; set; }

    public string? LastModified { get; set; }

    /// <summary>If set, a 206 carries at most this many bytes.</summary>
    public int? MaxPartLength { get; set; }

    /// <summary>Whether a 206 omits the file's total length (Content-Range: bytes a-b/*).</summary>
    public bool HideLength { get; set; }

    public ConcurrentQueue<Request> Requests { get; } = new();

    public int RequestCount => Requests.Count;

    public sealed class Request
    {
        public string Method { get; set; } = "";
        public string? Range { get; set; }
        public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private async Task AcceptLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { return; }
            catch (InvalidOperationException) { return; }
            _ = Task.Run(() => Serve(client));
        }
    }

    private async Task Serve(TcpClient client)
    {
        using (client)
        {
            try
            {
                NetworkStream stream = client.GetStream();
                string head = await ReadHead(stream).ConfigureAwait(false);
                if (head.Length == 0) return;
                string[] lines = head.Split(new[] { "\r\n" }, StringSplitOptions.None);
                var request = new Request { Method = lines[0].Split(' ')[0] };
                for (int i = 1; i < lines.Length; i++)
                {
                    int colon = lines[i].IndexOf(':');
                    if (colon > 0) request.Headers[lines[i].Substring(0, colon).Trim()] = lines[i].Substring(colon + 1).Trim();
                }
                request.Range = request.Headers.TryGetValue("Range", out string? r) ? r : null;
                Requests.Enqueue(request);
                byte[] response = Respond(request);
                await stream.WriteAsync(response, 0, response.Length).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            }
            catch (Exception e) when (e is System.IO.IOException || e is SocketException || e is ObjectDisposedException)
            {
                // the client went away
            }
        }
    }

    private static async Task<string> ReadHead(NetworkStream stream)
    {
        var bytes = new List<byte>();
        var one = new byte[1];
        while (true)
        {
            int n = await stream.ReadAsync(one, 0, 1).ConfigureAwait(false);
            if (n == 0) return "";
            bytes.Add(one[0]);
            int c = bytes.Count;
            if (c >= 4 && bytes[c - 4] == '\r' && bytes[c - 3] == '\n' && bytes[c - 2] == '\r' && bytes[c - 1] == '\n')
            {
                return Encoding.ASCII.GetString(bytes.ToArray(), 0, c - 4);
            }
        }
    }

    private byte[] Respond(Request request)
    {
        byte[] data = Data;
        var headers = new List<string>();
        if (ETag != null) headers.Add("ETag: " + ETag);
        if (LastModified != null) headers.Add("Last-Modified: " + LastModified);
        if (Status is int status) return Message(status, "Status", headers, Array.Empty<byte>(), true);
        if (request.Method == "HEAD")
        {
            headers.Add("Content-Length: " + data.Length);
            return Message(200, "OK", headers, Array.Empty<byte>(), false);
        }
        if (!HonourRange || request.Range is null) return Message(200, "OK", headers, data, true);

        // bytes=a-b
        string spec = request.Range.Substring("bytes=".Length);
        long from = long.Parse(spec.Substring(0, spec.IndexOf('-')), CultureInfo.InvariantCulture);
        long to = long.Parse(spec.Substring(spec.IndexOf('-') + 1), CultureInfo.InvariantCulture);
        if (from >= data.Length)
        {
            headers.Add("Content-Range: bytes */" + data.Length);
            return Message(416, "Range Not Satisfiable", headers, Array.Empty<byte>(), true);
        }
        to = Math.Min(to, data.Length - 1);
        if (MaxPartLength is int max) to = Math.Min(to, from + max - 1);
        var body = new byte[to - from + 1];
        Buffer.BlockCopy(data, (int)from, body, 0, body.Length);
        headers.Add("Content-Range: bytes " + from + "-" + to + "/" + (HideLength ? "*" : data.Length.ToString(CultureInfo.InvariantCulture)));
        return Message(206, "Partial Content", headers, body, true);
    }

    private static byte[] Message(int status, string reason, List<string> headers, byte[] body, bool withLength)
    {
        var sb = new StringBuilder();
        sb.Append("HTTP/1.1 ").Append(status).Append(' ').Append(reason).Append("\r\n");
        sb.Append("Connection: close\r\n");
        if (withLength) sb.Append("Content-Length: ").Append(body.Length).Append("\r\n");
        foreach (string h in headers) sb.Append(h).Append("\r\n");
        sb.Append("\r\n");
        byte[] head = Encoding.ASCII.GetBytes(sb.ToString());
        return Hex.Concat(head, body);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        try { _loop.Wait(TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
        _stop.Dispose();
    }
}
