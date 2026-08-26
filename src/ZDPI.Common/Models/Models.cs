using System.Text.Json.Serialization;

namespace ZDPI.Common.Models;

public enum BypassMode
{
    Standard = 1,    // TCP SNI Split (Default)
    Aggressive = 2,  // TCP SNI Split + Fake Packet (Low TTL) + HTTP Host evasion
    Custom = 3       // User customized parameters
}

public enum ServiceState
{
    Stopped = 0,
    Starting = 1,
    Running = 2,
    Stopping = 3,
    Error = 4
}

public class AppConfig
{
    public bool AutoStartWithWindows { get; set; } = true;
    public bool AutoConnectOnLaunch { get; set; } = true;
    public BypassMode Mode { get; set; } = BypassMode.Standard;
    
    // Custom Mode params
    public int SniSplitOffset { get; set; } = 2; // Offset inside SNI or TLS payload
    public int FakePacketTtl { get; set; } = 2; // Small TTL for fake packet (ISP drop before server)
    public bool EnableHttpHeaderEvade { get; set; } = true;
    
    // DNS settings
    public bool EnableSecureDns { get; set; } = true;
    public string DnsServer { get; set; } = "1.1.1.1"; // 1.1.1.1 or 8.8.8.8
    
    // Filtering
    public bool UseBlacklistOnly { get; set; } = false;
    public List<string> BlacklistDomains { get; set; } = new();
    public List<string> WhitelistDomains { get; set; } = new();
}

public class ServiceStatusDto
{
    public ServiceState State { get; set; } = ServiceState.Stopped;
    public BypassMode CurrentMode { get; set; } = BypassMode.Standard;
    public DateTime? StartedAt { get; set; }
    public string? ErrorMessage { get; set; }
    public TrafficStats Stats { get; set; } = new();
}

public class TrafficStats
{
    [JsonInclude]
    public long TotalPacketsCaptured;

    [JsonInclude]
    public long TotalPacketsBypassed;

    [JsonInclude]
    public long TotalBytesCaptured;

    [JsonInclude]
    public int ActiveConnections;

    [JsonIgnore]
    public long PacketsCaptured => Interlocked.Read(ref TotalPacketsCaptured);

    [JsonIgnore]
    public long PacketsBypassed => Interlocked.Read(ref TotalPacketsBypassed);

    [JsonIgnore]
    public long BytesCaptured => Interlocked.Read(ref TotalBytesCaptured);
}
