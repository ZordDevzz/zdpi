using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ZDPI.Common.Models;
using ZDPI.Core.Native;
using ZDPI.Core.Parsers;

namespace ZDPI.Core.Engine;

public class PacketFilterEngine : IDisposable
{
    private IntPtr _divertHandle = WinDivertNative.InvalidHandleValue;
    private Thread? _workerThread;
    private volatile bool _isRunning = false;
    private AppConfig _config = new();
    // Pre-normalised (trimmed, lower-cased, non-empty) domain arrays computed once per config
    // update so the per-packet ShouldBypass path performs a simple array scan with no LINQ.
    private string[] _blacklistDomains = [];
    private string[] _whitelistDomains = [];
    private readonly TrafficStats _stats = new();
    private readonly object _lock = new();


    public event Action<string>? OnLog;
    public event Action<string, string>? OnBypassedDomain; // (Domain, Protocol)

    public bool IsRunning => _isRunning;
    public TrafficStats Stats => _stats;

    public void Start(AppConfig config)
    {
        lock (_lock)
        {
            if (_isRunning) return;
            _config = config;
            NormaliseDomainLists(config);

            // Ensure WinDivert files are loaded
            string filter = "outbound and tcp and (tcp.DstPort == 80 or tcp.DstPort == 443) and tcp.PayloadLength > 0";
            
            _divertHandle = WinDivertNative.WinDivertOpen(filter, WinDivertLayer.Network, 0, 0);
            if (_divertHandle == WinDivertNative.InvalidHandleValue)
            {
                int error = Marshal.GetLastWin32Error();
                throw new InvalidOperationException($"Không thể mở WinDivert driver (Lỗi mã: {error}). Hãy đảm bảo ứng dụng/service đang chạy với quyền Administrator và WinDivert.dll/WinDivert64.sys đã sẵn sàng.");
            }

            _isRunning = true;
            _workerThread = new Thread(ProcessLoop)
            {
                Name = "ZDPI_PacketFilter_Thread",
                IsBackground = true,
                Priority = ThreadPriority.AboveNormal
            };
            _workerThread.Start();
            
            Log("ZDPI Packet Filter Engine đã khởi động thành công (WinDivert Layer).");
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            if (!_isRunning) return;
            _isRunning = false;

            if (_divertHandle != WinDivertNative.InvalidHandleValue)
            {
                WinDivertNative.WinDivertClose(_divertHandle);
                _divertHandle = WinDivertNative.InvalidHandleValue;
            }

            if (_workerThread != null && _workerThread.IsAlive)
            {
                _workerThread.Join(1500);
                _workerThread = null;
            }

            Log("ZDPI Packet Filter Engine đã dừng hoạt động.");
        }
    }

    public void UpdateConfig(AppConfig config)
    {
        lock (_lock)
        {
            Volatile.Write(ref _config, config);
            NormaliseDomainLists(config);
        }
    }

    /// <summary>
    /// Pre-computes trimmed, lower-cased, non-empty domain arrays from the config lists.
    /// Called once on Start/UpdateConfig so the hot per-packet path can scan raw arrays.
    /// Must be called while holding <c>_lock</c>.
    /// </summary>
    private void NormaliseDomainLists(AppConfig config)
    {
        _blacklistDomains = NormaliseList(config.BlacklistDomains);
        _whitelistDomains = NormaliseList(config.WhitelistDomains);
    }

    private static string[] NormaliseList(List<string>? list)
    {
        if (list == null || list.Count == 0) return [];
        var result = new List<string>(list.Count);
        foreach (var d in list)
        {
            string trimmed = d?.Trim().ToLowerInvariant() ?? string.Empty;
            if (trimmed.Length > 0) result.Add(trimmed);
        }
        return result.ToArray();
    }

    private void ProcessLoop()
    {
        byte[] packetBuffer = new byte[65535];
        WinDivertAddress addr = new WinDivertAddress();
        uint readLen = 0;
        uint writeLen = 0;

        while (_isRunning && _divertHandle != WinDivertNative.InvalidHandleValue)
        {
            if (!WinDivertNative.WinDivertRecv(_divertHandle, packetBuffer, (uint)packetBuffer.Length, ref addr, ref readLen))
            {
                if (!_isRunning) break;
                continue;
            }

            if (readLen == 0) continue;

            Interlocked.Increment(ref _stats.TotalPacketsCaptured);
            Interlocked.Add(ref _stats.TotalBytesCaptured, readLen);

            var configSnapshot = Volatile.Read(ref _config);

            try
            {
                bool handled = HandlePacket(packetBuffer, (int)readLen, ref addr, configSnapshot);
                if (!handled && _isRunning && _divertHandle != WinDivertNative.InvalidHandleValue)
                {
                    // Pass original packet through
                    WinDivertNative.WinDivertSend(_divertHandle, packetBuffer, readLen, ref addr, ref writeLen);
                }
            }
            catch (Exception ex)
            {
                Log($"Lỗi xử lý gói tin: {ex.Message}");
                // Fallback: send original packet if handle is still valid
                if (_isRunning && _divertHandle != WinDivertNative.InvalidHandleValue)
                {
                    try
                    {
                        WinDivertNative.WinDivertSend(_divertHandle, packetBuffer, readLen, ref addr, ref writeLen);
                    }
                    catch { }
                }
            }
        }
    }

