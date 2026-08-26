using System.Buffers.Binary;
using System.Text;

namespace ZDPI.Core.Parsers;

public class TlsInfo
{
    public bool IsClientHello { get; set; }
    public string? SniHost { get; set; }
    public int SniOffsetInPayload { get; set; } = -1;
    public int SniLength { get; set; } = 0;
}

public static class TlsParser
{
    // ContentType: 0x16 (Handshake)
    private const byte TlsContentTypeHandshake = 0x16;
    // HandshakeType: 0x01 (ClientHello)
    private const byte HandshakeTypeClientHello = 0x01;

    public static bool TryParseClientHello(ReadOnlySpan<byte> payload, out TlsInfo info)
    {
        info = new TlsInfo();

        // Check minimal TLS Record header length (5 bytes)
        // [0] ContentType (1 byte)
        // [1-2] Version (2 bytes)
        // [3-4] Length (2 bytes)
        if (payload.Length < 5) return false;

        if (payload[0] != TlsContentTypeHandshake) return false;

        // TLS Version check (0x03, 0x01/0x02/0x03)
        if (payload[1] != 0x03) return false;

        int recordLength = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(3, 2));
        if (payload.Length < 5 + recordLength)
        {
            // Fragmented or truncated packet: do not attempt to parse incomplete extensions
            info.IsClientHello = true;
            return true;
        }

        // Handshake Header
        // [5] Handshake Type (0x01 for ClientHello)
        // [6-8] Handshake Length (3 bytes uint24)
        if (payload.Length < 9) return false;
        if (payload[5] != HandshakeTypeClientHello) return false;

        info.IsClientHello = true;

        int offset = 9; // Skip TLS Record Header (5) + Handshake Header (4)

        // Skip Client Version (2 bytes) + Random (32 bytes) = 34 bytes
        if (payload.Length < offset + 34) return true;
        offset += 34;

        // Session ID Length (1 byte)
        if (payload.Length < offset + 1) return true;
        int sessionIdLen = payload[offset];
        offset += 1 + sessionIdLen;

        // Cipher Suites Length (2 bytes)
        if (payload.Length < offset + 2) return true;
        int cipherSuitesLen = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(offset, 2));
        offset += 2 + cipherSuitesLen;

        // Compression Methods Length (1 byte)
        if (payload.Length < offset + 1) return true;
        int compressionLen = payload[offset];
        offset += 1 + compressionLen;

        // Extensions Length (2 bytes)
        if (payload.Length < offset + 2) return true;
        int extensionsLen = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(offset, 2));
        offset += 2;

        int endOfExtensions = Math.Min(offset + extensionsLen, payload.Length);

        // Scan Extensions
        while (offset + 4 <= endOfExtensions)
        {
            ushort extType = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(offset, 2));
            ushort extLen = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(offset + 2, 2));
            offset += 4;

            if (extType == 0x0000) // Server Name Indication (SNI)
            {
                // SNI list length (2 bytes)
                if (offset + 2 <= endOfExtensions)
                {
                    ushort sniListLen = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(offset, 2));
                    int sniOffset = offset + 2;

                    // ServerNameType (1 byte, 0 = host_name)
                    // ServerNameLength (2 bytes)
                    if (sniOffset + 3 <= endOfExtensions && payload[sniOffset] == 0x00)
                    {
                        ushort hostLen = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(sniOffset + 1, 2));
                        int hostOffset = sniOffset + 3;

                        if (hostOffset + hostLen <= payload.Length)
                        {
                            info.SniHost = Encoding.ASCII.GetString(payload.Slice(hostOffset, hostLen));
                            info.SniOffsetInPayload = hostOffset;
                            info.SniLength = hostLen;
                        }
                    }
                }
                break;
            }

            offset += extLen;
        }

        return true;
    }
}
