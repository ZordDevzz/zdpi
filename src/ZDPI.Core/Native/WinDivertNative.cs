using System.Runtime.InteropServices;

namespace ZDPI.Core.Native;

public enum WinDivertLayer
{
    Network = 0,
    NetworkForward = 1,
    Flow = 2,
    Socket = 3,
    Reflect = 4
}

[Flags]
public enum WinDivertOpenFlags : ulong
{
    None = 0,
    Sniff = 1,
    Drop = 2,
    Fragment = 4
}

[StructLayout(LayoutKind.Explicit, Size = 80)]
public struct WinDivertAddress
{
    [FieldOffset(0)]
    public long Timestamp;

    [FieldOffset(8)]
    public uint Layer;

    [FieldOffset(12)]
    public uint Event;

    [FieldOffset(16)]
    public uint Flags;

    [FieldOffset(20)]
    public uint IfIdx;

    [FieldOffset(24)]
    public uint SubIfIdx;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct IpHdr
{
    public byte VersionAndIhl; // 4 bits version, 4 bits IHL
    public byte Tos;
    public ushort Length;
    public ushort Id;
    public ushort FragOff;
    public byte Ttl;
    public byte Protocol;
    public ushort Checksum;
    public uint SrcAddr;
    public uint DstAddr;

    public int HeaderLength => (VersionAndIhl & 0x0F) * 4;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct TcpHdr
{
    public ushort SrcPort;
    public ushort DstPort;
    public uint SeqNum;
    public uint AckNum;
    public byte DataOffsetAndReserved; // 4 bits offset, 4 bits reserved
    public byte Flags;
    public ushort Window;
    public ushort Checksum;
    public ushort UrgPtr;

    public int HeaderLength => ((DataOffsetAndReserved >> 4) & 0x0F) * 4;

    public bool Syn => (Flags & 0x02) != 0;
    public bool Ack => (Flags & 0x10) != 0;
    public bool Psh => (Flags & 0x08) != 0;
    public bool Fin => (Flags & 0x01) != 0;
    public bool Rst => (Flags & 0x04) != 0;
}

public static class WinDivertNative
{
    private const string DllName = "WinDivert.dll";

    public static readonly IntPtr InvalidHandleValue = new IntPtr(-1);

    [DllImport(DllName, SetLastError = true, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    public static extern IntPtr WinDivertOpen(
        [MarshalAs(UnmanagedType.LPStr)] string filter,
        WinDivertLayer layer,
        short priority,
        ulong flags);

    [DllImport(DllName, SetLastError = true, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool WinDivertRecv(
        IntPtr handle,
        [Out] byte[] pPacket,
        uint packetLen,
        ref WinDivertAddress pAddr,
        ref uint readLen);

    [DllImport(DllName, SetLastError = true, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool WinDivertSend(
        IntPtr handle,
        [In] byte[] pPacket,
        uint packetLen,
        ref WinDivertAddress pAddr,
        ref uint writeLen);

    [DllImport(DllName, SetLastError = true, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool WinDivertHelperCalcChecksums(
        [In, Out] byte[] pPacket,
        uint packetLen,
        ref WinDivertAddress pAddr,
        ulong flags);

    [DllImport(DllName, SetLastError = true, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool WinDivertClose(IntPtr handle);
}
