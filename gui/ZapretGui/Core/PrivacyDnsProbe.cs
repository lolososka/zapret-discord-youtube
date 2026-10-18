using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace ZapretGui.Core;

/// <summary>
/// A bounded, certificate-validated binary DNS query. Connections go to a built-in resolver IP
/// while HTTPS retains the provider hostname for SNI/certificate verification: no plaintext
/// bootstrap DNS, proxy, custom certificate bypass, cache-only ping or external browser extension.
/// This is provider validation, not proof of the Windows DNS-client traffic path.
/// </summary>
public static class PrivacyDnsProbe
{
    public static byte[] CreateQuery()
    {
        // example.com is fixed public test data, not the user's browsing history.
        byte[] query = [0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0,
            7, (byte)'e', (byte)'x', (byte)'a', (byte)'m', (byte)'p', (byte)'l', (byte)'e',
            3, (byte)'c', (byte)'o', (byte)'m', 0, 0, 1, 0, 1];
        RandomNumberGenerator.Fill(query.AsSpan(0, 2));
        return query;
    }

    public static async Task<bool> ProbeAsync(PrivacyDnsProviderSettings provider, CancellationToken ct)
    {
        // Never trust a caller-supplied record as a new URL/provider configuration.
        var known = PrivacyDnsProviderSettings.Get(provider.Provider);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        using var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(8),
            ConnectCallback = async (_, cancellation) =>
            {
                foreach (var address in new[] { known.IPv4[0], known.IPv6[0] })
                {
                    var ip = IPAddress.Parse(address);
                    var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                    using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                    attempt.CancelAfter(TimeSpan.FromSeconds(3));
                    try
                    {
                        await socket.ConnectAsync(new IPEndPoint(ip, 443), attempt.Token).ConfigureAwait(false);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                    { socket.Dispose(); throw; }
                    catch { socket.Dispose(); }
                }
                throw new HttpRequestException("Встроенный DoH-провайдер недоступен по IPv4/IPv6.");
            },
        };
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var query = CreateQuery();
        using var request = new HttpRequestMessage(HttpMethod.Post, known.Template)
        {
            Content = new ByteArrayContent(query),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/dns-message");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/dns-message"));
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType != "application/dns-message" ||
                response.Content.Headers.ContentLength is > 4096) return false;
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            var buffer = new byte[4097];
            int length = 0;
            while (length < buffer.Length)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(length), deadline.Token).ConfigureAwait(false);
                if (read == 0) break;
                length += read;
            }
            return length <= 4096 && ValidateAnswer(query, buffer.AsSpan(0, length));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return false; }
    }

    /// <summary>Validate transaction, echoed question, flags, record bounds and at least one IN/A answer.</summary>
    public static bool ValidateAnswer(ReadOnlySpan<byte> query, ReadOnlySpan<byte> response)
    {
        if (query.Length != 29 || response.Length < query.Length || response.Length > 4096 ||
            !response[..2].SequenceEqual(query[..2])) return false;
        ushort flags = BinaryPrimitives.ReadUInt16BigEndian(response.Slice(2, 2));
        if ((flags & 0x8000) == 0 || (flags & 0x7800) != 0 || (flags & 0x0200) != 0 || (flags & 0x000F) != 0 ||
            BinaryPrimitives.ReadUInt16BigEndian(response.Slice(4, 2)) != 1 ||
            !response.Slice(12, query.Length - 12).SequenceEqual(query[12..])) return false;
        int answerCount = BinaryPrimitives.ReadUInt16BigEndian(response.Slice(6, 2));
        int authorityCount = BinaryPrimitives.ReadUInt16BigEndian(response.Slice(8, 2));
        int additionalCount = BinaryPrimitives.ReadUInt16BigEndian(response.Slice(10, 2));
        if (answerCount < 1 || answerCount + authorityCount + additionalCount > 128) return false;
        int offset = query.Length;
        bool hasAddress = false;
        for (int record = 0; record < answerCount + authorityCount + additionalCount; record++)
        {
            if (!SkipName(response, ref offset) || offset > response.Length - 10) return false;
            ushort type = BinaryPrimitives.ReadUInt16BigEndian(response.Slice(offset, 2));
            ushort recordClass = BinaryPrimitives.ReadUInt16BigEndian(response.Slice(offset + 2, 2));
            ushort length = BinaryPrimitives.ReadUInt16BigEndian(response.Slice(offset + 8, 2));
            offset += 10;
            if (offset > response.Length - length) return false;
            if (record < answerCount && type == 1 && recordClass == 1 && length == 4) hasAddress = true;
            offset += length;
        }
        return hasAddress && offset == response.Length;
    }

    private static bool SkipName(ReadOnlySpan<byte> message, ref int offset)
    {
        int current = offset, steps = 0;
        bool jumped = false;
        while (steps++ < 128 && current < message.Length)
        {
            int length = message[current++];
            if (length == 0)
            {
                if (!jumped) offset = current;
                return true;
            }
            if ((length & 0xC0) == 0xC0)
            {
                if (current >= message.Length) return false;
                int target = ((length & 0x3F) << 8) | message[current++];
                // DNS compression may only refer to prior data. This also rejects loops.
                if (target >= current - 2 || target < 12) return false;
                if (!jumped) offset = current;
                jumped = true;
                current = target;
            }
            else
            {
                if ((length & 0xC0) != 0 || length > 63 || current > message.Length - length) return false;
                current += length;
            }
        }
        return false;
    }
}
