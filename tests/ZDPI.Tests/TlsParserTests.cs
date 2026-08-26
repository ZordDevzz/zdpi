using System.Buffers.Binary;
using System.Text;
using ZDPI.Common.Ipc;
using ZDPI.Common.Models;
using ZDPI.Core.Parsers;

namespace ZDPI.Tests;

public class TlsParserTests
{
    [Fact]
    public void TestParseTlsClientHello_WithSni()
    {
        // Build a minimal valid TLS 1.2 / 1.3 ClientHello with SNI "example.com"
        var stream = new MemoryStream();
        
        // TLS Record Header (5 bytes)
        stream.WriteByte(0x16); // Handshake
        stream.WriteByte(0x03); // TLS 1.0 (Record version)
        stream.WriteByte(0x01);
        stream.Write(new byte[2]); // Placeholder for record length

        int recordStart = (int)stream.Position;

        // Handshake Header (4 bytes)
        stream.WriteByte(0x01); // ClientHello
        stream.Write(new byte[3]); // Placeholder for handshake length

        int handshakeStart = (int)stream.Position;

        // Client Version (2 bytes)
        stream.WriteByte(0x03);
        stream.WriteByte(0x03);

        // Random (32 bytes)
        stream.Write(new byte[32]);

        // Session ID (1 byte length = 0)
        stream.WriteByte(0x00);

        // Cipher Suites (2 bytes len = 2, 2 bytes suite)
        stream.WriteByte(0x00);
        stream.WriteByte(0x02);
        stream.WriteByte(0x13);
        stream.WriteByte(0x01);

        // Compression Methods (1 byte len = 1, 0x00)
        stream.WriteByte(0x01);
        stream.WriteByte(0x00);

        // Extensions Length (2 bytes placeholder)
        int extStart = (int)stream.Position;
        stream.Write(new byte[2]);

        // Extension: SNI (Type: 0x0000)
        string host = "example.com";
        byte[] hostBytes = Encoding.ASCII.GetBytes(host);

        stream.WriteByte(0x00);
        stream.WriteByte(0x00); // Extension Type: 0 (server_name)

        int extDataLen = 2 + 1 + 2 + hostBytes.Length; // list_len (2) + type (1) + host_len (2) + host
        stream.WriteByte((byte)(extDataLen >> 8));
        stream.WriteByte((byte)extDataLen);

        // SNI List Length
        int listLen = 1 + 2 + hostBytes.Length;
        stream.WriteByte((byte)(listLen >> 8));
        stream.WriteByte((byte)listLen);

        // Name Type: 0 (host_name)
        stream.WriteByte(0x00);

        // Name Length
        stream.WriteByte((byte)(hostBytes.Length >> 8));
        stream.WriteByte((byte)hostBytes.Length);

        // Hostname
        stream.Write(hostBytes);

        // Patch Extensions Length
        int totalExtLen = (int)stream.Position - extStart - 2;
        byte[] data = stream.ToArray();
        data[extStart] = (byte)(totalExtLen >> 8);
        data[extStart + 1] = (byte)totalExtLen;

        // Patch Handshake Length
        int handshakeLen = data.Length - handshakeStart;
        data[recordStart + 1] = (byte)(handshakeLen >> 16);
        data[recordStart + 2] = (byte)(handshakeLen >> 8);
        data[recordStart + 3] = (byte)handshakeLen;

        // Patch Record Length
        int recordLen = data.Length - recordStart;
        data[3] = (byte)(recordLen >> 8);
        data[4] = (byte)recordLen;

        // Test Parser
        bool success = TlsParser.TryParseClientHello(data, out var info);

        Assert.True(success);
        Assert.True(info.IsClientHello);
        Assert.Equal("example.com", info.SniHost);
        Assert.True(info.SniOffsetInPayload > 0);
        Assert.Equal(hostBytes.Length, info.SniLength);
    }

    [Fact]
    public void TestParseHttpRequest_WithHost()
    {
        string rawHttp = "GET /index.html HTTP/1.1\r\nHost: example.com\r\nUser-Agent: Mozilla/5.0\r\n\r\n";
        byte[] payload = Encoding.ASCII.GetBytes(rawHttp);

        bool success = HttpParser.TryParseHttpRequest(payload, out var info);

        Assert.True(success);
        Assert.True(info.IsHttpRequest);
        Assert.Equal("GET", info.Method);
        Assert.Equal("example.com", info.Host);
        Assert.True(info.HostHeaderOffset > 0);
    }

    [Fact]
    public void TestIpcSerialization()
    {
        var original = new ServiceStatusDto
        {
            State = ServiceState.Running,
            CurrentMode = BypassMode.Aggressive,
            StartedAt = DateTime.UtcNow,
            Stats = new TrafficStats
            {
                TotalPacketsBypassed = 100,
                TotalBytesCaptured = 102400
            }
        };

        var request = IpcRequest.Create(IpcCommandType.GetStatus, original);
        var restored = request.GetPayload<ServiceStatusDto>();

        Assert.NotNull(restored);
        Assert.Equal(ServiceState.Running, restored.State);
        Assert.Equal(BypassMode.Aggressive, restored.CurrentMode);
        Assert.Equal(100, restored.Stats.TotalPacketsBypassed);
    }
}
