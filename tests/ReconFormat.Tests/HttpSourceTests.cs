// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using ReconFormat.IO;
using Xunit;

namespace ReconFormat.Tests;

public class HttpSourceTests
{
    private static readonly byte[] Data = SourceTests.Data(200_000);

    [Fact]
    public void ContractWithRangeRequests()
    {
        using var server = new TestHttpServer(Data);
        using var source = RandomAccessSource.FromUrl(server.Uri);
        SourceTests.CheckContract(source, Data);
    }

    [Fact]
    public async Task ContractWithRangeRequestsAsync()
    {
        using var server = new TestHttpServer(Data);
        using var source = RandomAccessSource.FromUrl(server.Uri.ToString());
        await SourceTests.CheckContractAsync(source, Data);
    }

    [Fact]
    public void TheHeaderCostsOneRequest()
    {
        using var server = new TestHttpServer(Data);
        using var source = RandomAccessSource.FromUrl(server.Uri);
        Assert.Equal(Data.Take(18), source.Read(0, 18));        // identifier + header length
        Assert.Equal(Data.Skip(18).Take(4000), source.Read(18, 4000)); // the header
        Assert.Equal(1, server.RequestCount);
        Assert.Equal("bytes=0-65535", server.Requests.Single().Range);
        Assert.Equal(Data.Length, source.GetLength());          // from Content-Range: no request
        Assert.Equal(1, source.RequestCount);

        // A block beyond the prefetch: exactly its range
        Assert.Equal(Data.Skip(150_000).Take(1000), source.Read(150_000, 1000));
        Assert.Equal("bytes=150000-150999", server.Requests.Last().Range);
        // A block across the prefetch's end
        Assert.Equal(Data.Skip(65_000).Take(1000), source.Read(65_000, 1000));
        Assert.Equal(3, server.RequestCount);
    }

    [Fact]
    public void AFirstReadBeyondThePrefetchFetchesEnough()
    {
        using var server = new TestHttpServer(Data);
        using var source = RandomAccessSource.FromUrl(server.Uri);
        Assert.Equal(Data.Take(100_000), source.Read(0, 100_000));
        Assert.Equal("bytes=0-99999", server.Requests.Single().Range);
        Assert.Equal(Data.Skip(500).Take(99_000), source.Read(500, 99_000));
        Assert.Equal(1, server.RequestCount);
    }

    [Fact]
    public void ConcurrentFirstReadsShareThePrefetch()
    {
        using var server = new TestHttpServer(Data);
        using var source = RandomAccessSource.FromUrl(server.Uri);
        Parallel.For(0, 16, i => Assert.Equal(Data.Skip(i * 100).Take(100), source.Read(i * 100, 100)));
        Assert.Equal(1, server.RequestCount);
    }

    [Fact]
    public void AServerIgnoringRangeIsReadOnce()
    {
        using var server = new TestHttpServer(Data) { HonourRange = false };
        using var source = RandomAccessSource.FromUrl(server.Uri);
        SourceTests.CheckContract(source, Data);
        Assert.Equal(1, server.RequestCount); // the 200's whole body is kept
    }

    [Fact]
    public void AServerIgnoringRangeWithoutPrefetch()
    {
        using var server = new TestHttpServer(Data) { HonourRange = false };
        using var source = RandomAccessSource.FromUrl(server.Uri, new HttpSourceOptions { Prefetch = 0 });
        Assert.Equal(Data.Skip(150_000).Take(10), source.Read(150_000, 10));
        Assert.Equal(Data.Skip(10).Take(10), source.Read(10, 10));
        Assert.Equal(Data.Length, source.GetLength());
        Assert.Equal(1, server.RequestCount);
    }

    [Fact]
    public void WithoutPrefetchEachReadIsItsOwnRange()
    {
        using var server = new TestHttpServer(Data);
        using var source = RandomAccessSource.FromUrl(server.Uri, new HttpSourceOptions { Prefetch = 0 });
        Assert.Equal(Data.Skip(10).Take(8), source.Read(10, 8));
        Assert.Equal("bytes=10-17", server.Requests.Last().Range);
        Assert.Equal(Data.Length, source.GetLength());
        Assert.Equal(1, server.RequestCount); // the 206 gave the length
    }

    [Fact]
    public void LengthFromHeadWhenRangesDoNotTellIt()
    {
        using var server = new TestHttpServer(Data) { HideLength = true };
        using var source = RandomAccessSource.FromUrl(server.Uri, new HttpSourceOptions { Prefetch = 0 });
        Assert.Equal(Data.Length, source.GetLength());
        Assert.Equal("HEAD", server.Requests.Single().Method);
    }

