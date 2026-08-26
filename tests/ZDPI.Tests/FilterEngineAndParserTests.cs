using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using ZDPI.Common.Models;
using ZDPI.Core.Engine;
using ZDPI.Core.Native;
using ZDPI.Core.Parsers;
using Xunit;

namespace ZDPI.Tests;

public class FilterEngineAndParserTests
{
    [Fact]
    public void WinDivertAddress_StructSize_MustBe80Bytes()
    {
        int size = Marshal.SizeOf<WinDivertAddress>();
        Assert.Equal(80, size);
    }

    [Fact]
    public void TlsParser_FragmentedRecord_ReturnsClientHelloWithoutCrashingOrBadSni()
    {
        // Build a truncated TLS packet where header declares 200 bytes length but payload is only 20 bytes
        var payload = new byte[20];
        payload[0] = 0x16; // Handshake
        payload[1] = 0x03; // TLS 1.0 (Version)
        payload[2] = 0x01;
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(3, 2), 200); // 200 bytes expected
        payload[5] = 0x01; // ClientHello

        bool parsed = TlsParser.TryParseClientHello(payload, out var info);

        Assert.True(parsed);
        Assert.True(info.IsClientHello);
        Assert.Null(info.SniHost);
        Assert.Equal(-1, info.SniOffsetInPayload);
    }

    [Theory]
    [InlineData("GET", "GET / HTTP/1.1\r\nHost: example.com\r\n\r\n", "example.com")]
    [InlineData("POST", "POST /api/v1/submit HTTP/1.1\r\nHost: api.example.org\r\nContent-Length: 0\r\n\r\n", "api.example.org")]
    [InlineData("HEAD", "HEAD /status HTTP/1.1\r\nHost: cdn.test.net\r\n\r\n", "cdn.test.net")]
    public void HttpParser_ValidRequests_ParsesMethodAndHost(string expectedMethod, string rawRequest, string expectedHost)
    {
        byte[] payload = Encoding.ASCII.GetBytes(rawRequest);
        bool parsed = HttpParser.TryParseHttpRequest(payload, out var info);

        Assert.True(parsed);
        Assert.True(info.IsHttpRequest);
        Assert.Equal(expectedMethod, info.Method);
        Assert.Equal(expectedHost, info.Host);
        Assert.True(info.HostHeaderOffset > 0);
    }

    [Fact]
    public void HttpParser_NonHttpRequest_ReturnsFalseImmediately()
    {
        byte[] randomBytes = new byte[] { 0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A };
        bool parsed = HttpParser.TryParseHttpRequest(randomBytes, out var info);

        Assert.False(parsed);
        Assert.False(info.IsHttpRequest);
    }

    [Fact]
    public void ShouldBypass_BlacklistOnly_EmptyList_ReturnsFalse()
    {
        var config = new AppConfig
        {
            UseBlacklistOnly = true,
            BlacklistDomains = new List<string>()
        };

        bool bypass = PacketFilterEngine.ShouldBypass("example.com", config);
        Assert.False(bypass);
    }

    [Fact]
    public void ShouldBypass_BlacklistOnly_MatchingDomain_ReturnsTrue()
    {
        var config = new AppConfig
        {
            UseBlacklistOnly = true,
            BlacklistDomains = new List<string> { "blocked.com", "sub.banned.org" }
        };

        Assert.True(PacketFilterEngine.ShouldBypass("blocked.com", config));
        Assert.True(PacketFilterEngine.ShouldBypass("api.blocked.com", config));
        Assert.False(PacketFilterEngine.ShouldBypass("allowed.com", config));
    }

    [Fact]
    public void ShouldBypass_Whitelist_MatchingDomain_ReturnsFalse()
    {
        var config = new AppConfig
        {
            UseBlacklistOnly = false,
            WhitelistDomains = new List<string> { "direct.com" }
        };

        // Whitelisted domain -> should NOT bypass
        Assert.False(PacketFilterEngine.ShouldBypass("direct.com", config));
        Assert.False(PacketFilterEngine.ShouldBypass("sub.direct.com", config));

        // Non-whitelisted domain -> should bypass
        Assert.True(PacketFilterEngine.ShouldBypass("other.com", config));
    }
}