    private bool HandlePacket(byte[] packet, int length, ref WinDivertAddress addr, AppConfig config)
    {
        // Only IPv4 is demonstrated for core fragmentation logic (expandable to IPv6)
        if (length < 40) return false;
        byte version = (byte)(packet[0] >> 4);
        if (version != 4) return false; // IPv4

        int ipHdrLen = (packet[0] & 0x0F) * 4;
        if (length < ipHdrLen + 20) return false;

        byte protocol = packet[9];
        if (protocol != 6) return false; // TCP

        int tcpHdrLen = ((packet[ipHdrLen + 12] >> 4) & 0x0F) * 4;
        int payloadOffset = ipHdrLen + tcpHdrLen;
        int payloadLen = length - payloadOffset;

        if (payloadLen <= 0) return false;

        ushort dstPort = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(ipHdrLen + 2, 2));
        var payloadSpan = packet.AsSpan(payloadOffset, payloadLen);

        if (dstPort == 443) // HTTPS / TLS
        {
            if (TlsParser.TryParseClientHello(payloadSpan, out var tlsInfo) && tlsInfo.IsClientHello)
            {
                string host = tlsInfo.SniHost ?? "unknown-https";
                if (ShouldBypassFast(host, config))
                {
                    OnBypassedDomain?.Invoke(host, "HTTPS");
                    BypassTlsClientHello(packet, length, ipHdrLen, tcpHdrLen, payloadOffset, payloadLen, tlsInfo, ref addr, config);
                    return true;
                }
            }
        }
        else if (dstPort == 80) // HTTP
        {
            if (HttpParser.TryParseHttpRequest(payloadSpan, out var httpInfo) && httpInfo.IsHttpRequest)
            {
                string host = httpInfo.Host ?? "unknown-http";
                if (ShouldBypassFast(host, config))
                {
                    OnBypassedDomain?.Invoke(host, "HTTP");
                    BypassHttpRequest(packet, length, ipHdrLen, tcpHdrLen, payloadOffset, payloadLen, httpInfo, ref addr, config);
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Fast per-packet bypass decision using pre-normalised domain arrays.
    /// Avoids LINQ allocation; arrays are built once per config update.
    /// </summary>
    private bool ShouldBypassFast(string host, AppConfig config)
    {
        string hostLower = host.ToLowerInvariant();

        if (config.UseBlacklistOnly)
        {
            if (_blacklistDomains.Length == 0) return false; // Blacklist-only with no domains → bypass nothing
            return DomainMatchesAny(hostLower, _blacklistDomains);
        }

        if (_whitelistDomains.Length > 0 && DomainMatchesAny(hostLower, _whitelistDomains))
            return false; // Whitelisted → don't modify

        return true;
    }

    /// <summary>
    /// Public static overload retained for unit-test compatibility.
    /// Uses config lists directly (LINQ) — only called from tests, not the hot path.
    /// </summary>
    public static bool ShouldBypass(string host, AppConfig config)
    {
        if (config.UseBlacklistOnly)
        {
            if (config.BlacklistDomains == null || config.BlacklistDomains.Count == 0)
                return false; // Blacklist only mode with no domains → bypass nothing
            return config.BlacklistDomains.Any(d =>
                !string.IsNullOrWhiteSpace(d) &&
                host.EndsWith(d.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        if (config.WhitelistDomains != null && config.WhitelistDomains.Count > 0)
        {
            if (config.WhitelistDomains.Any(d =>
                    !string.IsNullOrWhiteSpace(d) &&
                    host.EndsWith(d.Trim(), StringComparison.OrdinalIgnoreCase)))
                return false; // Whitelisted → don't modify
        }

        return true;
    }

    /// <summary>Returns true if <paramref name="hostLower"/> ends with any entry in <paramref name="domains"/>.</summary>
    private static bool DomainMatchesAny(string hostLower, string[] domains)
    {
        foreach (string domain in domains)
        {
            if (hostLower.EndsWith(domain, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private void BypassTlsClientHello(byte[] packet, int length, int ipHdrLen, int tcpHdrLen, int payloadOffset, int payloadLen, TlsInfo tlsInfo, ref WinDivertAddress addr, AppConfig config)
    {
        uint origSeq = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(ipHdrLen + 4, 4));
        uint writeLen = 0;

        // Determine split position
        int splitPos;
        if (tlsInfo.SniOffsetInPayload > 0 && tlsInfo.SniLength > 0)
        {
            // Cut in the middle of SNI hostname
            splitPos = tlsInfo.SniOffsetInPayload + Math.Max(1, tlsInfo.SniLength / 2);
        }
        else
        {
            // Default split at byte 2 or configured offset
            splitPos = Math.Min(Math.Max(1, config.SniSplitOffset), payloadLen - 1);
        }

        if (splitPos >= payloadLen || splitPos <= 0)
        {
            splitPos = Math.Min(2, payloadLen - 1);
        }

        if (!_isRunning || _divertHandle == WinDivertNative.InvalidHandleValue) return;

        // 1. Fake Packet Injection (Aggressive or Custom Mode)
        if (config.Mode == BypassMode.Aggressive || (config.Mode == BypassMode.Custom && config.FakePacketTtl > 0))
        {
            byte[] fakePacket = new byte[length];
            Buffer.BlockCopy(packet, 0, fakePacket, 0, length);
            // Set fake TTL (e.g. 2 hops) so it reaches ISP DPI but gets dropped before destination
            fakePacket[8] = (byte)Math.Max(1, config.FakePacketTtl);
            
            // Recalc checksums & send fake packet
            WinDivertNative.WinDivertHelperCalcChecksums(fakePacket, (uint)length, ref addr, 0);
            WinDivertNative.WinDivertSend(_divertHandle, fakePacket, (uint)length, ref addr, ref writeLen);
        }

        // 2. TCP Split Part 1
        int part1PayloadLen = splitPos;
        int part1TotalLen = ipHdrLen + tcpHdrLen + part1PayloadLen;
        byte[] part1 = new byte[part1TotalLen];

        // Copy IP + TCP headers + Part 1 Payload
        Buffer.BlockCopy(packet, 0, part1, 0, ipHdrLen + tcpHdrLen);
        Buffer.BlockCopy(packet, payloadOffset, part1, ipHdrLen + tcpHdrLen, part1PayloadLen);

        // Update IP Length for Part 1
        BinaryPrimitives.WriteUInt16BigEndian(part1.AsSpan(2, 2), (ushort)part1TotalLen);

        // Calculate checksums & send Part 1
        WinDivertNative.WinDivertHelperCalcChecksums(part1, (uint)part1TotalLen, ref addr, 0);
        WinDivertNative.WinDivertSend(_divertHandle, part1, (uint)part1TotalLen, ref addr, ref writeLen);

        // 3. TCP Split Part 2
        int part2PayloadLen = payloadLen - splitPos;
        int part2TotalLen = ipHdrLen + tcpHdrLen + part2PayloadLen;
        byte[] part2 = new byte[part2TotalLen];

        // Copy IP + TCP headers
        Buffer.BlockCopy(packet, 0, part2, 0, ipHdrLen + tcpHdrLen);
        // Copy Part 2 Payload
        Buffer.BlockCopy(packet, payloadOffset + splitPos, part2, ipHdrLen + tcpHdrLen, part2PayloadLen);

        // Update IP Length for Part 2
        BinaryPrimitives.WriteUInt16BigEndian(part2.AsSpan(2, 2), (ushort)part2TotalLen);

        // Update IP Identification for Part 2 (+1) to avoid duplicate packet dropping by DPI/firewalls
        ushort origIpId = BinaryPrimitives.ReadUInt16BigEndian(part2.AsSpan(4, 2));
        BinaryPrimitives.WriteUInt16BigEndian(part2.AsSpan(4, 2), (ushort)(origIpId + 1));

        // Update TCP SeqNum for Part 2 = origSeq + part1PayloadLen
        uint part2Seq = origSeq + (uint)part1PayloadLen;
        BinaryPrimitives.WriteUInt32BigEndian(part2.AsSpan(ipHdrLen + 4, 4), part2Seq);

        // Calculate checksums & send Part 2
        WinDivertNative.WinDivertHelperCalcChecksums(part2, (uint)part2TotalLen, ref addr, 0);
        WinDivertNative.WinDivertSend(_divertHandle, part2, (uint)part2TotalLen, ref addr, ref writeLen);

        Interlocked.Increment(ref _stats.TotalPacketsBypassed);
    }

    private void BypassHttpRequest(byte[] packet, int length, int ipHdrLen, int tcpHdrLen, int payloadOffset, int payloadLen, HttpInfo httpInfo, ref WinDivertAddress addr, AppConfig config)
    {
        if (!_isRunning || _divertHandle == WinDivertNative.InvalidHandleValue) return;

        uint writeLen = 0;
        
        // Evasion: Modify Host header case (e.g. "Host: " -> "hoSt: ")
        if (config.EnableHttpHeaderEvade && httpInfo.HostHeaderOffset >= 0)
        {
            int hostPos = payloadOffset + httpInfo.HostHeaderOffset;
            if (hostPos + 4 < length)
            {
                packet[hostPos] = (byte)'h';
                packet[hostPos + 1] = (byte)'O';
                packet[hostPos + 2] = (byte)'s';
                packet[hostPos + 3] = (byte)'T';
            }
        }

        // Send modified HTTP request
        WinDivertNative.WinDivertHelperCalcChecksums(packet, (uint)length, ref addr, 0);
        WinDivertNative.WinDivertSend(_divertHandle, packet, (uint)length, ref addr, ref writeLen);

        Interlocked.Increment(ref _stats.TotalPacketsBypassed);
    }

    private void Log(string message)
    {
        OnLog?.Invoke($"[{DateTime.Now:HH:mm:ss}] {message}");
    }

    public void Dispose()
    {
        Stop();
    }
}