    [Fact]
    public void RangeNotSatisfiableIsTheEndOfTheFile()
    {
        using var server = new TestHttpServer(Data) { HideLength = true };
        using var source = RandomAccessSource.FromUrl(server.Uri, new HttpSourceOptions { Prefetch = 0 });
        Assert.Empty(source.Read(Data.Length + 5, 10));
        Assert.Equal(Data.Length, source.GetLength()); // 416's Content-Range: bytes */N
        Assert.Throws<ReconTruncatedException>(() => source.ReadExactly(Data.Length - 1, 2));
    }

    [Fact]
    public void ShortPartialResponsesAreCompleted()
    {
        using var server = new TestHttpServer(Data) { MaxPartLength = 1000 };
        using var source = RandomAccessSource.FromUrl(server.Uri, new HttpSourceOptions { Prefetch = 0 });
        Assert.Equal(Data.Skip(100).Take(3500), source.Read(100, 3500));
        Assert.Equal(4, server.RequestCount);
        Assert.Equal(Data.Skip(Data.Length - 10), source.Read(Data.Length - 10, 3500)); // no request past the end
        Assert.Equal(5, server.RequestCount);
    }

    [Fact]
    public void ErrorStatusesThrow()
    {
        using var server = new TestHttpServer(Data) { Status = 404 };
        using var source = RandomAccessSource.FromUrl(server.Uri);
        var e = Assert.Throws<ReconHttpException>(() => source.Read(0, 10));
        Assert.Equal(404, e.StatusCode);
        Assert.Equal(server.Uri, e.Uri);
        // A failed prefetch is tried again
        server.Status = null;
        Assert.Equal(Data.Take(10), source.Read(0, 10));
    }

    [Fact]
    public async Task NoServerIsStatusZero()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        using var source = RandomAccessSource.FromUrl(new Uri("http://127.0.0.1:" + port + "/x"));
        var e = await Assert.ThrowsAsync<ReconHttpException>(() => source.ReadAsync(0, 10));
        Assert.Equal(0, e.StatusCode);
    }

    [Fact]
    public void AChangedFileIsNoticed()
    {
        using var server = new TestHttpServer(Data) { ETag = "\"v1\"" };
        using var source = RandomAccessSource.FromUrl(server.Uri);
        source.Read(0, 10);
        source.Read(100_000, 10);
        server.ETag = "\"v2\"";
        Assert.Throws<SourceChangedException>(() => source.Read(150_000, 10));
    }

    [Fact]
    public void LastModifiedServesWhenThereIsNoETag()
    {
        using var server = new TestHttpServer(Data) { LastModified = "Sun, 20 Dec 2026 10:00:00 GMT" };
        using var source = RandomAccessSource.FromUrl(server.Uri, new HttpSourceOptions { Prefetch = 0 });
        source.Read(0, 10);
        server.LastModified = "Sun, 20 Dec 2026 11:00:00 GMT";
        Assert.Throws<SourceChangedException>(() => source.Read(10, 10));
    }

    [Fact]
    public void HeadersAndClientAreUsed()
    {
        using var server = new TestHttpServer(Data);
        using var client = new System.Net.Http.HttpClient();
        var options = new HttpSourceOptions
        {
            Client = client,
            Headers = new Dictionary<string, string> { ["Authorization"] = "Bearer token", ["X-Test"] = "1" },
        };
        using (var source = RandomAccessSource.FromUrl(server.Uri, options))
        {
            source.Read(0, 10);
        }
        var request = server.Requests.Single();
        Assert.Equal("Bearer token", request.Headers["Authorization"]);
        Assert.Equal("1", request.Headers["X-Test"]);
        // The caller's client is not disposed with the source
        using var again = RandomAccessSource.FromUrl(server.Uri, new HttpSourceOptions { Client = client });
        Assert.Equal(Data.Take(5), again.Read(0, 5));
    }

    [Fact]
    public void SmallFiles()
    {
        byte[] small = SourceTests.Data(50);
        using var server = new TestHttpServer(small);
        using var source = RandomAccessSource.FromUrl(server.Uri);
        SourceTests.CheckContract(source, small);
        Assert.Equal(1, server.RequestCount); // the prefetch holds the whole file
    }

    [Fact]
    public void BadArguments()
    {
        Assert.Throws<ArgumentException>(() => RandomAccessSource.FromUrl(new Uri("relative", UriKind.Relative)));
        Assert.Throws<ArgumentOutOfRangeException>(() => RandomAccessSource.FromUrl(new Uri("http://127.0.0.1/"), new HttpSourceOptions { Prefetch = -1 }));
    }
}
